using System.Diagnostics;
using Tomlite;
using Xunit;

namespace Tomlite.Tests;

public class CoreRegressionTests
{
    // ------------------------------------------------------------------
    // \U key escape overflow must never throw unhandled exception
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("\"\\UFFFFFFFF\" = 1\n")]
    [InlineData("a.\"\\UFFFFFFFF\" = 1\n")]
    [InlineData("[\"\\UFFFFFFFF\"]\n")]
    [InlineData("[[\"\\UFFFFFFFF\"]]\n")]
    [InlineData("a = { \"\\UFFFFFFFF\" = 1 }\n")]
    [InlineData("\"\\U80000000\" = 1\n")]
    public void KeyUEscapeOverflowThrowsTomlSyntaxException(string toml)
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(toml));
        Assert.Equal(TomlErrorCode.InvalidEscape, ex.Code);

        // TryParse must return false cleanly without throwing
        bool ok = TomlParser.TryParse(
            System.Text.Encoding.UTF8.GetBytes(toml),
            TomlParseOptions.Default,
            out var result,
            out var error);

        Assert.False(ok);
        Assert.Null(result);
        Assert.Equal(TomlErrorCode.InvalidEscape, error!.Code);
    }

    // ------------------------------------------------------------------
    // ComputeLineColumn CRLF + LF mixed line counting
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("a = 1\r\n\n@", 3)]
    [InlineData("a = 1\r\n\n\n@", 4)]
    [InlineData("a = 1\r\n\n\r\n@", 4)]
    [InlineData("a = 1\n\r\n\n@", 4)]
    [InlineData("a = 1\r\n\n\n\r\n@", 5)]
    [InlineData("a = 1\r\n@", 2)]
    [InlineData("a = 1\n\n@", 3)]
    public void ComputeLineColumnCountsMixedTerminatorsCorrectly(string toml, int expectedLine)
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(toml));
        Assert.Equal(expectedLine, ex.Line);
    }

    // ------------------------------------------------------------------
    // NumericOverflow preserved instead of generic InvalidNumber
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("a = 9223372036854775808\n")]
    [InlineData("a = 0xFFFFFFFFFFFFFFFF\n")]
    [InlineData("a = -9223372036854775809\n")]
    public void IntegerOverflowPreservesNumericOverflowCode(string toml)
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(toml));
        Assert.Equal(TomlErrorCode.NumericOverflow, ex.Code);
    }

    [Theory]
    [InlineData("9223372036854775808")]
    [InlineData("-9223372036854775809")]
    [InlineData("18446744073709551616")]
    [InlineData("0x8000000000000000")]
    [InlineData("0x1FFFFFFFFFFFFFFFF")]
    public void IntegerOverflowReportsTokenLocation(string token)
    {
        const string prefix = "first = 1\r\n\n    value = ";
        string toml = prefix + token + "\n";

        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(toml));

        Assert.Equal(TomlErrorCode.NumericOverflow, ex.Code);
        Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(prefix), ex.ByteOffset);
        Assert.Equal(token.Length, ex.ByteLength);
        Assert.Equal(3, ex.Line);
        Assert.Equal(13, ex.Column);
    }

    [Theory]
    [InlineData("f = 1e999\n")]
    [InlineData("f = -1e999\n")]
    [InlineData("f = 1.7976931348623159e+309\n")]
    [InlineData("f = -1.7976931348623159e+309\n")]
    public void FloatOverflowPreservesNumericOverflowCode(string toml)
    {
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(toml));
        Assert.Equal(TomlErrorCode.NumericOverflow, ex.Code);
    }

    [Fact]
    public void Int64BoundaryValuesParseCorrectly()
    {
        using var doc = TomlDocument.Parse(
            "min = -9223372036854775808\n" +
            "max = 9223372036854775807\n");

        Assert.Equal(long.MinValue, doc["min"].Get<long>());
        Assert.Equal(long.MaxValue, doc["max"].Get<long>());
    }

    // ------------------------------------------------------------------
    // Array element traversal correctness and performance
    // ------------------------------------------------------------------

    [Fact]
    public void ArrayElementTraversalIsLinearAndCorrect()
    {
        const int count = 5000;
        var items = string.Join(", ", Enumerable.Range(0, count));
        var doc = TomlDocument.Parse($"arr = [{items}]\n");
        var arr = doc["arr"];

        Assert.Equal(count, arr.Count);

        var sw = Stopwatch.StartNew();
        long sum = 0;
        int n = arr.Count; // Count is O(children); hoist it like the legacy ArrayLength usage
        for (int i = 0; i < n; i++)
        {
            sum += arr[i].Get<long>();
        }
        sw.Stop();

        long expected = (long)count * (count - 1) / 2;
        Assert.Equal(expected, sum);
        // 5k elements should be fast
        Assert.True(sw.ElapsedMilliseconds < 500, $"Elapsed was {sw.ElapsedMilliseconds} ms");
    }

    // ------------------------------------------------------------------
    // MaxDepth clamping protects against stack overflow
    // ------------------------------------------------------------------

    [Fact]
    public void MaxDepthBeyondHardLimitThrowsArgumentOutOfRange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TomlDocument.Parse("a = 1\n", new TomlParseOptions { MaxDepth = 5000 }));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TomlDocument.Parse("a = 1\n", new TomlParseOptions { MaxDepth = 0 }));
    }

    // ------------------------------------------------------------------
    // TOML 1.1 additions & string escapes
    // ------------------------------------------------------------------

    [Fact]
    public void ValidXEscapeSequenceParses()
    {
        using var doc = TomlDocument.Parse("s = \"\\x41\\x7F\\x61\"\n");
        Assert.Equal("A\u007fa", doc["s"].Get<string>());
    }

    [Fact]
    public void Bare7FControlCharacterIsRejected()
    {
        var bytes = "s = \"\u007f\"\n"u8.ToArray();
        Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(bytes));
    }
}
