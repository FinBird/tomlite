using System.Text;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Regression tests for the save path's memory behavior and semantics
/// (<see cref="TomlDocument.Save(string, TomlSaveOptions?)"/>,
/// <see cref="TomlDocument.SaveAtomic(string, TomlSaveOptions?)"/>,
/// <see cref="TomlDocument.SaveAtomicAsync(string, TomlSaveOptions?, System.Threading.CancellationToken)"/>).
/// Two invariants are pinned:
///   1. Preserve-mode saves write the document's owned source bytes without a defensive
///      clone, and conflict detection streams the target through SHA-256 instead of
///      materializing it with ReadAllBytes — an earlier revision allocated roughly twice
///      the document size per save for those two copies. Public ToUtf8Bytes keeps its
///      defensive copy. Sync allocation ceilings are measured with
///      GC.GetAllocatedBytesForCurrentThread (exact for single-threaded work under xunit
///      parallelism); the async suite validates semantics only, since async continuations
///      hop threads and would make thread-local counters meaningless.
///   2. Conflict detection stays strict: same-length external edits, deleted targets,
///      missing baselines, cancellation and temp-file cleanup must all behave exactly as
///      before the optimization.
/// </summary>
public class SaveMemoryTests
{
    // ------------------------------------------------------------------
    // Semantics: conflict detection through the streamed hash
    // ------------------------------------------------------------------

    [Fact]
    public void StreamedHashDetectsMidFileChangeOnLargeTarget()
    {
        // ~256 KiB target spans many hash read windows (the streamed digest reads in fixed
        // chunks far smaller than the file); a single mid-file byte flip with an unchanged
        // length must still be caught (only a full digest comparison can tell). Kept under
        // the default 1 MiB parse limit, and modest enough not to disturb sibling tests
        // that measure process-wide allocation counters under parallelism.
        using var temp = new TempDirectory();
        string path = temp.File("big.toml");
        byte[] source = BuildLargeSource(256 * 1024);
        File.WriteAllBytes(path, source);

        using var doc = TomlFile.Open(path);
        doc.Root["table_0"]["name"] = "changed";

        byte[] modified = (byte[])source.Clone();
        modified[modified.Length / 2] ^= 0x20;
        File.WriteAllBytes(path, modified);

        Assert.Throws<TomlConcurrencyException>(() => doc.SaveAtomic(path));
        TestUtil.AssertBytesEqual(modified, File.ReadAllBytes(path)); // target untouched

        doc.SaveAtomic(path, new TomlSaveOptions { ConflictPolicy = TomlConflictPolicy.Overwrite });
        Assert.Equal("changed", TomlDocument.Parse(File.ReadAllBytes(path))["table_0"]["name"].Get<string>());
    }

    [Fact]
    public async Task AsyncSaveDetectsSameLengthExternalChange()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = await TomlFile.OpenAsync(path);
        doc.Root["a"] = 2L;

        File.WriteAllText(path, "a = 9\n"); // same length: only the hash can tell
        await Assert.ThrowsAsync<TomlConcurrencyException>(() => doc.SaveAtomicAsync(path));
        Assert.Equal("a = 9\n", File.ReadAllText(path));
    }

    [Fact]
    public void DeletedTargetIsReportedAsConflict()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = TomlFile.Open(path);
        doc.Root["a"] = 2L;
        File.Delete(path);

        Assert.Throws<TomlConcurrencyException>(() => doc.SaveAtomic(path));
        Assert.False(File.Exists(path)); // nothing was resurrected or written
    }

    [Fact]
    public async Task DeletedTargetIsReportedAsConflictAsync()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = await TomlFile.OpenAsync(path);
        doc.Root["a"] = 2L;
        File.Delete(path);

        await Assert.ThrowsAsync<TomlConcurrencyException>(() => doc.SaveAtomicAsync(path));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task AsyncSaveWithoutBaselineIsUnsupported()
    {
        using var temp = new TempDirectory();
        using var doc = TomlDocument.Parse("a = 1\n");

        await Assert.ThrowsAsync<TomlUnsupportedEditException>(
            () => doc.SaveAtomicAsync(temp.File("new.toml")));
    }

    [Fact]
    public async Task CancelledAsyncSaveLeavesTargetAndDirectoryClean()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = await TomlFile.OpenAsync(path);
        doc.Root["a"] = 2L;

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => doc.SaveAtomicAsync(path, cancellationToken: cts.Token));

        Assert.Equal("a = 1\n", File.ReadAllText(path)); // pre-existing content survives
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
    }

    [Fact]
    public void ReplaceFailureCleansUpTempFileAndKeepsTarget()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // File.Replace-over-locked-target behavior is Windows-specific
        }

        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = TomlFile.Open(path);
        doc.Root["a"] = 2L;

        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            // Overwrite policy skips conflict detection (the exclusive read lock would fail
            // it first); the swap itself then fails against the locked target and the temp
            // file must be removed.
            Assert.Throws<TomlSaveException>(
                () => doc.SaveAtomic(path, new TomlSaveOptions { ConflictPolicy = TomlConflictPolicy.Overwrite }));
        }

        Assert.Equal("a = 1\n", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
    }

    // ------------------------------------------------------------------
    // Semantics: the stable source reference
    // ------------------------------------------------------------------

    [Fact]
    public void UnchangedSaveIsByteIdenticalWithBomAndCrlf()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        byte[] sample = TestUtil.WithBom("# 中文\r\na = 1\r\n[t]\r\nb = 2\r\n");
        File.WriteAllBytes(path, sample);

        using var doc = TomlFile.Open(path);
        doc.SaveAtomic(path);

        TestUtil.AssertBytesEqual(sample, File.ReadAllBytes(path));
    }

    [Fact]
    public void SaveAfterEditPersistsTheRebuiltSource()
    {
        // GetSaveBytes commits pending state and takes the *current* owned source; after an
        // edit commit that is the rebuilt buffer, not the parse-time one.
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = TomlFile.Open(path);
        doc.Root["b"] = "external";
        doc.SaveAtomic(path);

        string text = File.ReadAllText(path);
        Assert.StartsWith("a = 1\n", text);

        using var check = TomlDocument.Parse(File.ReadAllBytes(path));
        Assert.Equal(1L, check["a"].Get<long>());
        Assert.Equal("external", check["b"].Get<string>());
    }

    [Fact]
    public void CanonicalModeSaveStillEmitsFreshBytes()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a   =   1\r\n[t]\r\nb\t=\t2\r\n");

        using var doc = TomlFile.Open(path);
        doc.SaveAtomic(path, new TomlSaveOptions { Mode = TomlWriteMode.Canonical });

        Assert.Equal("a = 1\n\n[t]\nb = 2\n", File.ReadAllText(path));
    }

    [Fact]
    public void ToUtf8BytesKeepsItsDefensiveCopy()
    {
        // The public render path must stay defensive even though the save path is not.
        using var doc = TomlDocument.Parse("a = 1\n");

        byte[] first = doc.ToUtf8Bytes();
        first[0] = (byte)'?';

        byte[] second = doc.ToUtf8Bytes();
        Assert.NotSame(first, second);
        Assert.Equal("a = 1\n", TestUtil.Str(second));
    }

    // ------------------------------------------------------------------
    // Allocation ceilings (sync, measured on the current thread)
    // ------------------------------------------------------------------

    [Fact]
    public void UnchangedAtomicSaveStaysWellBelowOneDocumentCopy()
    {
        using var temp = new TempDirectory();
        string path = temp.File("big.toml");
        byte[] source = BuildLargeSource(256 * 1024);
        File.WriteAllBytes(path, source);

        using var doc = TomlFile.Open(path);
        doc.SaveAtomic(path); // warmup: JIT temp create, streamed hash, replace, baseline update

        long allocPerOp = long.MaxValue;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            GC.Collect();
            long before = GC.GetAllocatedBytesForCurrentThread();
            doc.SaveAtomic(path);
            allocPerOp = Math.Min(allocPerOp, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        // Current path: no source clone (GetSaveBytes) and no whole-file re-read (streamed
        // hash) — only small fixed costs (FileStream objects, 32-byte digest, baseline
        // record). The pre-optimization path added ~2x source.Length (ToBytesCore clone +
        // ReadAllBytes). A ceiling of one document copy fails if either returns.
        Assert.True(
            allocPerOp <= source.Length,
            $"Atomic save allocated {allocPerOp} B for a {source.Length} B document; " +
            "this suggests the ToBytesCore clone or a whole-file conflict re-read came back.");
    }

    [Fact]
    public void NonAtomicSaveAlsoStaysBelowOneDocumentCopy()
    {
        using var temp = new TempDirectory();
        string path = temp.File("big.toml");
        byte[] source = BuildLargeSource(256 * 1024);
        File.WriteAllBytes(path, source);

        using var doc = TomlFile.Open(path);
        doc.Save(path); // warmup (same path -> conflict check still runs)

        long allocPerOp = long.MaxValue;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            GC.Collect();
            long before = GC.GetAllocatedBytesForCurrentThread();
            doc.Save(path);
            allocPerOp = Math.Min(allocPerOp, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.True(
            allocPerOp <= source.Length,
            $"Non-atomic save allocated {allocPerOp} B for a {source.Length} B document; " +
            "this suggests the ToBytesCore clone or a whole-file conflict re-read came back.");
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static string Recreate(string path)
    {
        File.WriteAllText(path, "a = 1\n");
        return path;
    }

    /// <summary>
    /// Builds a valid TOML document of at least <paramref name="targetLength"/> bytes out of
    /// escape-free basic strings (ASCII + CJK) so the save path is exercised at realistic
    /// sizes. A 1 GiB string is deliberately not attempted: a 1 GiB UTF-16 result can hit
    /// the CLR string size limit, so the suite promises no such materialization.
    /// </summary>
    private static byte[] BuildLargeSource(int targetLength)
    {
        var sb = new StringBuilder(64 * 1024);
        int i = 0;
        while (sb.Length < targetLength)
        {
            sb.Append("[table_").Append(i).Append("]\n");
            sb.Append("name = \"record-").Append(i.ToString("D6")).Append('-').Append(new string('a', 64)).Append("\"\n");
            sb.Append("note = \"华东数据中心集群 ").Append(i).Append(" 上海核心接入点，支持双向认证\"\n");
            i++;
        }
        return Encoding.UTF8.GetBytes(sb.ToString());
    }
}
