using Xunit;

namespace Tomlite.Tests;

public class TomlVersionTests
{
    private static readonly TomlParseOptions Options10 = new() { Version = TomlVersion.V1_0 };
    private static readonly TomlParseOptions Options11 = new() { Version = TomlVersion.V1_1 };

    [Fact]
    public void Version_DefaultIsLatestAndV1_1()
    {
        Assert.Equal(TomlVersion.V1_1, TomlVersion.Latest);
        var options = new TomlParseOptions();
        Assert.Equal(TomlVersion.Latest, options.Version);
        var saveOptions = new TomlSaveOptions();
        Assert.Equal(TomlVersion.Latest, saveOptions.Version);
    }

    [Fact]
    public void EscapeHex_AllowedIn11_RejectedIn10()
    {
        const string toml = "msg = \"hello \\x41 world\"\n";

        // TOML 1.1 allows \xHH
        var doc11 = TomlDocument.Parse(toml, Options11);
        Assert.Equal("hello A world", doc11["msg"].Get<string>());

        // TOML 1.0 forbids \xHH
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(toml, Options10));
        Assert.Equal(TomlErrorCode.InvalidEscape, ex.Code);
    }

    [Fact]
    public void EscapeE_AllowedIn11_RejectedIn10()
    {
        const string toml = "esc = \"prefix\\esuffix\"\n";

        // TOML 1.1 allows \e
        var doc11 = TomlDocument.Parse(toml, Options11);
        Assert.Equal("prefix\u001Bsuffix", doc11["esc"].Get<string>());

        // TOML 1.0 forbids \e
        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(toml, Options10));
        Assert.Equal(TomlErrorCode.InvalidEscape, ex.Code);
    }

    [Fact]
    public void QuotedKey_EscapeInKey_AllowedIn11_RejectedIn10()
    {
        const string tomlHex = "\"k\\x41\" = 1\n";

        var doc11 = TomlDocument.Parse(tomlHex, Options11);
        Assert.Equal(1, doc11["kA"].Get<long>());

        var exHex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(tomlHex, Options10));
        Assert.Equal(TomlErrorCode.InvalidEscape, exHex.Code);

        const string tomlE = "\"k\\e\" = 2\n";
        var doc11E = TomlDocument.Parse(tomlE, Options11);
        Assert.Equal(2, doc11E["k\u001B"].Get<long>());

        var exE = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(tomlE, Options10));
        Assert.Equal(TomlErrorCode.InvalidEscape, exE.Code);
    }

    [Fact]
    public void InlineTable_TrailingComma_AllowedIn11_RejectedIn10()
    {
        const string toml = "tbl = { a = 1, b = 2, }\n";

        var doc11 = TomlDocument.Parse(toml, Options11);
        Assert.Equal(1, (int)doc11["tbl"]["a"]);
        Assert.Equal(2, (int)doc11["tbl"]["b"]);

        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(toml, Options10));
        Assert.Equal(TomlErrorCode.UnexpectedToken, ex.Code);
    }

    [Fact]
    public void InlineTable_Newlines_AllowedIn11_RejectedIn10()
    {
        const string toml = "tbl = {\n  a = 1,\n  b = 2\n}\n";

        var doc11 = TomlDocument.Parse(toml, Options11);
        Assert.Equal(1, (int)doc11["tbl"]["a"]);
        Assert.Equal(2, (int)doc11["tbl"]["b"]);

        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(toml, Options10));
        Assert.Equal(TomlErrorCode.UnexpectedToken, ex.Code);
    }

    [Fact]
    public void InlineTable_Comments_AllowedIn11_RejectedIn10()
    {
        const string toml = "tbl = { a = 1, # comment\n b = 2 }\n";

        var doc11 = TomlDocument.Parse(toml, Options11);
        Assert.Equal(1, (int)doc11["tbl"]["a"]);
        Assert.Equal(2, (int)doc11["tbl"]["b"]);

        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(toml, Options10));
        Assert.Equal(TomlErrorCode.UnexpectedToken, ex.Code);
    }

    [Fact]
    public void LocalTime_WithoutSeconds_AllowedIn11_RejectedIn10()
    {
        const string toml = "t = 07:32\n";

        var doc11 = TomlDocument.Parse(toml, Options11);
        Assert.Equal(new TomlLocalTime(7, 32, 0), doc11["t"].Get<TomlLocalTime>());

        var ex = Assert.Throws<TomlSyntaxException>(() => TomlDocument.Parse(toml, Options10));
        Assert.Equal(TomlErrorCode.InvalidDateTime, ex.Code);
    }

    [Fact]
    public void LocalTime_WithSeconds_AllowedInBoth10And11()
    {
        const string toml = "t = 07:32:45\n";

        var doc11 = TomlDocument.Parse(toml, Options11);
        Assert.Equal(new TomlLocalTime(7, 32, 45), doc11["t"].Get<TomlLocalTime>());

        var doc10 = TomlDocument.Parse(toml, Options10);
        Assert.Equal(new TomlLocalTime(7, 32, 45), doc10["t"].Get<TomlLocalTime>());
    }

    [Fact]
    public void Array_TrailingComma_AllowedInBoth10And11()
    {
        const string toml = "arr = [ 1, 2, 3, ]\n";

        var doc11 = TomlDocument.Parse(toml, Options11);
        Assert.Equal(3, doc11.Root["arr"].Count);

        var doc10 = TomlDocument.Parse(toml, Options10);
        Assert.Equal(3, doc10.Root["arr"].Count);
    }

    [Fact]
    public void Standard10Features_ParseCleanlyIn10()
    {
        const string toml = """
            title = "TOML 1.0 Document"
            [owner]
            name = "Tom Preston-Werner"
            dob = 1979-05-27T07:32:00-08:00

            [database]
            server = "192.168.1.1"
            ports = [ 8001, 8001, 8002 ]
            connection_max = 5000
            enabled = true

            [clients]
            data = [ ["gamma", "delta"], [1, 2] ]

            [servers.alpha]
            ip = "10.0.0.1"
            dc = "eqdc10"

            [servers.beta]
            ip = "10.0.0.2"
            dc = "eqdc10"
            """;

        var doc = TomlDocument.Parse(toml, Options10);
        Assert.Equal("TOML 1.0 Document", doc["title"]);
        Assert.Equal("Tom Preston-Werner", doc["owner"]["name"].Get<string>());
        Assert.Equal(5000, (long)doc["database"]["connection_max"]);
        Assert.True((bool)doc["database"]["enabled"]);
        Assert.Equal("10.0.0.1", doc["servers"]["alpha"]["ip"].Get<string>());
    }
}
