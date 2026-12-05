using System.Text;
using BenchmarkDotNet.Attributes;

namespace Tomlite.Benchmarks;

internal static class HandWrittenExtremeBinder
{
    public static ExtremeServiceConfig Read(TomlNode root)
    {
        var cfg = new ExtremeServiceConfig
        {
            ServiceName = root["service_name"].Get<string>(default!),
            ServiceId = root["service_id"].Get<long>(default),
            Environment = ParseEnv(root["Environment"]),
            MaintenanceMode = root["MaintenanceMode"].Get<bool>(default),
            TrafficWeight = root["TrafficWeight"].Get<double>(default),
            CanaryRatio = root["CanaryRatio"].Get<float>(default),
            MaxInflightRequests = root["MaxInflightRequests"].Exists ? root["MaxInflightRequests"].Get<int>() : null,
            UpdatedAt = root["UpdatedAt"].Get<DateTimeOffset>(default),
            ReleaseDate = root["ReleaseDate"].Get<DateOnly>(default),
            MaintenanceWindowStart = root["MaintenanceWindowStart"].Get<TimeOnly>(default),
            AllowedRegions = ReadStringArray(root["AllowedRegions"]),
            ReservedPorts = ReadIntList(root["ReservedPorts"]),
            Server = ReadServer(root["server"]),
            Database = ReadDatabase(root["database"]),
            Cache = ReadCache(root["cache"]),
            Telemetry = ReadTelemetry(root["telemetry"]),
            Auth = ReadAuth(root["auth"]),
            Features = ReadFeatures(root["features"]),
        };

        var endpointsNode = root["endpoints"];
        if (endpointsNode.IsArray)
        {
            var list = new List<ExtremeEndpointConfig>(endpointsNode.Count);
            for (int i = 0; i < endpointsNode.Count; i++)
            {
                var item = endpointsNode[i];
                list.Add(new ExtremeEndpointConfig
                {
                    Name = item["Name"].Get<string>(default!),
                    Path = item["Path"].Get<string>(default!),
                    Upstream = item["Upstream"].Get<string>(default!),
                    TimeoutMs = item["TimeoutMs"].Get<int>(default),
                    Weight = item["Weight"].Get<int>(default),
                    RequireAuth = item["RequireAuth"].Get<bool>(default),
                    Backoff = ParseBackoff(item["Backoff"]),
                    Methods = ReadStringArray(item["Methods"]),
                });
            }
            cfg.Endpoints = list;
        }

        var workersNode = root["workers"];
        if (workersNode.IsArray)
        {
            var arr = new ExtremeWorkerConfig[workersNode.Count];
            for (int i = 0; i < arr.Length; i++)
            {
                var item = workersNode[i];
                arr[i] = new ExtremeWorkerConfig
                {
                    Queue = item["Queue"].Get<string>(default!),
                    Concurrency = item["Concurrency"].Get<int>(default),
                    MaxRetries = item["MaxRetries"].Get<int>(default),
                    PollIntervalSeconds = item["PollIntervalSeconds"].Get<double>(default),
                    DeadLetterEnabled = item["DeadLetterEnabled"].Get<bool>(default),
                };
            }
            cfg.Workers = arr;
        }

        return cfg;
    }

    public static void Write(TomlNode root, ExtremeServiceConfig value)
    {
        root["service_name"] = value.ServiceName;
        root["service_id"] = value.ServiceId;
        root["Environment"] = value.Environment.ToString();
        root["MaintenanceMode"] = value.MaintenanceMode;
        root["TrafficWeight"] = value.TrafficWeight;
        root["CanaryRatio"] = (double)value.CanaryRatio;
        if (value.MaxInflightRequests.HasValue)
        {
            root["MaxInflightRequests"] = value.MaxInflightRequests.Value;
        }
        root["UpdatedAt"] = value.UpdatedAt;
        root["ReleaseDate"] = value.ReleaseDate;
        root["MaintenanceWindowStart"] = value.MaintenanceWindowStart;
        root["AllowedRegions"].SetArray(value.AllowedRegions);
        root["ReservedPorts"].SetArray(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(value.ReservedPorts));

        var srv = root["server"];
        srv["ListenAddress"] = value.Server.ListenAddress;
        srv["Port"] = value.Server.Port;
        srv["TlsPort"] = value.Server.TlsPort;
        srv["EnableHttp2"] = value.Server.EnableHttp2;
        srv["EnableHttp3"] = value.Server.EnableHttp3;
        srv["MaxHeaderBytes"] = value.Server.MaxHeaderBytes;
        srv["KeepAliveSeconds"] = value.Server.KeepAliveSeconds;
        srv["RequestTimeoutSeconds"] = value.Server.RequestTimeoutSeconds;
        srv["TrustedProxies"].SetArray(value.Server.TrustedProxies);

        var db = root["database"];
        db["PrimaryHost"] = value.Database.PrimaryHost;
        db["PrimaryPort"] = value.Database.PrimaryPort;
        db["DatabaseName"] = value.Database.DatabaseName;
        db["PoolMin"] = value.Database.PoolMin;
        db["PoolMax"] = value.Database.PoolMax;
        db["CommandTimeoutSeconds"] = value.Database.CommandTimeoutSeconds;
        db["EnableSsl"] = value.Database.EnableSsl;
        db["Backoff"] = value.Database.Backoff.ToString();
        db["ReadReplicas"].SetArray(value.Database.ReadReplicas);

        var cache = root["cache"];
        cache["Enabled"] = value.Cache.Enabled;
        cache["Provider"] = value.Cache.Provider;
        cache["Endpoint"] = value.Cache.Endpoint;
        cache["DefaultTtlSeconds"] = value.Cache.DefaultTtlSeconds;
        cache["MaxMemoryBytes"] = value.Cache.MaxMemoryBytes;
        cache["CompressionRatioThreshold"] = value.Cache.CompressionRatioThreshold;
        cache["KeyPrefixes"].SetArray(value.Cache.KeyPrefixes);

        var tel = root["telemetry"];
        tel["TracingEnabled"] = value.Telemetry.TracingEnabled;
        tel["MetricsEnabled"] = value.Telemetry.MetricsEnabled;
        tel["SampleRate"] = value.Telemetry.SampleRate;
        tel["CollectorEndpoint"] = value.Telemetry.CollectorEndpoint;
        tel["BatchExportSize"] = value.Telemetry.BatchExportSize;
        tel["ExportIntervalMs"] = value.Telemetry.ExportIntervalMs;
        tel["RedactedHeaders"].SetArray(value.Telemetry.RedactedHeaders);

        var auth = root["auth"];
        auth["Issuer"] = value.Auth.Issuer;
        auth["Audience"] = value.Auth.Audience;
        auth["TokenLifetimeSeconds"] = value.Auth.TokenLifetimeSeconds;
        auth["RefreshWindowSeconds"] = value.Auth.RefreshWindowSeconds;
        auth["RequireMfa"] = value.Auth.RequireMfa;
        auth["AllowedScopes"].SetArray(value.Auth.AllowedScopes);

        var feat = root["features"];
        feat["EnableLosslessSave"] = value.Features.EnableLosslessSave;
        feat["EnableCanaryRouting"] = value.Features.EnableCanaryRouting;
        feat["EnableCircuitBreaker"] = value.Features.EnableCircuitBreaker;
        feat["EnableAdaptiveConcurrency"] = value.Features.EnableAdaptiveConcurrency;
        feat["CircuitBreakerErrorThreshold"] = value.Features.CircuitBreakerErrorThreshold;
        feat["CircuitBreakerCooldownSeconds"] = value.Features.CircuitBreakerCooldownSeconds;
        feat["BetaTenants"].SetArray(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(value.Features.BetaTenants));

        var endpoints = root["endpoints"];
        for (int i = 0; i < value.Endpoints.Count; i++)
        {
            var e = value.Endpoints[i];
            var n = endpoints.AppendTable();
            n["Name"] = e.Name;
            n["Path"] = e.Path;
            n["Upstream"] = e.Upstream;
            n["TimeoutMs"] = e.TimeoutMs;
            n["Weight"] = e.Weight;
            n["RequireAuth"] = e.RequireAuth;
            n["Backoff"] = e.Backoff.ToString();
            n["Methods"].SetArray(e.Methods);
        }

        var workers = root["workers"];
        for (int i = 0; i < value.Workers.Length; i++)
        {
            var w = value.Workers[i];
            var n = workers.AppendTable();
            n["Queue"] = w.Queue;
            n["Concurrency"] = w.Concurrency;
            n["MaxRetries"] = w.MaxRetries;
            n["PollIntervalSeconds"] = w.PollIntervalSeconds;
            n["DeadLetterEnabled"] = w.DeadLetterEnabled;
        }
    }

    private static ExtremeServerConfig ReadServer(TomlNode node) => node.IsTable ? new()
    {
        ListenAddress = node["ListenAddress"].Get<string>(default!),
        Port = node["Port"].Get<int>(default),
        TlsPort = node["TlsPort"].Get<int>(default),
        EnableHttp2 = node["EnableHttp2"].Get<bool>(default),
        EnableHttp3 = node["EnableHttp3"].Get<bool>(default),
        MaxHeaderBytes = node["MaxHeaderBytes"].Get<int>(default),
        KeepAliveSeconds = node["KeepAliveSeconds"].Get<int>(default),
        RequestTimeoutSeconds = node["RequestTimeoutSeconds"].Get<double>(default),
        TrustedProxies = ReadStringArray(node["TrustedProxies"]),
    } : new();

    private static ExtremeDatabaseConfig ReadDatabase(TomlNode node) => node.IsTable ? new()
    {
        PrimaryHost = node["PrimaryHost"].Get<string>(default!),
        PrimaryPort = node["PrimaryPort"].Get<int>(default),
        DatabaseName = node["DatabaseName"].Get<string>(default!),
        PoolMin = node["PoolMin"].Get<int>(default),
        PoolMax = node["PoolMax"].Get<int>(default),
        CommandTimeoutSeconds = node["CommandTimeoutSeconds"].Get<int>(default),
        EnableSsl = node["EnableSsl"].Get<bool>(default),
        Backoff = ParseBackoff(node["Backoff"]),
        ReadReplicas = ReadStringArray(node["ReadReplicas"]),
    } : new();

    private static ExtremeCacheConfig ReadCache(TomlNode node) => node.IsTable ? new()
    {
        Enabled = node["Enabled"].Get<bool>(default),
        Provider = node["Provider"].Get<string>(default!),
        Endpoint = node["Endpoint"].Get<string>(default!),
        DefaultTtlSeconds = node["DefaultTtlSeconds"].Get<int>(default),
        MaxMemoryBytes = node["MaxMemoryBytes"].Get<long>(default),
        CompressionRatioThreshold = node["CompressionRatioThreshold"].Get<double>(default),
        KeyPrefixes = ReadStringArray(node["KeyPrefixes"]),
    } : new();

    private static ExtremeTelemetryConfig ReadTelemetry(TomlNode node) => node.IsTable ? new()
    {
        TracingEnabled = node["TracingEnabled"].Get<bool>(default),
        MetricsEnabled = node["MetricsEnabled"].Get<bool>(default),
        SampleRate = node["SampleRate"].Get<double>(default),
        CollectorEndpoint = node["CollectorEndpoint"].Get<string>(default!),
        BatchExportSize = node["BatchExportSize"].Get<int>(default),
        ExportIntervalMs = node["ExportIntervalMs"].Get<int>(default),
        RedactedHeaders = ReadStringArray(node["RedactedHeaders"]),
    } : new();

    private static ExtremeAuthConfig ReadAuth(TomlNode node) => node.IsTable ? new()
    {
        Issuer = node["Issuer"].Get<string>(default!),
        Audience = node["Audience"].Get<string>(default!),
        TokenLifetimeSeconds = node["TokenLifetimeSeconds"].Get<int>(default),
        RefreshWindowSeconds = node["RefreshWindowSeconds"].Get<int>(default),
        RequireMfa = node["RequireMfa"].Get<bool>(default),
        AllowedScopes = ReadStringArray(node["AllowedScopes"]),
    } : new();

    private static ExtremeFeatureFlagsConfig ReadFeatures(TomlNode node) => node.IsTable ? new()
    {
        EnableLosslessSave = node["EnableLosslessSave"].Get<bool>(default),
        EnableCanaryRouting = node["EnableCanaryRouting"].Get<bool>(default),
        EnableCircuitBreaker = node["EnableCircuitBreaker"].Get<bool>(default),
        EnableAdaptiveConcurrency = node["EnableAdaptiveConcurrency"].Get<bool>(default),
        CircuitBreakerErrorThreshold = node["CircuitBreakerErrorThreshold"].Get<double>(default),
        CircuitBreakerCooldownSeconds = node["CircuitBreakerCooldownSeconds"].Get<int>(default),
        BetaTenants = ReadStringList(node["BetaTenants"]),
    } : new();

    private static ExtremeEnvironment ParseEnv(TomlNode node) => !node.Exists ? default : node.Get<string>() switch
    {
        "Development" => ExtremeEnvironment.Development,
        "Staging" => ExtremeEnvironment.Staging,
        "Production" => ExtremeEnvironment.Production,
        var s => throw new TomlException($"Invalid env '{s}'"),
    };

    private static RetryBackoff ParseBackoff(TomlNode node) => !node.Exists ? default : node.Get<string>() switch
    {
        "Linear" => RetryBackoff.Linear,
        "Exponential" => RetryBackoff.Exponential,
        "DecorrelatedJitter" => RetryBackoff.DecorrelatedJitter,
        var s => throw new TomlException($"Invalid backoff '{s}'"),
    };

    private static string[] ReadStringArray(TomlNode node)
    {
        if (!node.IsArray) { return []; }
        var arr = new string[node.Count];
        for (int i = 0; i < arr.Length; i++) { arr[i] = node[i].Get<string>(default!); }
        return arr;
    }

    private static List<int> ReadIntList(TomlNode node)
    {
        if (!node.IsArray) { return []; }
        var list = new List<int>(node.Count);
        for (int i = 0; i < node.Count; i++) { list.Add(node[i].Get<int>(default)); }
        return list;
    }

    private static List<string> ReadStringList(TomlNode node)
    {
        if (!node.IsArray) { return []; }
        var list = new List<string>(node.Count);
        for (int i = 0; i < node.Count; i++) { list.Add(node[i].Get<string>(default!)); }
        return list;
    }
}

#if TOMLITE_GENERATOR_BENCHMARKS
[MemoryDiagnoser]
public class GeneratorBenchmarks
{
    private byte[] _smallUtf8 = null!;
    private byte[] _mediumUtf8 = null!;
    private byte[] _largeUtf8 = null!;

    private TomlDocument _smallDoc = null!;
    private TomlDocument _mediumDoc = null!;
    private TomlDocument _largeDoc = null!;

    private ExtremeServiceConfig _smallModel = null!;
    private ExtremeServiceConfig _mediumModel = null!;

    [GlobalSetup]
    public void Setup()
    {
        _smallModel = CreateExtremeConfig(endpointCount: 5, workerCount: 4);
        _mediumModel = CreateExtremeConfig(endpointCount: 50, workerCount: 20);
        var largeModel = CreateExtremeConfig(endpointCount: 500, workerCount: 100);

        _smallUtf8 = SerializeExtreme(_smallModel);
        _mediumUtf8 = SerializeExtreme(_mediumModel);
        _largeUtf8 = SerializeExtreme(largeModel);

        _smallDoc = TomlDocument.Parse(_smallUtf8);
        _mediumDoc = TomlDocument.Parse(_mediumUtf8);
        _largeDoc = TomlDocument.Parse(_largeUtf8);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _smallDoc.Dispose();
        _mediumDoc.Dispose();
        _largeDoc.Dispose();
    }

    private static byte[] SerializeExtreme(ExtremeServiceConfig cfg)
    {
        using var doc = TomlDocument.Create();
        ExtremeServiceConfigTomlite.Write(doc.Root, cfg);
        return doc.ToUtf8Bytes(TomlWriteMode.Preserve);
    }

    private static ExtremeServiceConfig CreateExtremeConfig(int endpointCount, int workerCount)
    {
        var cfg = new ExtremeServiceConfig
        {
            ServiceName = "edge-routing-plane",
            ServiceId = 900123456789L,
            Environment = ExtremeEnvironment.Production,
            MaintenanceMode = false,
            TrafficWeight = 0.875,
            CanaryRatio = 0.125f,
            MaxInflightRequests = 4096,
            UpdatedAt = new DateTimeOffset(2026, 12, 6, 2, 0, 0, TimeSpan.Zero),
            ReleaseDate = new DateOnly(2026, 12, 6),
            MaintenanceWindowStart = new TimeOnly(3, 30, 0),
            AllowedRegions = ["us-east-1", "eu-west-1", "ap-northeast-1", "ap-southeast-1"],
            ReservedPorts = [8080, 8443, 9090, 9091],
            Server = new ExtremeServerConfig
            {
                ListenAddress = "0.0.0.0",
                Port = 8080,
                TlsPort = 8443,
                EnableHttp2 = true,
                EnableHttp3 = true,
                MaxHeaderBytes = 65536,
                KeepAliveSeconds = 120,
                RequestTimeoutSeconds = 15.5,
                TrustedProxies = ["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"],
            },
            Database = new ExtremeDatabaseConfig
            {
                PrimaryHost = "pg-primary.internal",
                PrimaryPort = 5432,
                DatabaseName = "control_plane",
                PoolMin = 8,
                PoolMax = 128,
                CommandTimeoutSeconds = 30,
                EnableSsl = true,
                Backoff = RetryBackoff.DecorrelatedJitter,
                ReadReplicas = ["pg-ro-1.internal", "pg-ro-2.internal", "pg-ro-3.internal"],
            },
            Cache = new ExtremeCacheConfig
            {
                Enabled = true,
                Provider = "valkey",
                Endpoint = "valkey-cluster.internal:6379",
                DefaultTtlSeconds = 300,
                MaxMemoryBytes = 4_294_967_296L,
                CompressionRatioThreshold = 0.72,
                KeyPrefixes = ["cfg:", "route:", "session:", "acl:"],
            },
            Telemetry = new ExtremeTelemetryConfig
            {
                TracingEnabled = true,
                MetricsEnabled = true,
                SampleRate = 0.05,
                CollectorEndpoint = "https://otel.internal:4317",
                BatchExportSize = 512,
                ExportIntervalMs = 2000,
                RedactedHeaders = ["authorization", "cookie", "x-api-key"],
            },
            Auth = new ExtremeAuthConfig
            {
                Issuer = "https://auth.internal",
                Audience = "edge-services",
                TokenLifetimeSeconds = 3600,
                RefreshWindowSeconds = 600,
                RequireMfa = true,
                AllowedScopes = ["config:read", "config:write", "metrics:push", "admin:audit"],
            },
            Features = new ExtremeFeatureFlagsConfig
            {
                EnableLosslessSave = true,
                EnableCanaryRouting = true,
                EnableCircuitBreaker = true,
                EnableAdaptiveConcurrency = false,
                CircuitBreakerErrorThreshold = 0.025,
                CircuitBreakerCooldownSeconds = 45,
                BetaTenants = ["tenant-alpha", "tenant-beta", "tenant-gamma"],
            },
            Endpoints = new List<ExtremeEndpointConfig>(endpointCount),
            Workers = new ExtremeWorkerConfig[workerCount],
        };

        for (int i = 0; i < endpointCount; i++)
        {
            cfg.Endpoints.Add(new ExtremeEndpointConfig
            {
                Name = $"svc-{i}",
                Path = $"/api/v1/route/{i}",
                Upstream = $"http://10.20.{i / 250}.{(i % 250) + 1}:8080",
                TimeoutMs = 1500 + (i % 5) * 250,
                Weight = 10 + (i % 90),
                RequireAuth = (i & 1) == 0,
                Backoff = (RetryBackoff)(i % 3),
                Methods = ["GET", "POST", "PUT"],
            });
        }

        for (int i = 0; i < workerCount; i++)
        {
            cfg.Workers[i] = new ExtremeWorkerConfig
            {
                Queue = $"jobs-partition-{i}",
                Concurrency = 4 + (i % 8),
                MaxRetries = 3 + (i % 4),
                PollIntervalSeconds = 0.25 + (i % 4) * 0.25,
                DeadLetterEnabled = true,
            };
        }

        return cfg;
    }

    // --- Small (~3 KB, 5 endpoints / 4 workers) ---
    [Benchmark(Description = "HandWritten: Parse+Bind (Small ~3KB)")]
    public ExtremeServiceConfig HandWritten_ParseBind_Small()
    {
        using var doc = TomlDocument.Parse(_smallUtf8);
        return HandWrittenExtremeBinder.Read(doc.Root);
    }

    [Benchmark(Description = "Generated: Parse+Bind (Small ~3KB)")]
    public ExtremeServiceConfig Generated_ParseBind_Small()
    {
        using var doc = TomlDocument.Parse(_smallUtf8);
        return ExtremeServiceConfigTomlite.Read(doc.Root);
    }

    [Benchmark(Description = "HandWritten: Bind-only (Small ~3KB)")]
    public ExtremeServiceConfig HandWritten_Bind_Small()
        => HandWrittenExtremeBinder.Read(_smallDoc.Root);

    [Benchmark(Description = "Generated: Bind-only (Small ~3KB)")]
    public ExtremeServiceConfig Generated_Bind_Small()
        => ExtremeServiceConfigTomlite.Read(_smallDoc.Root);

    [Benchmark(Description = "HandWritten: Write+Render (Small ~3KB)")]
    public byte[] HandWritten_Write_Small()
    {
        using var doc = TomlDocument.Create();
        HandWrittenExtremeBinder.Write(doc.Root, _smallModel);
        return doc.ToUtf8Bytes(TomlWriteMode.Preserve);
    }

    [Benchmark(Description = "Generated: Write+Render (Small ~3KB)")]
    public byte[] Generated_Write_Small()
    {
        using var doc = TomlDocument.Create();
        ExtremeServiceConfigTomlite.Write(doc.Root, _smallModel);
        return doc.ToUtf8Bytes(TomlWriteMode.Preserve);
    }

    // --- Medium (~15 KB, 50 endpoints / 20 workers) ---
    [Benchmark(Description = "HandWritten: Parse+Bind (Medium ~15KB)")]
    public ExtremeServiceConfig HandWritten_ParseBind_Medium()
    {
        using var doc = TomlDocument.Parse(_mediumUtf8);
        return HandWrittenExtremeBinder.Read(doc.Root);
    }

    [Benchmark(Description = "Generated: Parse+Bind (Medium ~15KB)")]
    public ExtremeServiceConfig Generated_ParseBind_Medium()
    {
        using var doc = TomlDocument.Parse(_mediumUtf8);
        return ExtremeServiceConfigTomlite.Read(doc.Root);
    }

    [Benchmark(Description = "HandWritten: Bind-only (Medium ~15KB)")]
    public ExtremeServiceConfig HandWritten_Bind_Medium()
        => HandWrittenExtremeBinder.Read(_mediumDoc.Root);

    [Benchmark(Description = "Generated: Bind-only (Medium ~15KB)")]
    public ExtremeServiceConfig Generated_Bind_Medium()
        => ExtremeServiceConfigTomlite.Read(_mediumDoc.Root);

    [Benchmark(Description = "HandWritten: Write+Render (Medium ~15KB)")]
    public byte[] HandWritten_Write_Medium()
    {
        using var doc = TomlDocument.Create();
        HandWrittenExtremeBinder.Write(doc.Root, _mediumModel);
        return doc.ToUtf8Bytes(TomlWriteMode.Preserve);
    }

    [Benchmark(Description = "Generated: Write+Render (Medium ~15KB)")]
    public byte[] Generated_Write_Medium()
    {
        using var doc = TomlDocument.Create();
        ExtremeServiceConfigTomlite.Write(doc.Root, _mediumModel);
        return doc.ToUtf8Bytes(TomlWriteMode.Preserve);
    }

    // --- Large (~130 KB, 500 endpoints / 100 workers) ---
    [Benchmark(Description = "HandWritten: Parse+Bind (Large ~130KB)")]
    public ExtremeServiceConfig HandWritten_ParseBind_Large()
    {
        using var doc = TomlDocument.Parse(_largeUtf8);
        return HandWrittenExtremeBinder.Read(doc.Root);
    }

    [Benchmark(Description = "Generated: Parse+Bind (Large ~130KB)")]
    public ExtremeServiceConfig Generated_ParseBind_Large()
    {
        using var doc = TomlDocument.Parse(_largeUtf8);
        return ExtremeServiceConfigTomlite.Read(doc.Root);
    }

    [Benchmark(Description = "HandWritten: Bind-only (Large ~130KB)")]
    public ExtremeServiceConfig HandWritten_Bind_Large()
        => HandWrittenExtremeBinder.Read(_largeDoc.Root);

    [Benchmark(Description = "Generated: Bind-only (Large ~130KB)")]
    public ExtremeServiceConfig Generated_Bind_Large()
        => ExtremeServiceConfigTomlite.Read(_largeDoc.Root);
}
#endif
