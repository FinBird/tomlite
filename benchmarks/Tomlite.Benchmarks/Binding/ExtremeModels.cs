namespace Tomlite.Benchmarks;

public enum ExtremeEnvironment { Development, Staging, Production }
public enum RetryBackoff { Linear, Exponential, DecorrelatedJitter }

#if TOMLITE_GENERATOR_BENCHMARKS
[TomlSerializable]
#endif
public sealed partial class ExtremeServiceConfig
{
#if TOMLITE_GENERATOR_BENCHMARKS
    [TomlPropertyName("service_name")]
#endif
    public string ServiceName { get; set; } = "";
#if TOMLITE_GENERATOR_BENCHMARKS
    [TomlPropertyName("service_id")]
#endif
    public long ServiceId { get; set; }
    public ExtremeEnvironment Environment { get; set; }
    public bool MaintenanceMode { get; set; }
    public double TrafficWeight { get; set; }
    public float CanaryRatio { get; set; }
    public int? MaxInflightRequests { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateOnly ReleaseDate { get; set; }
    public TimeOnly MaintenanceWindowStart { get; set; }
    public string[] AllowedRegions { get; set; } = [];
    public List<int> ReservedPorts { get; set; } = [];
#if TOMLITE_GENERATOR_BENCHMARKS
    [TomlPropertyName("server")]
#endif
    public ExtremeServerConfig Server { get; set; } = new();
#if TOMLITE_GENERATOR_BENCHMARKS
    [TomlPropertyName("database")]
#endif
    public ExtremeDatabaseConfig Database { get; set; } = new();
#if TOMLITE_GENERATOR_BENCHMARKS
    [TomlPropertyName("cache")]
#endif
    public ExtremeCacheConfig Cache { get; set; } = new();
#if TOMLITE_GENERATOR_BENCHMARKS
    [TomlPropertyName("telemetry")]
#endif
    public ExtremeTelemetryConfig Telemetry { get; set; } = new();
#if TOMLITE_GENERATOR_BENCHMARKS
    [TomlPropertyName("auth")]
#endif
    public ExtremeAuthConfig Auth { get; set; } = new();
#if TOMLITE_GENERATOR_BENCHMARKS
    [TomlPropertyName("features")]
#endif
    public ExtremeFeatureFlagsConfig Features { get; set; } = new();
#if TOMLITE_GENERATOR_BENCHMARKS
    [TomlPropertyName("endpoints")]
#endif
    public List<ExtremeEndpointConfig> Endpoints { get; set; } = [];
#if TOMLITE_GENERATOR_BENCHMARKS
    [TomlPropertyName("workers")]
#endif
    public ExtremeWorkerConfig[] Workers { get; set; } = [];
#if TOMLITE_GENERATOR_BENCHMARKS
    [TomlIgnore]
#endif
    public string RuntimeHostTag { get; set; } = "";
}

#if TOMLITE_GENERATOR_BENCHMARKS
[TomlSerializable]
#endif
public sealed partial class ExtremeServerConfig
{
    public string ListenAddress { get; set; } = "0.0.0.0";
    public int Port { get; set; }
    public int TlsPort { get; set; }
    public bool EnableHttp2 { get; set; }
    public bool EnableHttp3 { get; set; }
    public int MaxHeaderBytes { get; set; }
    public int KeepAliveSeconds { get; set; }
    public double RequestTimeoutSeconds { get; set; }
    public string[] TrustedProxies { get; set; } = [];
}

#if TOMLITE_GENERATOR_BENCHMARKS
[TomlSerializable]
#endif
public sealed partial class ExtremeDatabaseConfig
{
    public string PrimaryHost { get; set; } = "";
    public int PrimaryPort { get; set; }
    public string DatabaseName { get; set; } = "";
    public int PoolMin { get; set; }
    public int PoolMax { get; set; }
    public int CommandTimeoutSeconds { get; set; }
    public bool EnableSsl { get; set; }
    public RetryBackoff Backoff { get; set; }
    public string[] ReadReplicas { get; set; } = [];
}

#if TOMLITE_GENERATOR_BENCHMARKS
[TomlSerializable]
#endif
public sealed partial class ExtremeCacheConfig
{
    public bool Enabled { get; set; }
    public string Provider { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public int DefaultTtlSeconds { get; set; }
    public long MaxMemoryBytes { get; set; }
    public double CompressionRatioThreshold { get; set; }
    public string[] KeyPrefixes { get; set; } = [];
}

#if TOMLITE_GENERATOR_BENCHMARKS
[TomlSerializable]
#endif
public sealed partial class ExtremeTelemetryConfig
{
    public bool TracingEnabled { get; set; }
    public bool MetricsEnabled { get; set; }
    public double SampleRate { get; set; }
    public string CollectorEndpoint { get; set; } = "";
    public int BatchExportSize { get; set; }
    public int ExportIntervalMs { get; set; }
    public string[] RedactedHeaders { get; set; } = [];
}

#if TOMLITE_GENERATOR_BENCHMARKS
[TomlSerializable]
#endif
public sealed partial class ExtremeAuthConfig
{
    public string Issuer { get; set; } = "";
    public string Audience { get; set; } = "";
    public int TokenLifetimeSeconds { get; set; }
    public int RefreshWindowSeconds { get; set; }
    public bool RequireMfa { get; set; }
    public string[] AllowedScopes { get; set; } = [];
}

#if TOMLITE_GENERATOR_BENCHMARKS
[TomlSerializable]
#endif
public sealed partial class ExtremeFeatureFlagsConfig
{
    public bool EnableLosslessSave { get; set; }
    public bool EnableCanaryRouting { get; set; }
    public bool EnableCircuitBreaker { get; set; }
    public bool EnableAdaptiveConcurrency { get; set; }
    public double CircuitBreakerErrorThreshold { get; set; }
    public int CircuitBreakerCooldownSeconds { get; set; }
    public List<string> BetaTenants { get; set; } = [];
}

#if TOMLITE_GENERATOR_BENCHMARKS
[TomlSerializable]
#endif
public sealed partial class ExtremeEndpointConfig
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string Upstream { get; set; } = "";
    public int TimeoutMs { get; set; }
    public int Weight { get; set; }
    public bool RequireAuth { get; set; }
    public RetryBackoff Backoff { get; set; }
    public string[] Methods { get; set; } = [];
}

#if TOMLITE_GENERATOR_BENCHMARKS
[TomlSerializable]
#endif
public sealed partial class ExtremeWorkerConfig
{
    public string Queue { get; set; } = "";
    public int Concurrency { get; set; }
    public int MaxRetries { get; set; }
    public double PollIntervalSeconds { get; set; }
    public bool DeadLetterEnabled { get; set; }
}
