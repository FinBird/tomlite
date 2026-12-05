using System.Text;
using Xunit;

namespace Tomlite.Tests;

public class ParseValidationBoundaryTests
{
    [Theory]
    [InlineData(TomlVersion.V1_0)]
    [InlineData(TomlVersion.V1_1)]
    public void UnicodeEscapes_RejectInvalidScalarsDuringParse(TomlVersion version)
    {
        string[] invalid = ["80000000", "FFFFFFFF", "7FFFFFFF", "00110000", "0000D800", "0000DFFF"];
        foreach (string digits in invalid)
        {
            foreach (string value in new[] { $"\"\\U{digits}\"", $"\"\"\"\\U{digits}\"\"\"", $"[\"\\U{digits}\"]" })
            {
                var ex = Assert.Throws<TomlSyntaxException>(() =>
                    TomlDocument.Parse("s = " + value, new() { Version = version }));
                Assert.Equal(TomlErrorCode.InvalidEscape, ex.Code);
            }
        }
    }

    [Theory]
    [InlineData(TomlVersion.V1_0)]
    [InlineData(TomlVersion.V1_1)]
    public void UnicodeEscapes_AcceptValidBoundaries(TomlVersion version)
    {
        foreach (int scalar in new[] { 0, 0xD7FF, 0xE000, 0x10FFFF })
        {
            using var doc = TomlDocument.Parse($"s = \"\\U{scalar:X8}\"", new() { Version = version });
            Assert.Equal(char.ConvertFromUtf32(scalar), doc["s"].Get<string>());
        }
    }

    [Theory]
    [InlineData("01")]
    [InlineData("1__2")]
    [InlineData("0xGG")]
    [InlineData("+0x1")]
    [InlineData("1_")]
    [InlineData("9223372036854775808")]
    public void InvalidIntegers_ReportTokenCoordinates(string token)
    {
        foreach (string newline in new[] { "\n", "\r\n" })
        {
            string prefix = "first = \"你好\"" + newline + newline + "    value = ";
            var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(prefix + token));
            Assert.Equal(Encoding.UTF8.GetByteCount(prefix), ex.ByteOffset);
            Assert.Equal(token.Length, ex.ByteLength);
            Assert.Equal(3, ex.Line);
            Assert.Equal(13, ex.Column);
        }
    }
}
