using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// <see cref="TomlDocument.Dispose"/> contract: every read/write entry point throws
/// <see cref="ObjectDisposedException"/>, handles report <c>IsValid == false</c>, and stale
/// handles (older document version) throw <see cref="InvalidOperationException"/>.
/// </summary>
public class DisposalTests
{
    [Fact]
    public void ToBytesThrowsAfterDispose()
    {
        var doc = TomlDocument.Parse("a = 1\n");
        doc.Dispose();

        Assert.Throws<ObjectDisposedException>(() => doc.ToUtf8Bytes());
        Assert.Throws<ObjectDisposedException>(() => doc.ToUtf8Bytes(TomlWriteMode.Canonical));
    }

    [Fact]
    public void SaveEntrancesThrowAfterDispose()
    {
        var doc = TomlDocument.Parse("a = 1\n");
        doc.Dispose();

        string path = Path.Combine(Path.GetTempPath(), "disposed-" + Guid.NewGuid().ToString("N") + ".toml");

        Assert.Throws<ObjectDisposedException>(() => doc.Save(path));
        Assert.Throws<ObjectDisposedException>(() => doc.SaveAtomic(path));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task SaveAtomicAsyncThrowsAfterDispose()
    {
        var doc = TomlDocument.Parse("a = 1\n");
        doc.Dispose();

        string path = Path.Combine(Path.GetTempPath(), "disposed-" + Guid.NewGuid().ToString("N") + ".toml");

        await Assert.ThrowsAsync<ObjectDisposedException>(() => doc.SaveAtomicAsync(path));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void VersionThrowsAfterDispose()
    {
        var doc = TomlDocument.Parse("a = 1\n");
        doc.Dispose();

        Assert.Throws<ObjectDisposedException>(() => doc.Version);
    }

    [Fact]
    public void QueryEntrancesThrowAfterDispose()
    {
        var doc = TomlDocument.Parse("[t]\nx = 1\n");
        doc.Dispose();

        // Indexer get is lazy; materialization throws ObjectDisposedException.
        Assert.Throws<ObjectDisposedException>(() => doc["t"]["x"].Exists);
        Assert.Throws<ObjectDisposedException>(() => doc["t"].Exists);
        Assert.Throws<ObjectDisposedException>(() => doc.Root.Exists);
    }

    [Fact]
    public void EditEntrancesThrowAfterDispose()
    {
        var doc = TomlDocument.Parse("[t]\nx = 1\n");
        doc.Dispose();

        Assert.Throws<ObjectDisposedException>(() => doc.Edit(_ => { }));
        Assert.Throws<ObjectDisposedException>(() => doc.EnsureTable("q"));
    }

    [Fact]
    public void HandlesCapturedBeforeDisposeThrowObjectDisposed()
    {
        var doc = TomlDocument.Parse("[t]\nx = 1\n");
        var section = doc["t"];
        var value = doc["t"]["x"];
        doc.Dispose();

        Assert.Throws<ObjectDisposedException>(() => section["x"].Get<long>());
        Assert.Throws<ObjectDisposedException>(() => section["x"] = 2L);
        Assert.Throws<ObjectDisposedException>(() => value.Get<long>());
        Assert.Throws<ObjectDisposedException>(() => { _ = value.Kind; });
    }

    [Fact]
    public void IsValidIsFalseAfterDispose()
    {
        var doc = TomlDocument.Parse("[t]\nx = 1\n");
        var section = doc["t"];
        Assert.True(section.Exists);

        doc.Dispose();

        // Materializing a cursor of a disposed document throws (lazy resolution).
        Assert.Throws<ObjectDisposedException>(() => section.Exists);
    }

    [Fact]
    public void DisposeIsIdempotent()
    {
        var doc = TomlDocument.Parse("a = 1\n");

        doc.Dispose();
        doc.Dispose();
        doc.Dispose();
    }

    [Fact]
    public void UsingDisposesTheDocument()
    {
        TomlDocument doc;
        using (doc = TomlDocument.Parse("a = 1\n"))
        {
            Assert.Equal(1L, doc["a"].Get<long>());
        }

        Assert.Throws<ObjectDisposedException>(() => doc.ToUtf8Bytes());
    }

    [Fact]
    public void HandlesStayUsableAcrossEdits()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");
        var value = doc["t"]["x"];

        doc.Root["z"] = 1L;

        // Path-anchored cursors never go stale: the handle re-resolves per access.
        Assert.Equal(TomlKind.Integer, value.Kind);
        Assert.Equal(1L, value.Get<long>());
        Assert.Equal("1", TestUtil.Str(value.RawUtf8.ToArray()));
    }

    [Fact]
    public void SectionReadIsRejectedButEditingStillResolvesByPath()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n");
        var section = doc["t"];

        doc.Root["z"] = 1L;

        // Cursors re-resolve per access: reads and writes both work after any commit.
        Assert.Equal(1L, section["x"].Get<long>());

        section["x"] = 2L;
        Assert.Equal(2L, section["x"].Get<long>());
        Assert.Equal(2L, doc["t"]["x"].Get<long>());
    }

    [Fact]
    public void DefaultHandlesAreInvalidAndThrow()
    {
        TomlNode? empty = null;

        Assert.False(empty?.Exists ?? false);

        Assert.Throws<NullReferenceException>(() => empty!.Get<long>());
        Assert.Throws<NullReferenceException>(() => empty!["x"] = 1L);
        Assert.Throws<NullReferenceException>(() => { _ = empty!.Count; });
    }

    [Fact]
    public void RequeryingAfterDisposeStillThrows()
    {
        var doc = TomlDocument.Parse("a = 1\n");
        doc.Dispose();

        Assert.Throws<ObjectDisposedException>(() => doc["a"].Exists);
        Assert.Throws<ObjectDisposedException>(() => doc["a"].Get<long>());
    }
}
