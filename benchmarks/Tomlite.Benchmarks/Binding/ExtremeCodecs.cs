namespace Tomlite.Benchmarks;

public sealed partial class ExtremeServiceConfig : ITomlCodecProvider<ExtremeServiceConfig>
{
    public static TomlCodec<ExtremeServiceConfig> Codec { get; } = TomlCodec.ForClass<ExtremeServiceConfig>()
        .Field("service_name", static x => x.ServiceName, static (x, v) => x.ServiceName = v)
        .Field("service_id", static x => x.ServiceId, static (x, v) => x.ServiceId = v)
        .Enum("Environment", static x => x.Environment, static (x, v) => x.Environment = v)
        .Field("MaintenanceMode", static x => x.MaintenanceMode, static (x, v) => x.MaintenanceMode = v)
        .Field("TrafficWeight", static x => x.TrafficWeight, static (x, v) => x.TrafficWeight = v)
        .Field("CanaryRatio", static x => x.CanaryRatio, static (x, v) => x.CanaryRatio = v)
        .Nullable("MaxInflightRequests", static x => x.MaxInflightRequests, static (x, v) => x.MaxInflightRequests = v)
        .Field("UpdatedAt", static x => x.UpdatedAt, static (x, v) => x.UpdatedAt = v)
        .Field("ReleaseDate", static x => x.ReleaseDate, static (x, v) => x.ReleaseDate = v)
        .Field("MaintenanceWindowStart", static x => x.MaintenanceWindowStart, static (x, v) => x.MaintenanceWindowStart = v)
        .Array("AllowedRegions", static x => x.AllowedRegions, static (x, v) => x.AllowedRegions = v)
        .List("ReservedPorts", static x => x.ReservedPorts, static (x, v) => x.ReservedPorts = v)
        .Table("server", static x => x.Server, static (x, v) => x.Server = v)
        .Table("database", static x => x.Database, static (x, v) => x.Database = v)
        .Table("cache", static x => x.Cache, static (x, v) => x.Cache = v)
        .Table("telemetry", static x => x.Telemetry, static (x, v) => x.Telemetry = v)
        .Table("auth", static x => x.Auth, static (x, v) => x.Auth = v)
        .Table("features", static x => x.Features, static (x, v) => x.Features = v)
        .TableList("endpoints", static x => x.Endpoints, static (x, v) => x.Endpoints = v)
        .TableArray("workers", static x => x.Workers, static (x, v) => x.Workers = v).Build();
}

public sealed partial class ExtremeServerConfig : ITomlCodecProvider<ExtremeServerConfig>
{
    public static TomlCodec<ExtremeServerConfig> Codec { get; } = TomlCodec.ForClass<ExtremeServerConfig>()
        .Field("ListenAddress", static x => x.ListenAddress, static (x, v) => x.ListenAddress = v)
        .Field("Port", static x => x.Port, static (x, v) => x.Port = v)
        .Field("TlsPort", static x => x.TlsPort, static (x, v) => x.TlsPort = v)
        .Field("EnableHttp2", static x => x.EnableHttp2, static (x, v) => x.EnableHttp2 = v)
        .Field("EnableHttp3", static x => x.EnableHttp3, static (x, v) => x.EnableHttp3 = v)
        .Field("MaxHeaderBytes", static x => x.MaxHeaderBytes, static (x, v) => x.MaxHeaderBytes = v)
        .Field("KeepAliveSeconds", static x => x.KeepAliveSeconds, static (x, v) => x.KeepAliveSeconds = v)
        .Field("RequestTimeoutSeconds", static x => x.RequestTimeoutSeconds, static (x, v) => x.RequestTimeoutSeconds = v)
        .Array("TrustedProxies", static x => x.TrustedProxies, static (x, v) => x.TrustedProxies = v).Build();
}

public sealed partial class ExtremeDatabaseConfig : ITomlCodecProvider<ExtremeDatabaseConfig>
{
    public static TomlCodec<ExtremeDatabaseConfig> Codec { get; } = TomlCodec.ForClass<ExtremeDatabaseConfig>()
        .Field("PrimaryHost", static x => x.PrimaryHost, static (x, v) => x.PrimaryHost = v)
        .Field("PrimaryPort", static x => x.PrimaryPort, static (x, v) => x.PrimaryPort = v)
        .Field("DatabaseName", static x => x.DatabaseName, static (x, v) => x.DatabaseName = v)
        .Field("PoolMin", static x => x.PoolMin, static (x, v) => x.PoolMin = v)
        .Field("PoolMax", static x => x.PoolMax, static (x, v) => x.PoolMax = v)
        .Field("CommandTimeoutSeconds", static x => x.CommandTimeoutSeconds, static (x, v) => x.CommandTimeoutSeconds = v)
        .Field("EnableSsl", static x => x.EnableSsl, static (x, v) => x.EnableSsl = v)
        .Enum("Backoff", static x => x.Backoff, static (x, v) => x.Backoff = v)
        .Array("ReadReplicas", static x => x.ReadReplicas, static (x, v) => x.ReadReplicas = v).Build();
}

public sealed partial class ExtremeCacheConfig : ITomlCodecProvider<ExtremeCacheConfig>
{
    public static TomlCodec<ExtremeCacheConfig> Codec { get; } = TomlCodec.ForClass<ExtremeCacheConfig>()
        .Field("Enabled", static x => x.Enabled, static (x, v) => x.Enabled = v)
        .Field("Provider", static x => x.Provider, static (x, v) => x.Provider = v)
        .Field("Endpoint", static x => x.Endpoint, static (x, v) => x.Endpoint = v)
        .Field("DefaultTtlSeconds", static x => x.DefaultTtlSeconds, static (x, v) => x.DefaultTtlSeconds = v)
        .Field("MaxMemoryBytes", static x => x.MaxMemoryBytes, static (x, v) => x.MaxMemoryBytes = v)
        .Field("CompressionRatioThreshold", static x => x.CompressionRatioThreshold, static (x, v) => x.CompressionRatioThreshold = v)
        .Array("KeyPrefixes", static x => x.KeyPrefixes, static (x, v) => x.KeyPrefixes = v).Build();
}

public sealed partial class ExtremeTelemetryConfig : ITomlCodecProvider<ExtremeTelemetryConfig>
{
    public static TomlCodec<ExtremeTelemetryConfig> Codec { get; } = TomlCodec.ForClass<ExtremeTelemetryConfig>()
        .Field("TracingEnabled", static x => x.TracingEnabled, static (x, v) => x.TracingEnabled = v)
        .Field("MetricsEnabled", static x => x.MetricsEnabled, static (x, v) => x.MetricsEnabled = v)
        .Field("SampleRate", static x => x.SampleRate, static (x, v) => x.SampleRate = v)
        .Field("CollectorEndpoint", static x => x.CollectorEndpoint, static (x, v) => x.CollectorEndpoint = v)
        .Field("BatchExportSize", static x => x.BatchExportSize, static (x, v) => x.BatchExportSize = v)
        .Field("ExportIntervalMs", static x => x.ExportIntervalMs, static (x, v) => x.ExportIntervalMs = v)
        .Array("RedactedHeaders", static x => x.RedactedHeaders, static (x, v) => x.RedactedHeaders = v).Build();
}

public sealed partial class ExtremeAuthConfig : ITomlCodecProvider<ExtremeAuthConfig>
{
    public static TomlCodec<ExtremeAuthConfig> Codec { get; } = TomlCodec.ForClass<ExtremeAuthConfig>()
        .Field("Issuer", static x => x.Issuer, static (x, v) => x.Issuer = v)
        .Field("Audience", static x => x.Audience, static (x, v) => x.Audience = v)
        .Field("TokenLifetimeSeconds", static x => x.TokenLifetimeSeconds, static (x, v) => x.TokenLifetimeSeconds = v)
        .Field("RefreshWindowSeconds", static x => x.RefreshWindowSeconds, static (x, v) => x.RefreshWindowSeconds = v)
        .Field("RequireMfa", static x => x.RequireMfa, static (x, v) => x.RequireMfa = v)
        .Array("AllowedScopes", static x => x.AllowedScopes, static (x, v) => x.AllowedScopes = v).Build();
}

public sealed partial class ExtremeFeatureFlagsConfig : ITomlCodecProvider<ExtremeFeatureFlagsConfig>
{
    public static TomlCodec<ExtremeFeatureFlagsConfig> Codec { get; } = TomlCodec.ForClass<ExtremeFeatureFlagsConfig>()
        .Field("EnableLosslessSave", static x => x.EnableLosslessSave, static (x, v) => x.EnableLosslessSave = v)
        .Field("EnableCanaryRouting", static x => x.EnableCanaryRouting, static (x, v) => x.EnableCanaryRouting = v)
        .Field("EnableCircuitBreaker", static x => x.EnableCircuitBreaker, static (x, v) => x.EnableCircuitBreaker = v)
        .Field("EnableAdaptiveConcurrency", static x => x.EnableAdaptiveConcurrency, static (x, v) => x.EnableAdaptiveConcurrency = v)
        .Field("CircuitBreakerErrorThreshold", static x => x.CircuitBreakerErrorThreshold, static (x, v) => x.CircuitBreakerErrorThreshold = v)
        .Field("CircuitBreakerCooldownSeconds", static x => x.CircuitBreakerCooldownSeconds, static (x, v) => x.CircuitBreakerCooldownSeconds = v)
        .List("BetaTenants", static x => x.BetaTenants, static (x, v) => x.BetaTenants = v).Build();
}

public sealed partial class ExtremeEndpointConfig : ITomlCodecProvider<ExtremeEndpointConfig>
{
    public static TomlCodec<ExtremeEndpointConfig> Codec { get; } = TomlCodec.ForClass<ExtremeEndpointConfig>()
        .Field("Name", static x => x.Name, static (x, v) => x.Name = v)
        .Field("Path", static x => x.Path, static (x, v) => x.Path = v)
        .Field("Upstream", static x => x.Upstream, static (x, v) => x.Upstream = v)
        .Field("TimeoutMs", static x => x.TimeoutMs, static (x, v) => x.TimeoutMs = v)
        .Field("Weight", static x => x.Weight, static (x, v) => x.Weight = v)
        .Field("RequireAuth", static x => x.RequireAuth, static (x, v) => x.RequireAuth = v)
        .Enum("Backoff", static x => x.Backoff, static (x, v) => x.Backoff = v)
        .Array("Methods", static x => x.Methods, static (x, v) => x.Methods = v).Build();
}

public sealed partial class ExtremeWorkerConfig : ITomlCodecProvider<ExtremeWorkerConfig>
{
    public static TomlCodec<ExtremeWorkerConfig> Codec { get; } = TomlCodec.ForClass<ExtremeWorkerConfig>()
        .Field("Queue", static x => x.Queue, static (x, v) => x.Queue = v)
        .Field("Concurrency", static x => x.Concurrency, static (x, v) => x.Concurrency = v)
        .Field("MaxRetries", static x => x.MaxRetries, static (x, v) => x.MaxRetries = v)
        .Field("PollIntervalSeconds", static x => x.PollIntervalSeconds, static (x, v) => x.PollIntervalSeconds = v)
        .Field("DeadLetterEnabled", static x => x.DeadLetterEnabled, static (x, v) => x.DeadLetterEnabled = v).Build();
}
