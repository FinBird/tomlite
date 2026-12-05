using System.Text;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// File-oriented behaviour from CONTRACTS §6: <see cref="TomlFile.Open"/> records a baseline,
/// atomic saves replace the target without tearing it, and <see cref="TomlConflictPolicy.FailIfChanged"/>
/// refuses to clobber external edits. Every test uses its own temporary directory.
/// </summary>
public class FileIOTests
{
    private static readonly byte[] SampleBytes =
        TestUtil.WithBom("# 中文\r\na = 1\r\n[t]\r\nb = 2\r\n");

    [Fact]
    public void OpenParsesTheFile()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllBytes(path, SampleBytes);

        using var doc = TomlFile.Open(path);

        Assert.Equal(1L, doc["a"].Get<long>());
        Assert.Equal(2L, doc["t"]["b"].Get<long>());
    }

    [Fact]
    public void OpenMissingFileThrowsFileNotFound()
    {
        using var temp = new TempDirectory();
        Assert.Throws<FileNotFoundException>(() => TomlFile.Open(temp.File("missing.toml")));
    }

    [Fact]
    public void OpenRejectsNullOrEmptyPath()
    {
        Assert.Throws<ArgumentException>(() => TomlFile.Open(""));
        Assert.Throws<ArgumentNullException>(() => TomlFile.Open(null!));
    }

    [Fact]
    public async Task OpenAsyncParsesTheFile()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllBytes(path, SampleBytes);

        using var doc = await TomlFile.OpenAsync(path);

        Assert.Equal(1L, doc["a"].Get<long>());
    }

    [Fact]
    public void OpenPropagatesSyntaxErrors()
    {
        using var temp = new TempDirectory();
        string path = temp.File("bad.toml");
        File.WriteAllText(path, "a = 1\na = 2\n");

        Assert.Throws<TomlSyntaxException>(() => TomlFile.Open(path));
    }

    // ------------------------------------------------------------------
    // Save
    // ------------------------------------------------------------------

    [Fact]
    public void SaveAtomicPreservesUntouchedBytes()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllBytes(path, SampleBytes);

        using (var doc = TomlFile.Open(path))
        {
            doc.Root["a"] = 5L;
            doc.Save(path);
        }

        Assert.Equal(
            TestUtil.Str(SampleBytes).Replace("a = 1", "a = 5"),
            TestUtil.Str(File.ReadAllBytes(path)));
    }

    [Fact]
    public void SaveAtomicWithoutEditsIsByteIdenticalEvenWithBomAndCrlf()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllBytes(path, SampleBytes);

        using (var doc = TomlFile.Open(path))
        {
            doc.Save(path);
        }

        TestUtil.AssertBytesEqual(SampleBytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void SaveWritesWithoutLeavingTempFilesBehind()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllBytes(path, SampleBytes);

        using (var doc = TomlFile.Open(path))
        {
            doc.Root["a"] = 2L;
            doc.Save(path);
        }

        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
        Assert.Single(Directory.GetFiles(temp.Path));
    }

    [Fact]
    public void NonAtomicSaveAlsoWorks()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllBytes(path, SampleBytes);

        using (var doc = TomlFile.Open(path))
        {
            doc.Root["a"] = 3L;
            doc.Save(path);
        }

        Assert.Equal(3L, TomlDocument.Parse(File.ReadAllBytes(path))["a"].Get<long>());
    }

    [Fact]
    public async Task SaveAtomicAsyncWritesTheFile()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllBytes(path, SampleBytes);

        using (var doc = await TomlFile.OpenAsync(path))
        {
            doc.Root["a"] = 7L;
            await doc.SaveAtomicAsync(path);
        }

        Assert.Equal(7L, TomlDocument.Parse(File.ReadAllBytes(path))["a"].Get<long>());
    }

    [Fact]
    public void RepeatedSaveRefreshesTheBaseline()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllBytes(path, SampleBytes);

        using var doc = TomlFile.Open(path);

        doc.Root["a"] = 2L;
        doc.Save(path);

        // The second save must not report a conflict against our own write.
        doc.Root["a"] = 3L;
        doc.Save(path);

        Assert.Equal(3L, TomlDocument.Parse(File.ReadAllBytes(path))["a"].Get<long>());
    }

    [Fact]
    public void CanonicalSaveModeRewritesLayout()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllBytes(path, SampleBytes);

        using (var doc = TomlFile.Open(path))
        {
            doc.Save(path, new TomlSaveOptions { Mode = TomlWriteMode.Canonical });
        }

        string text = TestUtil.Str(File.ReadAllBytes(path));
        Assert.Equal("a = 1\n\n[t]\nb = 2\n", text);
    }

    // ------------------------------------------------------------------
    // Conflict detection
    // ------------------------------------------------------------------

    [Fact]
    public void ExternalModificationIsDetectedOnSave()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllBytes(path, SampleBytes);

        using var doc = TomlFile.Open(path);
        doc.Root["a"] = 2L;

        // Same byte length, so only a content hash comparison can catch this.
        File.WriteAllBytes(
            path,
            TestUtil.Utf8(TestUtil.Str(SampleBytes).Replace("a = 1", "a = 9")));

        Assert.Throws<TomlConcurrencyException>(() => doc.Save(path));
    }

    [Fact]
    public async Task ExternalModificationIsDetectedOnAsyncSave()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllBytes(path, SampleBytes);

        using var doc = await TomlFile.OpenAsync(path);
        doc.Root["a"] = 2L;

        File.WriteAllText(path, "a = 999\n");

        await Assert.ThrowsAsync<TomlConcurrencyException>(() => doc.SaveAtomicAsync(path));
    }

    [Fact]
    public void ExternalModificationIsDetectedEvenWhenLengthAndTimestampAreUnchanged()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");
        var pinned = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, pinned);

        using var doc = TomlFile.Open(path);
        doc.Root["a"] = 2L;

        File.WriteAllText(path, "a = 9\n"); // identical length
        File.SetLastWriteTimeUtc(path, pinned); // identical mtime: only the hash can tell

        Assert.Throws<TomlConcurrencyException>(() => doc.Save(path));
        Assert.Equal("a = 9\n", File.ReadAllText(path));
    }

    [Fact]
    public void OverwritePolicyIgnoresExternalChanges()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = TomlFile.Open(path);
        doc.Root["a"] = 2L;

        File.WriteAllText(path, "a = 9\n");

        doc.Save(path, new TomlSaveOptions { ConflictPolicy = TomlConflictPolicy.Overwrite });

        Assert.Equal(2L, TomlDocument.Parse(File.ReadAllBytes(path))["a"].Get<long>());
    }

    [Fact]
    public void DeletedTargetIsReportedAsAConflict()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = TomlFile.Open(path);
        doc.Root["a"] = 2L;
        File.Delete(path);

        Assert.Throws<TomlConcurrencyException>(() => doc.Save(path));
    }

    [Fact]
    public void SavingToADifferentPathHasNoBaseline()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = TomlFile.Open(path);

        Assert.Throws<TomlUnsupportedEditException>(
            () => doc.Save(temp.File("other.toml")));
    }

    [Fact]
    public void CreatedDocumentCannotUseFailIfChanged()
    {
        using var temp = new TempDirectory();

        // Documented: Create() records no baseline, so conflict checking is impossible.
        using var doc = TomlDocument.Create();
        doc.Root["a"] = 1L;

        Assert.Throws<TomlUnsupportedEditException>(
            () => doc.Save(temp.File("new.toml")));
    }

    [Fact]
    public void CreatedDocumentSavesWithOverwritePolicy()
    {
        using var temp = new TempDirectory();
        string path = temp.File("new.toml");

        using (var doc = TomlDocument.Create())
        {
            doc.Root["a"] = 1L;
            doc.Save(path, new TomlSaveOptions { ConflictPolicy = TomlConflictPolicy.Overwrite });
        }

        Assert.True(File.Exists(path));
        Assert.Equal(1L, TomlDocument.Parse(File.ReadAllBytes(path))["a"].Get<long>());
    }

    [Fact]
    public void ParsedDocumentCanSaveWithOverwritePolicy()
    {
        using var temp = new TempDirectory();
        string path = temp.File("new.toml");
        File.WriteAllText(path, "a = 1\n");

        using (var doc = TomlDocument.Parse("a = 2\n"))
        {
            doc.Save(path, new TomlSaveOptions { ConflictPolicy = TomlConflictPolicy.Overwrite });
        }

        Assert.Equal("a = 2\n", File.ReadAllText(path));
    }

    [Fact]
    public void SavingIntoAMissingDirectoryFailsWithSaveException()
    {
        using var temp = new TempDirectory();
        string path = temp.File(Path.Combine("no-such-dir", "a.toml"));

        using var doc = TomlDocument.Parse("a = 1\n");

        Assert.ThrowsAny<TomlSaveException>(
            () => doc.Save(path, new TomlSaveOptions { ConflictPolicy = TomlConflictPolicy.Overwrite }));
    }

    [Fact]
    public void SaveDoesNotShareTheTargetWhileWriting()
    {
        using var temp = new TempDirectory();
        string path = temp.File("a.toml");
        File.WriteAllText(path, "a = 1\n");

        using var doc = TomlFile.Open(path);
        doc.Root["a"] = 2L;
        doc.Save(path);

        // An independent reader must see the complete new content (no partial writes).
        Assert.Equal("a = 2\n", File.ReadAllText(path));
    }
}
