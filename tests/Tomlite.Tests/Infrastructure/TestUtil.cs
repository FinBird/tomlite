using System.Text;

namespace Tomlite.Tests;

/// <summary>Shared helpers for assertions on UTF-8 TOML bytes.</summary>
internal static class TestUtil
{
    public static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    public static string Str(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    /// <summary>Renders bytes with escapes so assertion failures show line structure.</summary>
    public static string Visible(byte[] bytes) => Str(bytes).Replace("\r", "\\r").Replace("\n", "\\n");

    public static byte[] WithBom(string text) => Utf8("\uFEFF" + text);

    public static void AssertBytesEqual(byte[] expected, byte[] actual)
    {
        Xunit.Assert.Equal(Visible(expected), Visible(actual));
        Xunit.Assert.True(expected.AsSpan().SequenceEqual(actual), "byte streams differ");
    }

    /// <summary>Materializes a node's child keys into a list (the struct enumerators are not IEnumerable).</summary>
    public static List<string> KeysOf(TomlNode node)
    {
        var result = new List<string>();
        foreach (var key in node.Keys)
        {
            result.Add(key);
        }
        return result;
    }
}
