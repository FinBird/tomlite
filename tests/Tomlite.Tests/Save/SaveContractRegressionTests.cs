using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Regression tests for the save contract:
/// <para>
/// 1. <see cref="TomlSaveOptions.Version"/> is enforced. Latest (the default) saves exactly
///    as before with no extra work. An older target is a hard contract: Preserve refuses
///    target-version-forbidden syntax with a clear exception, Canonical converts TOML
///    1.1-only constructs (<c>\xHH</c>/<c>\e</c> escapes, times without seconds, inline-table
///    trailing commas and newlines). Undefined enum values are rejected.
/// </para>
/// <para>
/// 2. A save that fails on a known conflict, a cancelled token, a missing baseline, or a
///    version-conformance error never flushes the pending AppendTable element and never
///    changes the document version. The file is only touched after every pre-write gate
///    has passed; the SHA-256 conflict check stays authoritative — materializing the bytes
///    (canonical emission, version conformance, a pending flush) triggers a SECOND check
///    immediately before the write, so the authoritative check stays adjacent to it. A
///    conflict raised by that second check is a new conflict from inside the window and
///    can no longer un-flush the pending element (saves are not cross-filesystem
///    transactions); the concurrency probe below pins the stable invariants only.
/// </para>
/// </summary>
public class SaveContractRegressionTests
{
    private static readonly TomlParseOptions Options11 = new() { Version = TomlVersion.V1_1 };
    private static readonly TomlParseOptions Options10 = new() { Version = TomlVersion.V1_0 };

    private static TomlSaveOptions Preserve(TomlVersion version) =>
        new() { Mode = TomlWriteMode.Preserve, Version = version };

    private static TomlSaveOptions Canonical(TomlVersion version) =>
        new() { Mode = TomlWriteMode.Canonical, Version = version };

    // ------------------------------------------------------------------
    // Save option validation
    // ------------------------------------------------------------------

    [Fact]
    public void Save_WithoutPathOrBaselineChecksDisposalFirst()
    {
        var doc = TomlDocument.Create();
        doc.Dispose();

        Assert.Throws<ObjectDisposedException>(() => doc.Save());
        Assert.Throws<ObjectDisposedException>(() => { _ = doc.SaveAsync(); });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Save_UnknownTimestampStillChecksFileContents(bool async)
    {
        using var temp = new TempDirectory();
        string path = temp.File("unknown-mtime.toml");
        byte[] baseline = "x = 1\n"u8.ToArray();
        File.WriteAllBytes(path, baseline);
        using var doc = TomlDocument.Load(path);
        TomlFileBaselineStore.Record(doc, new TomlFileBaseline
        {
            Path = path,
            ContentSha256 = TomlFileBaselineStore.ComputeSha256(baseline),
            Length = baseline.Length,
        });
        doc["x"] = 2;

        if (async) await doc.SaveAsync();
        else doc.Save();
        Assert.Equal("x = 2\n", File.ReadAllText(path));

        byte[] latest = File.ReadAllBytes(path);
        TomlFileBaselineStore.Record(doc, new TomlFileBaseline
        {
            Path = path,
            ContentSha256 = TomlFileBaselineStore.ComputeSha256(latest),
            Length = latest.Length,
        });
        File.WriteAllText(path, "x = 3\n");
        if (async) await Assert.ThrowsAsync<TomlConcurrencyException>(() => doc.SaveAsync());
        else Assert.Throws<TomlConcurrencyException>(() => doc.Save());
        Assert.Equal("x = 3\n", File.ReadAllText(path));
    }

    [Fact]
    public void Save_RejectsUndefinedVersionBeforeAnythingElse()
    {
        using var temp = new TempDirectory();

        // No baseline: a baseline error would normally surface first, so this proves the
        // options are validated before any other save step.
        using var doc = TomlDocument.Create();

        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => doc.Save(temp.File("new.toml"), new TomlSaveOptions { Version = (TomlVersion)42 }));
        Assert.Contains("Unsupported TOML version", ex.Message);
    }

    [Fact]
    public void Save_RejectsUndefinedConflictPolicy()
    {
        using var temp = new TempDirectory();
        using var doc = TomlDocument.Create();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => doc.Save(temp.File("new.toml"), new TomlSaveOptions { ConflictPolicy = (TomlConflictPolicy)9 }));
    }

    [Fact]
    public void Save_RejectsUndefinedMode()
    {
        using var temp = new TempDirectory();
        using var doc = TomlDocument.Create();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => doc.SaveAtomic(temp.File("new.toml"), new TomlSaveOptions { Mode = (TomlWriteMode)7 }));
    }

    // ------------------------------------------------------------------
    // Preserve + older target: refuse, never rewrite silently
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("msg = \"hello \\x41 world\"\n")]
    [InlineData("esc = \"a\\eb\"\n")]
    [InlineData("t = 07:32\n")]
    [InlineData("tbl = { a = 1, b = 2, }\n")]
    [InlineData("tbl = { a = 1,\n  b = 2 }\n")]
    [InlineData("\"k\\x41\" = 1\n")]
    [InlineData("d = 1979-05-27T07:32\n")]
    public void Preserve_V1_0TargetRefuses11OnlySyntax(string toml)
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, toml);

        using var doc = TomlDocument.Load(path);
        int versionBefore = doc.Version;

        TomlSaveException ex = Assert.Throws<TomlSaveException>(() => doc.Save(path, Preserve(TomlVersion.V1_0)));

        // Clear rejection: names the mode/version conflict and points at the canonical escape hatch.
        Assert.Contains(TomlWriteMode.Canonical.ToString(), ex.Message);
        Assert.Contains("Version", ex.Message);

        // The failure is pre-write: file and document state untouched.
        Assert.Equal(toml, File.ReadAllText(path));
        Assert.Equal(versionBefore, doc.Version);
    }

    [Fact]
    public void Preserve_V1_0TargetAllowsCleanDocumentByteForByte()
    {
        string toml = "# keep me\r\na = 1\r\n[t]\r\nb = \"x\"\r\n";
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, toml);

        using var doc = TomlDocument.Load(path);
        doc.Save(path, Preserve(TomlVersion.V1_0));

        AssertBytesEqualFile(path, toml);
    }

    [Fact]
    public void Preserve_V1_0TargetAllowsDocumentAlreadyParsedAsV1_0()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "t = 07:32:00\n[tbl]\na = 1\n");

        using var doc = TomlDocument.Load(path, Options10);
        doc.Save(path, Preserve(TomlVersion.V1_0));

        AssertBytesEqualFile(path, "t = 07:32:00\n[tbl]\na = 1\n");
    }

    [Fact]
    public void Preserve_DefaultLatestSaves11SyntaxUnchanged()
    {
        string toml = "msg = \"\\x41\\e\"\nt = 07:32\n";
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, toml);

        using var doc = TomlDocument.Load(path);
        doc.Save(path); // default options: Preserve + Latest

        AssertBytesEqualFile(path, toml);
    }

    // ------------------------------------------------------------------
    // Canonical + older target: convert 1.1-only constructs
    // ------------------------------------------------------------------

    [Fact]
    public void Canonical_V1_0ReencodesHexEscape()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "msg = \"hello \\x41 world\"\n");

        using var doc = TomlDocument.Load(path);
        doc.Save(path, Canonical(TomlVersion.V1_0));

        Assert.Equal("msg = \"hello A world\"\n", File.ReadAllText(path));
        AssertDecodedValues(path, Options10, d => Assert.Equal("hello A world", d["msg"].Get<string>()));
    }

    [Fact]
    public void Canonical_V1_0ReencodesEscapeE()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "esc = \"a\\eb\"\n");

        using var doc = TomlDocument.Load(path);
        doc.Save(path, Canonical(TomlVersion.V1_0));

        Assert.Equal("esc = \"a\\u001bb\"\n", File.ReadAllText(path));
        AssertDecodedValues(path, Options10, d => Assert.Equal("a\u001Bb", d["esc"].Get<string>()));
    }

    [Fact]
    public void Canonical_V1_0ReencodesEscapesInKeys()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "\"k\\x41\" = 1\n\"j\\e\" = 2\n");

        using var doc = TomlDocument.Load(path);
        doc.Save(path, Canonical(TomlVersion.V1_0));

        Assert.Equal("\"kA\" = 1\n\"j\\u001b\" = 2\n", File.ReadAllText(path));
        AssertDecodedValues(path, Options10, d =>
        {
            Assert.Equal(1L, d["kA"].Get<long>());
            Assert.Equal(2L, d["j\u001B"].Get<long>());
        });
    }

    [Fact]
    public void Canonical_V1_0RestoresOmittedSeconds()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "t = 07:32\n");

        using var doc = TomlDocument.Load(path);
        doc.Save(path, Canonical(TomlVersion.V1_0));

        Assert.Equal("t = 07:32:00\n", File.ReadAllText(path));
        AssertDecodedValues(path, Options10, d =>
            Assert.Equal(new TomlLocalTime(7, 32, 0), d["t"].Get<TomlLocalTime>()));
    }

    [Fact]
    public void Canonical_V1_0RestoresOmittedSecondsInDateTimeButLeavesOffsetsAlone()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(
            path,
            "d = 1979-05-27T07:32\n" +
            "sp = 1979-05-27 07:32\n" +
            "sp_utc = 1979-05-27 07:32Z\n" +
            "sp_off = 1979-05-27 07:32+02:00\n" +
            "o = 1979-05-27T07:32:00+07:00\n" +
            "full = 07:32:45\n");

        using var doc = TomlDocument.Load(path);
        doc.Save(path, Canonical(TomlVersion.V1_0));

        string saved = File.ReadAllText(path);
        Assert.Contains("d = 1979-05-27T07:32:00", saved);
        Assert.Contains("sp = 1979-05-27 07:32:00", saved);
        Assert.Contains("sp_utc = 1979-05-27 07:32:00Z", saved);
        Assert.Contains("sp_off = 1979-05-27 07:32:00+02:00", saved);
        Assert.Contains("o = 1979-05-27T07:32:00+07:00", saved);
        Assert.Contains("full = 07:32:45", saved);
        AssertDecodedValues(path, Options10, d =>
        {
            var dt = d["d"].Get<TomlLocalDateTime>();
            Assert.Equal(new TomlLocalDate(1979, 5, 27), dt.Date);
            Assert.Equal(new TomlLocalTime(7, 32, 0), dt.Time);
            Assert.Equal(new TomlLocalTime(7, 32, 0), d["sp"].Get<TomlLocalDateTime>().Time);
            Assert.Equal(new TomlLocalTime(7, 32, 0), d["sp_utc"].Get<TomlOffsetDateTime>().Time);
            Assert.Equal(new TomlLocalTime(7, 32, 0), d["sp_off"].Get<TomlOffsetDateTime>().Time);
        });
    }

    [Fact]
    public void Canonical_V1_0ReflowsInlineTablesWithoutTrailingCommas()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(
            path,
            "tbl = { a = 1, b = 2, }\n" +
            "nested = { inner = { p = 1, }, }\n" +
            "multi = {\n  x = \"\\x41\",\n  y = 2\n}\n");

        using var doc = TomlDocument.Load(path);
        doc.Save(path, Canonical(TomlVersion.V1_0));

        string saved = File.ReadAllText(path);
        Assert.DoesNotContain(", }", saved);
        Assert.DoesNotContain(",}", saved);
        int multiStart = saved.IndexOf("multi = {");
        int multiEnd = saved.IndexOf('}', multiStart);
        Assert.True(multiStart >= 0 && multiEnd > multiStart);
        Assert.DoesNotContain('\n', saved[multiStart..multiEnd]); // re-flowed onto one line
        AssertDecodedValues(path, Options10, d =>
        {
            Assert.Equal(1L, d["tbl"]["a"].Get<long>());
            Assert.Equal(2L, d["tbl"]["b"].Get<long>());
            Assert.Equal(1L, d["nested"]["inner"]["p"].Get<long>());
            Assert.Equal("A", d["multi"]["x"].Get<string>());
            Assert.Equal(2L, d["multi"]["y"].Get<long>());
        });
    }

    [Fact]
    public void Canonical_V1_0KeepsArrayTrailingCommaWhichV1_0Allows()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "arr = [ 1, 2, 3, ]\n");

        using var doc = TomlDocument.Load(path);
        doc.Save(path, Canonical(TomlVersion.V1_0));

        AssertDecodedValues(path, Options10, d => Assert.Equal(3, d["arr"].Count));
    }

    [Fact]
    public void Canonical_V1_0ConvertsEscapesNestedInContainers()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = [\"\\x41\", { b = \"\\e\" }]\n");

        using var doc = TomlDocument.Load(path);
        doc.Save(path, Canonical(TomlVersion.V1_0));

        AssertDecodedValues(path, Options10, d =>
        {
            Assert.Equal("A", d["a"][0].Get<string>());
            Assert.Equal("\u001B", d["a"][1]["b"].Get<string>());
        });
    }

    [Fact]
    public void Canonical_V1_0CollapsesMultilineBasicStringWith11Escapes()
    {
        // Raw string literal: the TOML source is  s = """a\x41
        //                                              b"""
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "s = \"\"\"a\\x41\nb\"\"\"\n");

        using var doc = TomlDocument.Load(path);
        doc.Save(path, Canonical(TomlVersion.V1_0));

        Assert.Equal("s = \"aA\\nb\"\n", File.ReadAllText(path));
        AssertDecodedValues(path, Options10, d => Assert.Equal("aA\nb", d["s"].Get<string>()));
    }

    [Fact]
    public void Canonical_LatestKeeps11SyntaxVerbatim()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "x = \"\\x41\\e\"\nt = 07:32\n");

        using var doc = TomlDocument.Load(path);
        doc.Save(path, Canonical(TomlVersion.Latest));

        string saved = File.ReadAllText(path);
        Assert.Contains("\\x41\\e", saved);
        Assert.Contains("07:32", saved);
    }

    // ------------------------------------------------------------------
    // Failed saves never flush the pending element (sync / atomic / async)
    // ------------------------------------------------------------------

    [Fact]
    public void SyncSave_ConflictDoesNotFlushPendingElement()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = TomlDocument.Load(path);
        doc["servers"].AppendTable()["name"] = "e1";
        int versionBefore = doc.Version;

        // Same byte length: only the SHA-256 comparison can catch this, proving the strong
        // check runs before the pending element is materialized.
        File.WriteAllText(path, "a = 9\n");

        Assert.Throws<TomlConcurrencyException>(() => doc.Save(path));

        Assert.Equal(versionBefore, doc.Version);
        Assert.Equal("a = 9\n", File.ReadAllText(path));

        // The staged element survives the failed save and lands on the next successful one.
        doc.Save(path, new TomlSaveOptions { ConflictPolicy = TomlConflictPolicy.Overwrite });
        string saved = File.ReadAllText(path);
        Assert.Contains("[[servers]]", saved);
        Assert.Contains("name = \"e1\"", saved);
    }

    [Fact]
    public void SaveAtomic_ConflictDoesNotFlushPendingElement()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = TomlDocument.Load(path);
        doc["servers"].AppendTable()["name"] = "e1";
        int versionBefore = doc.Version;

        File.WriteAllText(path, "a = 9\n");

        Assert.Throws<TomlConcurrencyException>(() => doc.SaveAtomic(path));

        Assert.Equal(versionBefore, doc.Version);
        Assert.Equal("a = 9\n", File.ReadAllText(path));

        doc.SaveAtomic(path, new TomlSaveOptions { ConflictPolicy = TomlConflictPolicy.Overwrite });
        Assert.Contains("name = \"e1\"", File.ReadAllText(path));
    }

    [Fact]
    public async Task SaveAtomicAsync_ConflictDoesNotFlushPendingElement()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = await TomlDocument.LoadAsync(path);
        doc["servers"].AppendTable()["name"] = "e1";
        int versionBefore = doc.Version;

        File.WriteAllText(path, "a = 9\n");

        await Assert.ThrowsAsync<TomlConcurrencyException>(() => doc.SaveAtomicAsync(path));

        Assert.Equal(versionBefore, doc.Version);
        Assert.Equal("a = 9\n", File.ReadAllText(path));

        await doc.SaveAtomicAsync(path, new TomlSaveOptions { ConflictPolicy = TomlConflictPolicy.Overwrite });
        Assert.Contains("name = \"e1\"", File.ReadAllText(path));
    }

    [Fact]
    public async Task SaveAtomicAsync_PreCancelledTokenDoesNotFlushPendingElement()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = await TomlDocument.LoadAsync(path);
        doc["servers"].AppendTable()["name"] = "e1";
        int versionBefore = doc.Version;

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => doc.SaveAtomicAsync(path, null, cts.Token));

        Assert.Equal(versionBefore, doc.Version);
        Assert.Equal("a = 1\n", File.ReadAllText(path));

        await doc.SaveAtomicAsync(path, new TomlSaveOptions { ConflictPolicy = TomlConflictPolicy.Overwrite });
        Assert.Contains("name = \"e1\"", File.ReadAllText(path));
    }

    [Fact]
    public void Save_MissingBaselineDoesNotFlushPendingElement()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = TomlDocument.Load(path);
        doc["servers"].AppendTable()["name"] = "e1";
        int versionBefore = doc.Version;

        Assert.Throws<TomlUnsupportedEditException>(() => doc.Save(temp.File("other.toml")));

        Assert.Equal(versionBefore, doc.Version);

        doc.Save(path); // unchanged target, valid baseline: succeeds and flushes
        Assert.Contains("name = \"e1\"", File.ReadAllText(path));
    }

    [Fact]
    public void Save_DeletedTargetDoesNotFlushPendingElement()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = TomlDocument.Load(path);
        doc["servers"].AppendTable()["name"] = "e1";
        int versionBefore = doc.Version;

        File.Delete(path);

        Assert.Throws<TomlConcurrencyException>(() => doc.Save(path));
        Assert.Equal(versionBefore, doc.Version);
    }

    [Fact]
    public void Save_VersionConformanceFailureDoesNotFlushPendingElement()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "msg = \"x\\x41\"\n");

        using var doc = TomlDocument.Load(path);
        doc["servers"].AppendTable()["name"] = "e1";
        int versionBefore = doc.Version;

        Assert.Throws<TomlSaveException>(() => doc.Save(path, Preserve(TomlVersion.V1_0)));

        Assert.Equal(versionBefore, doc.Version);
        Assert.Equal("msg = \"x\\x41\"\n", File.ReadAllText(path));

        doc.Save(path, new TomlSaveOptions { ConflictPolicy = TomlConflictPolicy.Overwrite });
        string saved = File.ReadAllText(path);
        Assert.Contains("name = \"e1\"", saved);
        Assert.Contains("x\\x41", saved); // preserve semantics intact for the successful save
    }

    // ------------------------------------------------------------------
    // Pending element + target version cooperate on the success path
    // ------------------------------------------------------------------

    [Fact]
    public void PendingElement_SavesWithPreserveV1_0Target()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = TomlDocument.Load(path);
        doc["servers"].AppendTable()["name"] = "e1";

        // No read between AppendTable and saving: the save path must flush, and the staged
        // content is encoder-generated, so a 1.0 target accepts it.
        doc.Save(path, Preserve(TomlVersion.V1_0));

        string saved = File.ReadAllText(path);
        Assert.Contains("a = 1", saved);
        Assert.Contains("[[servers]]", saved);
        Assert.Contains("name = \"e1\"", saved);
        AssertDecodedValues(path, Options10, d =>
        {
            Assert.Equal(1L, d["a"].Get<long>());
            Assert.Equal("e1", d["servers"]["name"].Get<string>());
        });
    }

    [Fact]
    public void PendingElement_SavesWithCanonicalV1_0Target()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "msg = \"x\\x41\"\n");

        using var doc = TomlDocument.Load(path);
        doc["servers"].AppendTable()["name"] = "e1";

        doc.Save(path, Canonical(TomlVersion.V1_0));

        string saved = File.ReadAllText(path);
        Assert.Contains("msg = \"xA\"", saved);
        Assert.Contains("[[servers]]", saved);
        Assert.Contains("name = \"e1\"", saved);
    }

    // ------------------------------------------------------------------
    // Two-phase conflict check (upfront known-conflict + pre-write window check)
    // ------------------------------------------------------------------

    [Fact]
    public void PostMaterializeConflictCheck_PassesAgainstFileBaselineAfterFlush()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = TomlDocument.Load(path);
        doc["servers"].AppendTable()["name"] = "e1";

        // Canonical + pending: the save flushes (mutating the DOCUMENT) and then runs the
        // second SHA-256 check. That check compares the FILE against the baseline — which
        // still refers to the file's content, not the document's — so it must pass.
        doc.SaveAtomic(path, Canonical(TomlVersion.Latest));

        string saved = File.ReadAllText(path);
        Assert.Contains("[[servers]]", saved);
        Assert.Contains("name = \"e1\"", saved);

        // Baseline was refreshed by the save: an immediate re-save also succeeds.
        doc.SaveAtomic(path, Canonical(TomlVersion.Latest));
        Assert.Contains("name = \"e1\"", File.ReadAllText(path));
    }

    [Fact]
    public async Task SaveAtomic_ConcurrentReader_SeesOnlyCompleteVersions()
    {
        using var temp = new TempDirectory();
        string path = temp.File("atomic.toml");
        string oldContent = "value = \"" + new string('a', 128 * 1024) + "\"\n";
        string newContent = "value = \"" + new string('b', 128 * 1024) + "\"\n";
        File.WriteAllText(path, oldContent);
        using var oldDoc = TomlDocument.Parse(oldContent);
        using var newDoc = TomlDocument.Parse(newContent);
        var options = new TomlSaveOptions { ConflictPolicy = TomlConflictPolicy.Overwrite };
        using var stop = new CancellationTokenSource();
        using var oldSeen = new ManualResetEventSlim();
        using var newSeen = new ManualResetEventSlim();
        Task reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                FileStream stream;
                try
                {
                    stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                }
                catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
                {
                    // Win32 ReplaceFileW briefly unlinks or locks the target path during replacement.
                    continue;
                }

                using (stream)
                using (var text = new StreamReader(stream))
                {
                    string content = text.ReadToEnd();
                    Assert.True(content == oldContent || content == newContent, "reader observed incomplete content");
                    (content == oldContent ? oldSeen : newSeen).Set();
                }
            }
        });

        try
        {
            Assert.True(oldSeen.Wait(TimeSpan.FromSeconds(10)), "reader did not start");
            for (int i = 0; i < 10; i++)
            {
                bool writeNew = i % 2 == 0;
                var seen = writeNew ? newSeen : oldSeen;
                seen.Reset();
                (writeNew ? newDoc : oldDoc).SaveAtomic(path, options);
                Assert.True(seen.Wait(TimeSpan.FromSeconds(10)), "reader did not observe the saved version");
            }
        }
        finally
        {
            stop.Cancel();
            await reader.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public void SaveAtomic_ConcurrentExternalWriter_Probe()
    {
        // Minimal probe for the window between the upfront check and the pre-write check:
        // an external writer races the saves. Only stable invariants are asserted — a save
        // either completes or fails with TomlConcurrencyException (observed change) /
        // TomlSaveException (lost an IO race and cleaned up after itself); the atomic
        // replace guarantees the target always holds ONE complete content.
        const string externalContent = "a = 1\n";
        const string ourHeader = "a = 2";

        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, externalContent);

        using var doc = TomlDocument.Load(path);
        doc["a"] = 2L;
        doc["servers"].AppendTable()["name"] = "e1";

        using var stopWriter = new CancellationTokenSource();
        Exception? writerError = null;
        var writer = new Thread(() =>
        {
            try
            {
                while (!stopWriter.IsCancellationRequested)
                {
                    try
                    {
                        File.WriteAllText(path, externalContent);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Transient sharing/pending-delete violation against a concurrent replace: retry.
                    }
                    Thread.Sleep(1);
                }
            }
            catch (Exception ex)
            {
                writerError = ex;
            }
        })
        { IsBackground = true };
        writer.Start();

        int attempts = 0;
        try
        {
            for (int i = 0; i < 4; i++)
            {
                attempts++;
                try
                {
                    doc.SaveAtomic(path, Canonical(TomlVersion.Latest));
                }
                catch (TomlConcurrencyException)
                {
                    // The save observed an external change and refused.
                }
                catch (TomlSaveException)
                {
                    // The save lost an IO race with the writer and cleaned up its temp file.
                }
                Thread.Sleep(2);
            }
        }
        finally
        {
            stopWriter.Cancel();
            Assert.True(writer.Join(TimeSpan.FromSeconds(10)), "external writer did not stop");
        }

        Assert.Null(writerError);
        Assert.Equal(4, attempts);

        // The target always holds one complete, parseable content.
        string final = File.ReadAllText(path);
        Assert.True(
            final == externalContent || (final.Contains(ourHeader) && final.Contains("name = \"e1\"")),
            $"Unexpected final content: {TestUtil.Visible(TestUtil.Utf8(final))}");
        using var reparse = TomlDocument.Parse(final);
        Assert.True(reparse.ContainsKey("a"));
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static void AssertBytesEqualFile(string path, string expected)
    {
        byte[] actual = File.ReadAllBytes(path);
        Assert.Equal(TestUtil.Visible(TestUtil.Utf8(expected)), TestUtil.Visible(actual));
        Assert.True(TestUtil.Utf8(expected).AsSpan().SequenceEqual(actual), "byte streams differ");
    }

    /// <summary>Re-parses the saved file under <paramref name="parseOptions"/> and runs assertions on it.</summary>
    private static void AssertDecodedValues(string path, TomlParseOptions parseOptions, Action<TomlDocument> assert)
    {
        using var re = TomlDocument.Parse(File.ReadAllText(path), parseOptions);
        assert(re);
    }
}
