namespace Tomlite.Generator.Tests.Samples;

public enum LogLevel
{
    Debug,
    Info,
    Warn,
    Error,
}

[TomlSerializable]
public sealed class Config
{
    public bool Enabled { get; set; }
    public int Count { get; set; }
    public long Size { get; set; }
    public float Ratio { get; set; }
    public double Weight { get; set; }
    public string Owner { get; set; } = "";
    public bool[] Flags { get; set; } = [];
    public int[] Ports { get; set; } = [];
    public long[] Ids { get; set; } = [];
    public float[] Ratios { get; set; } = [];
    public double[] Weights { get; set; } = [];
    public string[] Tags { get; set; } = [];
}

[TomlSerializable]
public struct Point
{
    public int X { get; set; }
    public int Y { get; set; }
}

[TomlSerializable]
internal sealed class InternalConfig
{
    public int Port { get; set; }
    public string Host { get; set; } = "";
}

[TomlSerializable]
public sealed class KeywordConfig
{
    public string @event { get; set; } = "";
    public int @class { get; set; }
    public float @float { get; set; }
    public string[] @params { get; set; } = [];
}

[TomlSerializable]
internal sealed class GetterConfig
{
    [TomlIgnore]
    public int Reads { get; private set; }
    public string Name
    {
        get
        {
            Reads++;
            return "value";
        }
        set { }
    }
}

[TomlSerializable]
public sealed class EndpointSample
{
    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
    public EndpointSample() { }

    [TomlPropertyName("listen_host")]
    public string Host { get; init; } = "";

    [TomlPropertyName("listen_port")]
    public required int Port { get; init; }

    public LogLevel MinLevel { get; set; }
}

[TomlSerializable]
public sealed class AdvancedConfig
{
    [TomlPropertyName("service_name")]
    public string ServiceName { get; init; } = "";

    public int? OptionalRetries { get; set; }
    public double? OptionalThreshold { get; set; }
    public LogLevel DefaultLevel { get; set; }
    public LogLevel? OverrideLevel { get; set; }
    public LogLevel[] AllowedLevels { get; set; } = [];
    public List<LogLevel> PriorityLevels { get; set; } = [];

    public List<int> Ports { get; set; } = [];
    public List<string> Labels { get; set; } = [];

    public DateOnly ReleaseDate { get; set; }
    public TimeOnly DailyCutover { get; set; }
    public DateTime CreatedLocal { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public TomlLocalDate TomlDate { get; set; }
    public TomlLocalTime TomlTime { get; set; }
    public TomlLocalDateTime TomlDateTime { get; set; }
    public TomlOffsetDateTime TomlOffset { get; set; }

    public Point Origin { get; set; }
    public Point? OptionalOrigin { get; set; }
    public EndpointSample? PrimaryEndpoint { get; set; }
    public EndpointSample[] Fallbacks { get; set; } = [];
    public List<EndpointSample> Mirrors { get; set; } = [];

    [TomlIgnore]
    public string RuntimeNotes { get; set; } = "ignored";
}

[TomlSerializable]
public sealed class RequiredNoAttributeConfig
{
    public required string Id { get; init; }
    public required int Retries { get; set; }
    public string? Note { get; set; }
}

[TomlSerializable]
public record class RecordServiceConfig
{
    public required string ServiceName { get; init; }
    public int Port { get; set; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyCollection<EndpointSample> Endpoints { get; set; } = [];
}

[TomlSerializable]
public readonly record struct RecordPoint(int X, int Y);

[TomlSerializable]
public sealed class Net10ReadOnlyAndFieldConfig
{
    public string NormalizedHost
    {
        get;
        set => field = value.Trim().ToLowerInvariant();
    } = "";

    public IReadOnlyList<int> Ports { get; init; } = [];
    public IReadOnlyCollection<string> Regions { get; set; } = [];
    public IReadOnlyList<LogLevel> Levels { get; set; } = [];
    public IReadOnlyCollection<LogLevel> AuditLevels { get; init; } = [];
    public IReadOnlyList<EndpointSample> PrimaryList { get; set; } = [];
    public IReadOnlyCollection<EndpointSample> BackupCollection { get; set; } = [];
}
