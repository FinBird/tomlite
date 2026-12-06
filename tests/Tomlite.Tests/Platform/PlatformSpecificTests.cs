using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace Tomlite.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class MacOsArm64FactAttribute : FactAttribute
{
    public MacOsArm64FactAttribute()
    {
        if (!(OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64))
        {
            Skip = "Runs only on native macOS Arm64 (Apple Silicon).";
        }
    }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Runs only on Windows hosts.";
        }
    }
}

/// <summary>
/// Platform-scoped tests validating Apple Silicon ARM64 execution (escaping Rosetta) and
/// Windows CRLF handling across scanning, trusted string decoding, and Preserve round-tripping.
/// </summary>
public sealed class PlatformSpecificTests
{
    [MacOsArm64Fact]
    public void MacOsArm64_RunsNativelyWithoutRosettaAndDecodesEscapedCorpusQuickly()
    {
        Assert.True(OperatingSystem.IsMacOS());
        Assert.Equal(Architecture.Arm64, RuntimeInformation.ProcessArchitecture);

        const int entryCount = 1_650;
        var sb = new StringBuilder(entryCount * 48);
        for (int i = 0; i < entryCount; i++)
        {
            sb.Append("key_").Append(i)
                .Append(" = \"alpha\\n\\t\\\"").Append(i)
                .Append("\\\\beta\\u00E9_").Append(i % 31).Append("\"\n");
        }
        byte[] escapedBytes = Encoding.UTF8.GetBytes(sb.ToString());

        for (int i = 0; i < 4; i++)
        {
            using var warmup = TomlDocument.Parse(escapedBytes);
            _ = warmup["key_0"].Get<string>();
        }

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 10; i++)
        {
            using var doc = TomlDocument.Parse(escapedBytes);
            for (int k = 0; k < entryCount; k += 250)
            {
                string actual = doc[$"key_{k}"].Get<string>();
                Assert.Equal($"alpha\n\t\"{k}\\beta\u00E9_{k % 31}", actual);
            }
        }
        sw.Stop();

        // Generous ceiling to catch catastrophic ARM64 Vector128 ExtractMostSignificantBits regressions without CI flakiness.
        Assert.True(
            sw.ElapsedMilliseconds < 2_500,
            $"10 escaped_strings parses on macOS Arm64 took {sw.ElapsedMilliseconds}ms (expected < 2,500ms).");
    }

    [WindowsFact]
    public void WindowsCrlf_IsPreservedAcrossScanningDecodingAndLosslessEditing()
    {
        const string input =
            "title = \"hello\\r\\nworld\" # keep comment\r\n" +
            "multi = \"\"\"\r\nline1\r\nline2 \\   \r\n\t  line3\r\n\"\"\"\r\n" +
            "\r\n" +
            "[section]\r\n" +
            "count = 1\r\n";

        byte[] utf8 = Encoding.UTF8.GetBytes(input);

        // 1. ScanBasicString on the CRLF-terminated single-line basic token and reject raw CR inside a single-line basic string.
        int basicStart = input.IndexOf("\"hello", StringComparison.Ordinal);
        int basicClose = input.IndexOf("# keep comment", StringComparison.Ordinal) - 1;
        while (basicClose > basicStart && utf8[basicClose] != (byte)'"') basicClose--;
        var basicLexer = new TomlLexer(utf8.AsSpan(basicStart), TomlVersion.Latest);
        TomlLexer.StringBody basicBody = basicLexer.ScanBasicString(allowMultiline: false);
        Assert.True(basicBody.BodyValidated);
        Assert.False(basicBody.IsMultiline);
        Assert.Equal(1, basicBody.Start);
        Assert.Equal(basicClose - basicStart - 1, basicBody.Length);

        TomlSyntaxException? rawCrEx = null;
        try
        {
            var badLexer = new TomlLexer("\"a\rb\""u8, TomlVersion.Latest);
            _ = badLexer.ScanBasicString(allowMultiline: false);
        }
        catch (TomlSyntaxException ex)
        {
            rawCrEx = ex;
        }
        Assert.NotNull(rawCrEx);
        Assert.Equal(TomlErrorCode.InvalidString, rawCrEx.Code);

        // 2. Lexer ScanMultilineBasic trims the opening CRLF and keeps internal CRLF bytes intact.
        int multiStart = input.IndexOf("\"\"\"", StringComparison.Ordinal);
        var lexer = new TomlLexer(utf8.AsSpan(multiStart), TomlVersion.Latest);
        TomlLexer.StringBody body = lexer.ScanMultilineBasic();
        Assert.True(body.BodyValidated);
        Assert.True(body.IsMultiline);

        // 2. Trusted decoder preserves internal CRLF while folding `\<ws>\r\n<ws>` continuations.
        ReadOnlySpan<byte> multiToken = utf8.AsSpan(multiStart, input.LastIndexOf("\"\"\"", StringComparison.Ordinal) + 3 - multiStart);
        string trustedDecoded = TomlValueDecoder.DecodeStringTrusted(multiToken);
        string untrustedDecoded = TomlValueDecoder.DecodeString(multiToken, multiToken, TomlVersion.Latest);
        Assert.Equal("line1\r\nline2 line3\r\n", untrustedDecoded);
        Assert.Equal(untrustedDecoded, trustedDecoded);

        // 3. Preserve edit keeps unedited CRLF lines byte-identical while updating edited scalar.
        using var doc = TomlDocument.Parse(utf8);
        Assert.Equal("hello\r\nworld", doc["title"].Get<string>());
        Assert.Equal("line1\r\nline2 line3\r\n", doc["multi"].Get<string>());

        doc.Edit(tx => tx.Upsert(["section", "count"], 2L));
        string saved = Encoding.UTF8.GetString(doc.ToUtf8Bytes(TomlWriteMode.Preserve));

        string expected =
            "title = \"hello\\r\\nworld\" # keep comment\r\n" +
            "multi = \"\"\"\r\nline1\r\nline2 \\   \r\n\t  line3\r\n\"\"\"\r\n" +
            "\r\n" +
            "[section]\r\n" +
            "count = 2\r\n";
        Assert.Equal(expected, saved);
    }
}
