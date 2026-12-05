using System.Text;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// ToTomlString rendering semantics. Preserve must decode the exact owned source bytes
/// (identical to <see cref="TestUtil.Str"/>(ToUtf8Bytes())), commit any pending
/// AppendTable element first, and preserve BOM, Unicode and mixed line endings verbatim.
/// Canonical and invalid enum values keep the ToBytesCore behavior; disposed documents
/// throw ObjectDisposedException.
/// </summary>
public class PreserveRenderingTests
{
    [Fact]
    public void EmptyDocument_RendersEmptyString()
    {
        using var doc = TomlDocument.Create();
        Assert.Equal(string.Empty, doc.ToTomlString());
    }

    [Fact]
    public void EmptyParsedDocument_RendersEmptyString()
    {
        using var doc = TomlDocument.Parse("");
        Assert.Equal(string.Empty, doc.ToTomlString());
    }

    [Fact]
    public void Bom_IsPreservedVerbatim()
    {
        byte[] bytes = TestUtil.WithBom("a = 1\r\n");
        using var doc = TomlDocument.Parse(bytes);

        Assert.Equal("\uFEFFa = 1\r\n", doc.ToTomlString());
        Assert.Equal(bytes, Encoding.UTF8.GetBytes(doc.ToTomlString()));
    }

    [Fact]
    public void Unicode_IsPreservedVerbatim()
    {
        const string text = "# Concord 用户配置\nname = \"康科德\"\nemoji = \"🚀\"\n";
        using var doc = TomlDocument.Parse(text);

        Assert.Equal(text, doc.ToTomlString());
    }

    [Fact]
    public void MixedNewlines_ArePreservedVerbatim()
    {
        const string text = "a = 1\r\n# comment\n[t]\r\nb = 2\n";
        using var doc = TomlDocument.Parse(text);

        Assert.Equal(text, doc.ToTomlString());
    }

    [Fact]
    public void ToTomlString_MatchesToUtf8Bytes_AfterEdits()
    {
        using var doc = TomlDocument.Parse(
            "# header\r\nschema = 1\r\n\r\n[ui]\r\ntheme = \"dark\"        # 用户主题\r\nlegacy = true\r\n");

        doc["ui"]["theme"] = "light";
        doc["ui"].Remove("legacy");
        doc.Edit(tx => tx.Upsert(new[] { "ui", "zoom" }, 1.5));
        doc.Root.Remove("schema");

        string asString = doc.ToTomlString();
        string asBytes = TestUtil.Str(doc.ToUtf8Bytes());
        Assert.Equal(asBytes, asString);
        Assert.Equal(doc.ToTomlString(TomlWriteMode.Preserve), asString);
    }

    [Fact]
    public void PendingAppendTableElement_IsCommittedBeforeRender()
    {
        using var doc = TomlDocument.Parse("[servers]\n");

        doc["servers"]["pool"].AppendTable();

        string text = doc.ToTomlString();
        Assert.Contains("[servers]", text);
        Assert.Contains("[[servers.pool]]", text);
        Assert.Equal(TestUtil.Str(doc.ToUtf8Bytes()), text);
    }

    [Fact]
    public void CanonicalMode_MatchesToUtf8Bytes()
    {
        using var doc = TomlDocument.Parse("b = 2\r\na = 1\r\n");

        string canonicalString = doc.ToTomlString(TomlWriteMode.Canonical);
        byte[] canonicalBytes = doc.ToUtf8Bytes(TomlWriteMode.Canonical);

        Assert.Equal(TestUtil.Str(canonicalBytes), canonicalString);
    }

    [Fact]
    public void InvalidEnum_ThrowsArgumentOutOfRange()
    {
        using var doc = TomlDocument.Parse("a = 1\n");

        // 2 = Format is now a defined mode; use a value outside the enum range entirely.
        Assert.Throws<ArgumentOutOfRangeException>(
            () => doc.ToTomlString((TomlWriteMode)200));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => doc.ToUtf8Bytes((TomlWriteMode)200));
    }

    [Fact]
    public void DisposedDocument_ThrowsObjectDisposed()
    {
        var doc = TomlDocument.Parse("a = 1\n");
        doc.Dispose();

        Assert.Throws<ObjectDisposedException>(() => doc.ToTomlString());
        Assert.Throws<ObjectDisposedException>(() => doc.ToTomlString(TomlWriteMode.Canonical));
    }
}
