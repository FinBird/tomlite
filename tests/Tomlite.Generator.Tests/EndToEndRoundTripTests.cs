using Tomlite;
using Tomlite.Generator.Tests.Samples;
using Xunit;

namespace Tomlite.Generator.Tests;

/// <summary>
/// True-consumer verification: the sample types live in this assembly, their
/// companions were generated at build time by the analyzer-referenced generator,
/// and these tests drive the generated code against the real Tomlite library.
/// </summary>
public sealed class EndToEndRoundTripTests
{
    private static Config CreateSampleConfig() => new()
    {
        Enabled = true,
        Count = -42,
        Size = 9_007_199_254_740_993L, // beyond int range: proves the long path
        Ratio = 0.1f,
        Weight = 3.14159265358979,
        Owner = "tomlite",
        Flags = new[] { true, false },
        Ports = new[] { 8000, 80, 443 },
        Ids = new long[] { long.MinValue, -1, long.MaxValue },
        Ratios = new float[] { 1.5f, -0.25f, 0.1f },
        Weights = new[] { 0.1, 2.75e10, 1e-300 },
        Tags = new[] { "a", "", "with \"quote\" and [bracket]" },
    };

    private static void AssertEquivalent(Config expected, Config actual)
    {
        Assert.Equal(expected.Enabled, actual.Enabled);
        Assert.Equal(expected.Count, actual.Count);
        Assert.Equal(expected.Size, actual.Size);
        Assert.Equal(expected.Ratio, actual.Ratio);
        Assert.Equal(expected.Weight, actual.Weight);
        Assert.Equal(expected.Owner, actual.Owner);
        Assert.Equal(expected.Flags, actual.Flags);
        Assert.Equal(expected.Ports, actual.Ports);
        Assert.Equal(expected.Ids, actual.Ids);
        Assert.Equal(expected.Ratios, actual.Ratios);
        Assert.Equal(expected.Weights, actual.Weights);
        Assert.Equal(expected.Tags, actual.Tags);
    }

    [Fact]
    public void ConfigRoundTripsThroughTomlString()
    {
        var original = CreateSampleConfig();

        using var document = TomlDocument.Create();
        ConfigTomlite.Write(document.Root, original);
        var toml = document.ToTomlString();

        using var parsed = TomlDocument.Parse(toml);
        var roundTripped = ConfigTomlite.Read(parsed.Root);

        AssertEquivalent(original, roundTripped);
    }

    [Fact]
    public void PointStructRoundTrips()
    {
        var original = new Point { X = -7, Y = 12 };

        using var document = TomlDocument.Create();
        PointTomlite.Write(document.Root, original);
        var toml = document.ToTomlString();

        using var parsed = TomlDocument.Parse(toml);
        var roundTripped = PointTomlite.Read(parsed.Root);

        Assert.Equal(original.X, roundTripped.X);
        Assert.Equal(original.Y, roundTripped.Y);
    }

    [Fact]
    public void ReadMissingKeysMapsToDefaults()
    {
        using var document = TomlDocument.Parse(string.Empty);

        var read = ConfigTomlite.Read(document.Root);

        // Scalars bind to CLR defaults; arrays bind to empty arrays (never null).
        Assert.False(read.Enabled);
        Assert.Equal(0, read.Count);
        Assert.Equal(0L, read.Size);
        Assert.Equal(0f, read.Ratio);
        Assert.Equal(0d, read.Weight);
        Assert.Null(read.Owner);
        Assert.Empty(read.Flags);
        Assert.Empty(read.Ports);
        Assert.Empty(read.Ids);
        Assert.Empty(read.Ratios);
        Assert.Empty(read.Weights);
        Assert.Empty(read.Tags);
    }

    [Theory]
    [InlineData("Owner")]
    [InlineData("Ports")]
    [InlineData("TagsElement")]
    public void NullMembersFailBeforeChangingDocument(string invalidMember)
    {
        var config = CreateSampleConfig();
        if (invalidMember == "Owner") config.Owner = null!;
        if (invalidMember == "Ports") config.Ports = null!;
        if (invalidMember == "TagsElement") config.Tags = ["valid", null!];
        using var document = TomlDocument.Parse("Existing = 1\n");
        var before = document.ToTomlString();

        var ex = Assert.ThrowsAny<ArgumentException>(() => ConfigTomlite.Write(document.Root, config));

        Assert.Contains(invalidMember == "TagsElement" ? "Tags" : invalidMember, ex.Message);
        Assert.Equal(before, document.ToTomlString());
    }

    [Fact]
    public void WriteReadsEachPropertyOnlyOnce()
    {
        var config = new GetterConfig();
        using var document = TomlDocument.Create();

        GetterConfigTomlite.Write(document.Root, config);

        Assert.Equal(1, config.Reads);
        Assert.Equal("value", document.Root["Name"].Get<string>());
    }

    [Fact]
    public void ReadWrongScalarTypeThrowsTypeMismatch()
    {
        using var document = TomlDocument.Parse("Enabled = \"yes\"\n");

        var exception = Assert.Throws<TomlTypeMismatchException>(() => ConfigTomlite.Read(document.Root));

        Assert.Equal(TomlKind.Boolean, exception.Expected);
    }

    [Fact]
    public void ReadScalarWhereArrayExpectedThrowsTypeMismatch()
    {
        // A present non-array value is a config error, not a missing key: the
        // generated Read must be loud about it.
        using var document = TomlDocument.Parse("Ports = 42\n");

        var exception = Assert.Throws<TomlTypeMismatchException>(() => ConfigTomlite.Read(document.Root));

        Assert.Equal(TomlKind.Array, exception.Expected);
    }

    [Fact]
    public void InternalTypeCompanionIsInternalAndRoundTrips()
    {
        Assert.True(typeof(InternalConfigTomlite).IsNotPublic);

        var original = new InternalConfig { Port = 8080, Host = "localhost" };
        using var document = TomlDocument.Create();
        InternalConfigTomlite.Write(document.Root, original);

        using var parsed = TomlDocument.Parse(document.ToTomlString());
        var roundTripped = InternalConfigTomlite.Read(parsed.Root);

        Assert.Equal(original.Port, roundTripped.Port);
        Assert.Equal(original.Host, roundTripped.Host);
    }

    [Fact]
    public void KeywordMembersRoundTripWithoutAtPrefixInTomlKeys()
    {
        var original = new KeywordConfig
        {
            @event = "startup",
            @class = 42,
            @float = 1.5f,
            @params = ["a", "b"],
        };

        using var document = TomlDocument.Create();
        KeywordConfigTomlite.Write(document.Root, original);
        var toml = document.ToTomlString();

        Assert.Contains("event = \"startup\"", toml);
        Assert.Contains("class = 42", toml);
        Assert.Contains("float = 1.5", toml);
        Assert.Contains("params = [\"a\", \"b\"]", toml);

        using var parsed = TomlDocument.Parse(toml);
        var roundTripped = KeywordConfigTomlite.Read(parsed.Root);

        Assert.Equal(original.@event, roundTripped.@event);
        Assert.Equal(original.@class, roundTripped.@class);
        Assert.Equal(original.@float, roundTripped.@float);
        Assert.Equal(original.@params, roundTripped.@params);
    }

    [Fact]
    public void AdvancedFeaturesRoundTrip()
    {
        var original = new AdvancedConfig
        {
            ServiceName = "edge-gateway",
            OptionalRetries = 3,
            OptionalThreshold = null,
            DefaultLevel = LogLevel.Warn,
            OverrideLevel = LogLevel.Error,
            AllowedLevels = [LogLevel.Info, LogLevel.Warn],
            PriorityLevels = [LogLevel.Error, LogLevel.Debug],
            Ports = [8080, 8443],
            Labels = ["prod", "eu-west"],
            ReleaseDate = new DateOnly(2026, 12, 6),
            DailyCutover = new TimeOnly(4, 30, 15),
            CreatedLocal = new DateTime(2026, 12, 6, 1, 2, 3, DateTimeKind.Unspecified),
            UpdatedAt = new DateTimeOffset(2026, 12, 6, 1, 2, 3, TimeSpan.FromHours(8)),
            TomlDate = new TomlLocalDate(2026, 5, 1),
            TomlTime = new TomlLocalTime(12, 34, 56, 123_456_789),
            TomlDateTime = new TomlLocalDateTime(new TomlLocalDate(2026, 5, 1), new TomlLocalTime(12, 34, 56)),
            TomlOffset = new TomlOffsetDateTime(new TomlLocalDate(2026, 5, 1), new TomlLocalTime(12, 34, 56), 0, isUtc: true),
            Origin = new Point { X = 10, Y = 20 },
            OptionalOrigin = new Point { X = -1, Y = -2 },
            PrimaryEndpoint = new EndpointSample { Host = "10.0.0.1", Port = 9000, MinLevel = LogLevel.Info },
            Fallbacks =
            [
                new EndpointSample { Host = "10.0.0.2", Port = 9001, MinLevel = LogLevel.Warn },
                new EndpointSample { Host = "10.0.0.3", Port = 9002, MinLevel = LogLevel.Error },
            ],
            Mirrors =
            [
                new EndpointSample { Host = "10.0.1.1", Port = 9100, MinLevel = LogLevel.Debug },
            ],
            RuntimeNotes = "should-not-serialize",
        };

        using var document = TomlDocument.Create();
        AdvancedConfigTomlite.Write(document.Root, original);
        var toml = document.ToTomlString();

        Assert.Contains("service_name = \"edge-gateway\"", toml);
        Assert.DoesNotContain("OptionalThreshold", toml);
        Assert.DoesNotContain("RuntimeNotes", toml);
        Assert.DoesNotContain("should-not-serialize", toml);
        Assert.Contains("[[Fallbacks]]", toml);
        Assert.Contains("[[Mirrors]]", toml);

        using var parsed = TomlDocument.Parse(toml);
        var roundTripped = AdvancedConfigTomlite.Read(parsed.Root);

        Assert.Equal(original.ServiceName, roundTripped.ServiceName);
        Assert.Equal(original.OptionalRetries, roundTripped.OptionalRetries);
        Assert.Null(roundTripped.OptionalThreshold);
        Assert.Equal(original.DefaultLevel, roundTripped.DefaultLevel);
        Assert.Equal(original.OverrideLevel, roundTripped.OverrideLevel);
        Assert.Equal(original.AllowedLevels, roundTripped.AllowedLevels);
        Assert.Equal(original.PriorityLevels, roundTripped.PriorityLevels);
        Assert.Equal(original.Ports, roundTripped.Ports);
        Assert.Equal(original.Labels, roundTripped.Labels);
        Assert.Equal(original.ReleaseDate, roundTripped.ReleaseDate);
        Assert.Equal(original.DailyCutover, roundTripped.DailyCutover);
        Assert.Equal(original.CreatedLocal, roundTripped.CreatedLocal);
        Assert.Equal(original.UpdatedAt, roundTripped.UpdatedAt);
        Assert.Equal(original.TomlDate, roundTripped.TomlDate);
        Assert.Equal(original.TomlTime, roundTripped.TomlTime);
        Assert.Equal(original.TomlDateTime, roundTripped.TomlDateTime);
        Assert.Equal(original.TomlOffset, roundTripped.TomlOffset);
        Assert.Equal(original.Origin.X, roundTripped.Origin.X);
        Assert.Equal(original.Origin.Y, roundTripped.Origin.Y);
        Assert.NotNull(roundTripped.OptionalOrigin);
        Assert.Equal(-1, roundTripped.OptionalOrigin!.Value.X);
        Assert.NotNull(roundTripped.PrimaryEndpoint);
        Assert.Equal("10.0.0.1", roundTripped.PrimaryEndpoint!.Host);
        Assert.Equal(9000, roundTripped.PrimaryEndpoint.Port);
        Assert.Equal(LogLevel.Info, roundTripped.PrimaryEndpoint.MinLevel);
        Assert.Equal(2, roundTripped.Fallbacks.Length);
        Assert.Equal(9002, roundTripped.Fallbacks[1].Port);
        Assert.Single(roundTripped.Mirrors);
        Assert.Equal(9100, roundTripped.Mirrors[0].Port);
        Assert.Equal("ignored", roundTripped.RuntimeNotes);
    }

    [Fact]
    public void EnumCaseInsensitiveParsingAndInvalidValueRejected()
    {
        using var okDoc = TomlDocument.Parse("ServiceName = \"svc\"\nservice_name = \"svc\"\nDefaultLevel = \"warn\"\n");
        var ok = AdvancedConfigTomlite.Read(okDoc.Root);
        Assert.Equal(LogLevel.Warn, ok.DefaultLevel);

        using var badDoc = TomlDocument.Parse("service_name = \"svc\"\nDefaultLevel = \"not_a_level\"\n");
        Assert.Throws<TomlException>(() => AdvancedConfigTomlite.Read(badDoc.Root));
    }

    [Fact]
    public void RequiredMembersWithoutSetsRequiredMembersRoundTrip()
    {
        var original = new RequiredNoAttributeConfig
        {
            Id = "req-01",
            Retries = 5,
            Note = "ok",
        };

        using var document = TomlDocument.Create();
        RequiredNoAttributeConfigTomlite.Write(document.Root, original);

        using var parsed = TomlDocument.Parse(document.ToTomlString());
        var roundTripped = RequiredNoAttributeConfigTomlite.Read(parsed.Root);

        Assert.Equal("req-01", roundTripped.Id);
        Assert.Equal(5, roundTripped.Retries);
        Assert.Equal("ok", roundTripped.Note);
    }

    [Fact]
    public void RecordsReadOnlyCollectionsAndCSharp14FieldKeywordRoundTrip()
    {
        var rec = new RecordServiceConfig
        {
            ServiceName = "alpha",
            Port = 9090,
            Tags = ["v1", "edge"],
            Endpoints = [new EndpointSample { Host = "127.0.0.1", Port = 8080, MinLevel = LogLevel.Info }],
        };

        using var recDoc = TomlDocument.Create();
        RecordServiceConfigTomlite.Write(recDoc.Root, rec);
        using var recParsed = TomlDocument.Parse(recDoc.ToTomlString());
        var recOut = RecordServiceConfigTomlite.Read(recParsed.Root);
        Assert.Equal(rec.ServiceName, recOut.ServiceName);
        Assert.Equal(rec.Port, recOut.Port);
        Assert.Equal(["v1", "edge"], recOut.Tags);
        var endpoint = Assert.Single(recOut.Endpoints);
        Assert.Equal(8080, endpoint.Port);

        var pt = new RecordPoint(-3, 42);
        using var ptDoc = TomlDocument.Create();
        RecordPointTomlite.Write(ptDoc.Root, pt);
        using var ptParsed = TomlDocument.Parse(ptDoc.ToTomlString());
        Assert.Equal(pt, RecordPointTomlite.Read(ptParsed.Root));

        var cfg = new Net10ReadOnlyAndFieldConfig
        {
            NormalizedHost = "  API.Internal  ",
            Ports = new CustomReadOnlyCollection<int>([80, 443]).Items,
            Regions = new CustomReadOnlyCollection<string>(["us-east", "eu-west"]),
            Levels = new List<LogLevel> { LogLevel.Info, LogLevel.Warn },
            AuditLevels = new CustomReadOnlyCollection<LogLevel>([LogLevel.Error]),
            PrimaryList = [new EndpointSample { Host = "10.0.0.1", Port = 7000, MinLevel = LogLevel.Debug }],
            BackupCollection = new CustomReadOnlyCollection<EndpointSample>([new EndpointSample { Host = "10.0.0.2", Port = 7001, MinLevel = LogLevel.Error }]),
        };

        using var cfgDoc = TomlDocument.Create();
        Net10ReadOnlyAndFieldConfigTomlite.Write(cfgDoc.Root, cfg);
        using var cfgParsed = TomlDocument.Parse(cfgDoc.ToTomlString());
        var cfgOut = Net10ReadOnlyAndFieldConfigTomlite.Read(cfgParsed.Root);

        Assert.Equal("api.internal", cfgOut.NormalizedHost);
        Assert.Equal([80, 443], cfgOut.Ports);
        Assert.Equal(["us-east", "eu-west"], cfgOut.Regions);
        Assert.Equal([LogLevel.Info, LogLevel.Warn], cfgOut.Levels);
        Assert.Equal([LogLevel.Error], cfgOut.AuditLevels);
        Assert.Equal(7000, Assert.Single(cfgOut.PrimaryList).Port);
        Assert.Equal(7001, Assert.Single(cfgOut.BackupCollection).Port);
    }

    private sealed class CustomReadOnlyCollection<T>(T[] items) : IReadOnlyCollection<T>
    {
        public T[] Items => items;
        public int Count => items.Length;
        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)items).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
