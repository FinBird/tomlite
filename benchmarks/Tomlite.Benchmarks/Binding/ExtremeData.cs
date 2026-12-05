namespace Tomlite.Benchmarks;

internal static class ExtremeData
{
    internal static ExtremeServiceConfig Create(int endpointCount, int workerCount)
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
}
