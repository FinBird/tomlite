using System.Text;
using Xunit;

namespace Tomlite.Tests;

public class WhitespaceScanTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(4095)]
    [InlineData(4096)]
    public void SkipsOnlySpacesAndTabsFromTheCurrentPosition(int length)
    {
        string whitespace = string.Concat(Enumerable.Range(0, length).Select(i => i % 2 == 0 ? ' ' : '\t'));
        byte[] input = Encoding.UTF8.GetBytes("prefix" + whitespace + "value");
        var lexer = new TomlLexer(input) { Position = 6 };

        Assert.Equal(length, lexer.SkipSpacesTabs());
        Assert.Equal(6 + length, lexer.Position);
        Assert.Equal((byte)'v', lexer.Current);
        Assert.Equal(0, lexer.SkipSpacesTabs());
        Assert.Equal(6 + length, lexer.Position);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(16)]
    [InlineData(4096)]
    public void StopsAtEofWithoutAdvancingPastIt(int length)
    {
        var lexer = new TomlLexer(Encoding.UTF8.GetBytes("key" + new string('\t', length))) { Position = 3 };

        Assert.Equal(length, lexer.SkipSpacesTabs());
        Assert.True(lexer.IsEof);
        Assert.Equal(3 + length, lexer.Position);
        Assert.Equal(0, lexer.SkipSpacesTabs());
        Assert.Equal(3 + length, lexer.Position);
    }

    [Theory]
    [InlineData('\n')]
    [InlineData('\r')]
    [InlineData('\v')]
    [InlineData('\f')]
    [InlineData('\0')]
    [InlineData('#')]
    [InlineData('=')]
    public void DoesNotConsumeOtherTokenOrControlBytes(char next)
    {
        var lexer = new TomlLexer(Encoding.UTF8.GetBytes(" \t" + next));

        Assert.Equal(2, lexer.SkipSpacesTabs());
        Assert.Equal(2, lexer.Position);
        Assert.Equal((byte)next, lexer.Current);
        Assert.Equal(0, lexer.SkipSpacesTabs());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(32)]
    [InlineData(4096)]
    public void PublicParsePreservesWhitespaceAroundKeysAndValues(int length)
    {
        string whitespace = new(' ', length);
        string text = $"{whitespace}[{whitespace}section{whitespace}]{whitespace}\r\n"
            + $"{whitespace}a{whitespace}.{whitespace}b{whitespace}={whitespace}1{whitespace}# kept\r\n"
            + whitespace;
        using var doc = TomlDocument.Parse(text);

        Assert.Equal(1L, doc.Get<long>("section", "a", "b"));
        Assert.Equal(text, doc.ToTomlString());
    }
}
