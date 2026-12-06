using System.Buffers;
using System.Text;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Tests for zero-copy <see cref="TomlDocument.WriteTo"/> and write-only streaming
/// <see cref="TomlDocument.EditTo"/> / <see cref="TomlDocument.EditToUtf8Bytes"/> paths.
/// </summary>
public sealed class DirectWriteAndStreamEditTests
{
    [Fact]
    public void WriteTo_MatchesToUtf8BytesAcrossAllWriteModes()
    {
        const string source =
            "# Header comment\r\n" +
            "[app]\r\n" +
            "name = \"tom\\x6Cite\"\r\n" +
            "port = 8080 # inline\r\n";

        using var doc = TomlDocument.Parse(source);
        var buffer = new ArrayBufferWriter<byte>();

        foreach (TomlWriteMode mode in new[] { TomlWriteMode.Preserve, TomlWriteMode.Canonical, TomlWriteMode.Format })
        {
            buffer.Clear();
            doc.WriteTo(buffer, mode);
            byte[] expected = doc.ToUtf8Bytes(mode);
            Assert.True(buffer.WrittenSpan.SequenceEqual(expected), $"Mismatch for mode {mode}.");
        }
    }

    [Fact]
    public void WriteTo_FlushesPendingElementAndGuardsNullAndDisposed()
    {
        using var doc = TomlDocument.Create();
        var item = doc["items"].AppendTable();
        item["id"] = 42L;

        var buffer = new ArrayBufferWriter<byte>();
        doc.WriteTo(buffer, TomlWriteMode.Preserve);
        Assert.Equal("[[items]]\nid = 42\n", Encoding.UTF8.GetString(buffer.WrittenSpan));

        Assert.Throws<ArgumentNullException>(() => doc.WriteTo(null!));

        doc.Dispose();
        Assert.Throws<ObjectDisposedException>(() => doc.WriteTo(buffer));
    }

    [Fact]
    public void EditToAndEditToUtf8Bytes_MatchFullEditPreserveWithoutMutatingBaseline()
    {
        const string original =
            "# Keep comments and CRLF\r\n" +
            "[app]\r\n" +
            "version = \"1.0.0\"\r\n" +
            "\r\n" +
            "[server]\r\n" +
            "port = 8080 # keep comment\r\n" +
            "workers = 4\r\n" +
            "\r\n" +
            "[server.cache]\r\n" +
            "cluster_mode = false\r\n";

        using var streamDoc = TomlDocument.Parse(original);
        using var fullDoc = TomlDocument.Parse(original);
        int initialVersion = streamDoc.Version;

        static void ApplyUpdates(TomlEdit tx)
        {
            tx.Set(["app", "version"], "2.1.0-patched");
            tx.Set(["server", "port"], 9443L);
            tx.Remove(["server", "workers"]);
            tx.Upsert(["server", "cache", "cluster_mode"], true);
        }

        var buffer = new ArrayBufferWriter<byte>();
        streamDoc.EditTo(buffer, ApplyUpdates);
        byte[] streamedArray = streamDoc.EditToUtf8Bytes(ApplyUpdates);
        byte[] stateArray = streamDoc.EditToUtf8Bytes(9443L, static (TomlEdit tx, in long port) =>
        {
            tx.Set(["app", "version"], "2.1.0-patched");
            tx.Set(["server", "port"], port);
            tx.Remove(["server", "workers"]);
            tx.Upsert(["server", "cache", "cluster_mode"], true);
        });

        fullDoc.Edit(ApplyUpdates);
        byte[] expected = fullDoc.ToUtf8Bytes(TomlWriteMode.Preserve);

        Assert.True(buffer.WrittenSpan.SequenceEqual(expected));
        Assert.True(streamedArray.AsSpan().SequenceEqual(expected));
        Assert.True(stateArray.AsSpan().SequenceEqual(expected));

        // Baseline document stays untouched after write-only EditTo/EditToUtf8Bytes.
        Assert.Equal(initialVersion, streamDoc.Version);
        Assert.Equal("1.0.0", streamDoc["app"]["version"].Get<string>());
        Assert.Equal(8080L, streamDoc["server"]["port"].Get<long>());
        Assert.Equal(4L, streamDoc["server"]["workers"].Get<long>());
        Assert.False(streamDoc["server"]["cache"]["cluster_mode"].Get<bool>());
    }

    [Fact]
    public void EditTo_EmptyEditWritesOriginalBytesAndRejectsInvalidArguments()
    {
        const string input = "a = 1\nb = 2\n";
        using var doc = TomlDocument.Parse(input);
        var buffer = new ArrayBufferWriter<byte>();

        doc.EditTo(buffer, static _ => { });
        Assert.Equal(input, Encoding.UTF8.GetString(buffer.WrittenSpan));
        Assert.Equal(input, Encoding.UTF8.GetString(doc.EditToUtf8Bytes(static _ => { })));

        Assert.Throws<ArgumentNullException>(() => doc.EditTo(null!, static _ => { }));
        Assert.Throws<ArgumentNullException>(() => doc.EditTo(buffer, null!));
        Assert.Throws<ArgumentNullException>(() => doc.EditToUtf8Bytes(null!));

        Assert.Throws<InvalidOperationException>(() =>
            doc.EditTo(buffer, _ => doc.EditTo(new ArrayBufferWriter<byte>(), static _ => { })));

        doc.Dispose();
        Assert.Throws<ObjectDisposedException>(() => doc.EditTo(buffer, static _ => { }));
        Assert.Throws<ObjectDisposedException>(() => doc.EditToUtf8Bytes(static _ => { }));
    }
}
