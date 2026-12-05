using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Date-time fidelity: read values keep their exact lexical form (CONTRACTS §1/§5), and writing
/// a struct that cannot be represented as a valid TOML date-time is rejected instead of emitting
/// a document our parser would refuse.
/// </summary>
public class DateRoundTripTests
{
    // ------------------------------------------------------------------
    // Lexical preservation on read
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("1979-05-27T07:32:00Z")]
    [InlineData("1979-05-27T00:32:00-07:00")]
    [InlineData("1979-05-27T00:32:00.999999+13:45")]
    [InlineData("1979-05-27 07:32:00Z")]
    public void OffsetDateTimesKeepTheirExactText(string value)
    {
        using var doc = TomlDocument.Parse($"x = {value}\n");

        Assert.Equal(TomlKind.OffsetDateTime, doc["x"].Kind);
        Assert.Equal(value, doc["x"].GetDateTimeRaw());
    }

    [Theory]
    [InlineData("1979-05-27T07:32:00")]
    [InlineData("1979-05-27 07:32:00")]
    [InlineData("1979-05-27T07:32:00.123")]
    [InlineData("1979-05-27T07:32")]
    public void LocalDateTimesKeepTheirExactText(string value)
    {
        using var doc = TomlDocument.Parse($"x = {value}\n");

        Assert.Equal(TomlKind.LocalDateTime, doc["x"].Kind);
        Assert.Equal(value, doc["x"].GetDateTimeRaw());
    }

    [Theory]
    [InlineData("1979-05-27")]
    [InlineData("0001-01-01")]
    [InlineData("9999-12-31")]
    [InlineData("2020-02-29")]
    public void LocalDatesKeepTheirExactText(string value)
    {
        using var doc = TomlDocument.Parse($"x = {value}\n");

        Assert.Equal(TomlKind.LocalDate, doc["x"].Kind);
        Assert.Equal(value, doc["x"].GetDateTimeRaw());
    }

    [Theory]
    [InlineData("07:32:00")]
    [InlineData("07:32")]
    [InlineData("00:00:00")]
    [InlineData("23:59:60")]
    [InlineData("07:32:00.999999999")]
    [InlineData("07:32:00.123")]
    public void LocalTimesKeepTheirExactText(string value)
    {
        using var doc = TomlDocument.Parse($"x = {value}\n");

        Assert.Equal(TomlKind.LocalTime, doc["x"].Kind);
        Assert.Equal(value, doc["x"].GetDateTimeRaw());
    }

    [Fact]
    public void UnmodifiedDateTimeValuesRoundTripByteForByte()
    {
        const string source =
            "odt = 1979-05-27T00:32:00-07:00\n" +
            "ldt = 1979-05-27 07:32:00.999999\n" +
            "ld = 1979-05-27\n" +
            "lt = 07:32\n";

        using var doc = TomlDocument.Parse(source);
        TestUtil.AssertBytesEqual(TestUtil.Utf8(source), doc.ToUtf8Bytes());
    }

    [Fact]
    public void EditingAnotherKeyDoesNotRewriteDateTimes()
    {
        const string source = "a = 1\nt = 1979-05-27T00:32:00.999999-07:00\n";

        using var doc = TomlDocument.Parse(source);
        doc.Root["a"] = 2L;

        Assert.Equal(
            "a = 2\nt = 1979-05-27T00:32:00.999999-07:00\n",
            TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void DateTimeInAnArrayKeepsItsText()
    {
        using var doc = TomlDocument.Parse("a = [1979-05-27, 07:32:00, 1979-05-27T07:32:00Z]\n");

        Assert.Equal("1979-05-27", doc["a"][0].GetDateTimeRaw());
        Assert.Equal("07:32:00", doc["a"][1].GetDateTimeRaw());
        Assert.Equal("1979-05-27T07:32:00Z", doc["a"][2].GetDateTimeRaw());
    }

    // ------------------------------------------------------------------
    // Invalid structs are rejected on write
    // ------------------------------------------------------------------

    [Theory]
    [InlineData(2020, 13, 1)]
    [InlineData(2020, 0, 1)]
    [InlineData(2020, 1, 32)]
    [InlineData(2020, 1, 0)]
    [InlineData(2021, 2, 29)]
    [InlineData(2020, 4, 31)]
    [InlineData(10000, 1, 1)]
    [InlineData(-1, 1, 1)]
    public void UpsertingAnInvalidDateThrowsUnsupportedEdit(int year, int month, int day)
    {
        using var doc = TomlDocument.Create();

        Assert.Throws<TomlUnsupportedEditException>(
            () => doc.Root["d"] = new TomlLocalDate(year, month, day));
    }

    [Theory]
    [InlineData(24, 0, 0, 0)]
    [InlineData(0, 60, 0, 0)]
    [InlineData(0, 0, 61, 0)]
    [InlineData(0, 0, 0, 1_000_000_000)]
    [InlineData(0, 0, 0, -1)]
    public void UpsertingAnInvalidTimeThrowsUnsupportedEdit(int h, int m, int s, int nanos)
    {
        using var doc = TomlDocument.Create();

        Assert.Throws<TomlUnsupportedEditException>(
            () => doc.Root["t"] = new TomlLocalTime(h, m, s, nanos));
    }

    [Theory]
    [InlineData(24 * 60)]
    [InlineData(-24 * 60)]
    [InlineData(int.MaxValue)]
    public void UpsertingAnInvalidOffsetThrowsUnsupportedEdit(int offsetMinutes)
    {
        using var doc = TomlDocument.Create();

        var badOffset = new TomlOffsetDateTime(new TomlLocalDate(2020, 1, 1), new TomlLocalTime(0, 0, 0), offsetMinutes);
        Assert.Throws<TomlUnsupportedEditException>(() => doc.Root["o"] = badOffset);
    }

    [Fact]
    public void UpsertingAnInvalidLocalDateTimeThrowsUnsupportedEdit()
    {
        using var doc = TomlDocument.Create();

        var badLocal = new TomlLocalDateTime(new TomlLocalDate(2020, 2, 30), new TomlLocalTime(0, 0, 0));
        Assert.Throws<TomlUnsupportedEditException>(() => doc.Root["dt"] = badLocal);
    }

    [Fact]
    public void InvalidDateTimeLeavesTheDocumentUnchanged()
    {
        using var doc = TomlDocument.Parse("a = 1\n");
        byte[] before = doc.ToUtf8Bytes();

        Assert.Throws<TomlUnsupportedEditException>(
            () => doc.Root["d"] = new TomlLocalDate(2020, 13, 1));

        TestUtil.AssertBytesEqual(before, doc.ToUtf8Bytes());
    }

    // ------------------------------------------------------------------
    // Valid structs round-trip through an edit
    // ------------------------------------------------------------------

    [Fact]
    public void UpsertedDateTimesReparseToTheSameComponents()
    {
        var date = new TomlLocalDate(2024, 2, 29);
        var time = new TomlLocalTime(13, 45, 30, 123456789);
        var ldt = new TomlLocalDateTime(date, time);
        var odt = new TomlOffsetDateTime(date, time, -330);

        using var doc = TomlDocument.Create();
        doc.Root["ld"] = date;
        doc.Root["lt"] = time;
        doc.Root["ldt"] = ldt;
        doc.Root["odt"] = odt;

        using var reread = TomlDocument.Parse(doc.ToUtf8Bytes());

        Assert.Equal("2024-02-29", reread["ld"].GetDateTimeRaw());
        Assert.Equal("13:45:30.123456789", reread["lt"].GetDateTimeRaw());
        Assert.Equal("2024-02-29T13:45:30.123456789", reread["ldt"].GetDateTimeRaw());
        Assert.Equal("2024-02-29T13:45:30.123456789-05:30", reread["odt"].GetDateTimeRaw());
    }

    [Fact]
    public void UtcOffsetIsWrittenAsZ()
    {
        var odt = new TomlOffsetDateTime(
            new TomlLocalDate(2020, 6, 1), new TomlLocalTime(12, 0, 0), 0, isUtc: true);

        using var doc = TomlDocument.Create();
        doc.Root["o"] = odt;

        Assert.Contains("2020-06-01T12:00:00Z", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void ZeroOffsetWithoutUtcFlagIsWrittenAsPlusZero()
    {
        var odt = new TomlOffsetDateTime(
            new TomlLocalDate(2020, 6, 1), new TomlLocalTime(12, 0, 0), 0);

        using var doc = TomlDocument.Create();
        doc.Root["o"] = odt;

        Assert.Contains("2020-06-01T12:00:00+00:00", TestUtil.Str(doc.ToUtf8Bytes()));
    }

    [Fact]
    public void DateTimeHelperStructsRoundTripTheirToString()
    {
        Assert.Equal("1979-05-27", new TomlLocalDate(1979, 5, 27).ToString());
        Assert.Equal("07:32:00", new TomlLocalTime(7, 32, 0).ToString());
        Assert.Equal("07:32:00.123", new TomlLocalTime(7, 32, 0, 123_000_000).ToString());
        Assert.Equal(
            "1979-05-27T07:32:00",
            new TomlLocalDateTime(new TomlLocalDate(1979, 5, 27), new TomlLocalTime(7, 32, 0)).ToString());
    }

    [Fact]
    public void DateTimeStructsImplementValueEquality()
    {
        Assert.Equal(new TomlLocalDate(2020, 1, 2), new TomlLocalDate(2020, 1, 2));
        Assert.NotEqual(new TomlLocalDate(2020, 1, 2), new TomlLocalDate(2020, 1, 3));
        Assert.Equal(new TomlLocalTime(1, 2, 3, 4), new TomlLocalTime(1, 2, 3, 4));
        Assert.Equal(
            new TomlOffsetDateTime(new TomlLocalDate(2020, 1, 1), new TomlLocalTime(0, 0, 0), 60),
            new TomlOffsetDateTime(new TomlLocalDate(2020, 1, 1), new TomlLocalTime(0, 0, 0), 60));
    }

    [Fact]
    public void TryParseValidatesComponents()
    {
        Assert.True(TomlLocalDate.TryParse("2020-02-29", out var leap));
        Assert.Equal(new TomlLocalDate(2020, 2, 29), leap);

        Assert.False(TomlLocalDate.TryParse("2021-02-29", out _));
        Assert.False(TomlLocalDate.TryParse("2020-13-01", out _));

        Assert.True(TomlLocalTime.TryParse("07:32", out var time));
        Assert.Equal(new TomlLocalTime(7, 32, 0), time);

        Assert.False(TomlLocalTime.TryParse("24:00", out _));
    }

    [Fact]
    public void TryParseRejectsTrailingCharacters()
    {
        Assert.False(TomlLocalDate.TryParse("2020-01-01x", out _));
        Assert.False(TomlLocalDate.TryParse("2020-01-01 ", out _));
        Assert.False(TomlLocalTime.TryParse("07:32junk", out _));
        Assert.False(TomlLocalTime.TryParse("07:32:00.", out _));
        Assert.False(TomlLocalTime.TryParse("07:32 ", out _));

        // Full-consumption must not break exact-length inputs.
        Assert.True(TomlLocalDate.TryParse("2020-01-01", out _));
        Assert.True(TomlLocalTime.TryParse("07:32:00.123", out _));
    }

    [Fact]
    public void UtcOffsetToStringWritesZ()
    {
        var utc = new TomlOffsetDateTime(
            new TomlLocalDate(2020, 6, 1), new TomlLocalTime(12, 0, 0), 0, isUtc: true);
        Assert.Equal("2020-06-01T12:00:00Z", utc.ToString());
    }

    [Fact]
    public void OffsetToStringWritesSignedOffset()
    {
        var minus = new TomlOffsetDateTime(
            new TomlLocalDate(2020, 6, 1), new TomlLocalTime(12, 0, 0), -330);
        var plus = new TomlOffsetDateTime(
            new TomlLocalDate(2020, 6, 1), new TomlLocalTime(12, 0, 0), 390);

        Assert.Equal("2020-06-01T12:00:00-05:30", minus.ToString());
        Assert.Equal("2020-06-01T12:00:00+06:30", plus.ToString());
    }

    [Fact]
    public void TypedDateTimeGettersReturnExpectedValues()
    {
        const string toml =
            "odt = 1979-05-27T07:32:00Z\n" +
            "ldt = 1979-05-27T07:32:00\n" +
            "ld = 1979-05-27\n" +
            "lt = 07:32:00\n";

        using var doc = TomlDocument.Parse(toml);
        var root = doc.Root;

        var odt = doc["odt"].Get<TomlOffsetDateTime>();
        Assert.True(odt.IsUtc);
        Assert.Equal(new TomlLocalDate(1979, 5, 27), odt.Date);
        Assert.Equal(new TomlLocalTime(7, 32, 0), odt.Time);

        var ldt = doc["ldt"].Get<TomlLocalDateTime>();
        Assert.Equal(new TomlLocalDate(1979, 5, 27), ldt.Date);
        Assert.Equal(new TomlLocalTime(7, 32, 0), ldt.Time);

        var ld = doc["ld"].Get<TomlLocalDate>();
        Assert.Equal(new TomlLocalDate(1979, 5, 27), ld);

        var lt = doc["lt"].Get<TomlLocalTime>();
        Assert.Equal(new TomlLocalTime(7, 32, 0), lt);

        // Section Getters with default
        Assert.Equal(odt, root["odt"].Get<TomlOffsetDateTime>());
        Assert.Equal(ldt, root["ldt"].Get<TomlLocalDateTime>());
        Assert.Equal(ld, root["ld"].Get<TomlLocalDate>());
        Assert.Equal(lt, root["lt"].Get<TomlLocalTime>());

        // TryGetters
        Assert.True(root["odt"].TryGet<TomlOffsetDateTime>(out var tryOdt));
        Assert.Equal(odt, tryOdt);
        Assert.True(root["ldt"].TryGet<TomlLocalDateTime>(out var tryLdt));
        Assert.Equal(ldt, tryLdt);
        Assert.True(root["ld"].TryGet<TomlLocalDate>(out var tryLd));
        Assert.Equal(ld, tryLd);
        Assert.True(root["lt"].TryGet<TomlLocalTime>(out var tryLt));
        Assert.Equal(lt, tryLt);

        // Missing key returns false / default
        Assert.False(root["missing"].TryGet<TomlLocalDate>(out _));
        Assert.Equal(new TomlLocalDate(2000, 1, 1), root["missing"].Get(new TomlLocalDate(2000, 1, 1)));

        // Type mismatch throws
        Assert.Throws<TomlTypeMismatchException>(() => doc["ld"].Get<TomlLocalTime>());
        Assert.Throws<TomlTypeMismatchException>(() => root["ld"].Get<TomlLocalTime>());
        Assert.False(root["ld"].TryGet<TomlLocalTime>(out _));
    }
}
