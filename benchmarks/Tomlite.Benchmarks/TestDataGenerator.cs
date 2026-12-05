using System.Text;

namespace Tomlite.Benchmarks;

/// <summary>
/// Generates fixture documents without external data files. Numeric literals use the
/// invariant culture; samples built with AppendLine keep the platform's newline style.
/// Sizes quoted in comments are approximate (measured in UTF-8).
/// </summary>
public static class TestDataGenerator
{

    // ------------------------------------------------------------------
    // Size ladder: small / medium / large / extra-large / huge
    // ------------------------------------------------------------------

    public static string GenerateSmall()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Small configuration sample (~1 KB)");
        sb.AppendLine("[app]");
        sb.AppendLine("name = \"tomlite-benchmark\"");
        sb.AppendLine("version = \"1.0.0\"");
        sb.AppendLine("environment = \"production\"");
        sb.AppendLine("debug = false");
        sb.AppendLine("workers = 8");
        sb.AppendLine("timeout_seconds = 30.5");
        sb.AppendLine();
        sb.AppendLine("[database]");
        sb.AppendLine("server = \"192.168.1.100\"");
        sb.AppendLine("port = 5432");
        sb.AppendLine("database = \"benchmark_db\"");
        sb.AppendLine("pool_size = 50");
        sb.AppendLine("ssl = true");
        sb.AppendLine();
        sb.AppendLine("[cache]");
        sb.AppendLine("enabled = true");
        sb.AppendLine("ttl = 3600");
        sb.AppendLine("endpoints = [ \"10.0.0.1:6379\", \"10.0.0.2:6379\", \"10.0.0.3:6379\" ]");
        sb.AppendLine();
        sb.AppendLine("[logging]");
        sb.AppendLine("level = \"Information\"");
        sb.AppendLine("path = \"/var/log/app.log\"");
        sb.AppendLine("console = true");
        sb.AppendLine("json_format = false");
        sb.AppendLine();
        sb.AppendLine("[features]");
        sb.AppendLine("enable_metrics = true");
        sb.AppendLine("enable_tracing = false");
        sb.AppendLine("sample_rate = 0.05");
        sb.AppendLine();
        sb.AppendLine("[security]");
        sb.AppendLine("jwt_secret = \"a-very-long-secret-key-for-jwt-tokens-1234567890\"");
        sb.AppendLine("token_expiry_minutes = 60");
        sb.AppendLine("allowed_origins = [ \"https://example.com\", \"https://app.example.com\" ]");
        return sb.ToString();
    }

    public static string GenerateMedium()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Medium configuration sample (~4 KB)");
        sb.AppendLine("[meta]");
        sb.AppendLine("generated_at = 2026-11-04T12:00:00Z");
        sb.AppendLine("project = \"Tomlite Comprehensive Benchmark Suite\"");
        sb.AppendLine("author = \"Performance Team <perf@tomlite.internal>\"");
        sb.AppendLine();

        for (int i = 0; i < 20; i++)
        {
            sb.AppendLine($"[services.svc_{i}]");
            sb.AppendLine($"name = \"service_{i}\"");
            sb.AppendLine($"host = \"10.10.{i}.100\"");
            sb.AppendLine($"port = {8000 + i}");
            sb.AppendLine($"active = {(i % 2 == 0 ? "true" : "false")}");
            sb.AppendLine(FormattableString.Invariant($"weight = {0.1 * (i + 1):F2}"));
            sb.AppendLine($"tags = [ \"zone-a\", \"tier-{(i % 3) + 1}\", \"v2\" ]");
            sb.AppendLine($"description = \"Microservice {i} handles regional background workloads and data aggregation.\"");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static string GenerateLarge()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Large configuration sample (~32 KB)");
        sb.AppendLine("[system]");
        sb.AppendLine("cluster_id = \"cluster-prod-east-01\"");
        sb.AppendLine("region = \"ap-east-1\"");
        sb.AppendLine("nodes_count = 100");
        sb.AppendLine();

        for (int i = 0; i < 100; i++)
        {
            sb.AppendLine("[[nodes]]");
            sb.AppendLine($"id = {1000 + i}");
            sb.AppendLine($"hostname = \"worker-{i:D3}.prod.internal\"");
            sb.AppendLine($"ip = \"10.240.{(i / 254)}.{((i % 254) + 1)}\"");
            sb.AppendLine($"cores = {(i % 4 + 1) * 4}");
            sb.AppendLine($"memory_gb = {(i % 4 + 1) * 16}");
            sb.AppendLine($"rack = \"rack-{(i / 10) + 1}\"");
            sb.AppendLine($"is_canary = {(i < 5 ? "true" : "false")}");
            sb.AppendLine($"labels = {{ env = \"prod\", role = \"worker\", tier = \"compute-{i % 3}\" }}");
            sb.AppendLine($"metrics_port = {9100 + (i % 50)}");
            sb.AppendLine($"last_heartbeat = 2026-11-04T10:{i % 60:D2}:30Z");
            sb.AppendLine(FormattableString.Invariant($"disk_usage_pct = {45.2 + (i % 30):F1}"));
            sb.AppendLine($"notes = \"Primary worker node for batch pipeline {i}\"");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static string GenerateExtraLarge()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Extra Large configuration sample (~256 KB) with Unicode, Chinese comments and deep tables");
        sb.AppendLine("# 这是高密度注释与国际化 UTF-8 配置测试样本");
        sb.AppendLine();

        for (int group = 0; group < 80; group++)
        {
            sb.AppendLine($"# ================= 分组: 业务集群 #{group} ================");
            sb.AppendLine($"[clusters.cluster_{group}]");
            sb.AppendLine($"name = \"华东数据中心集群_{group}\"");
            sb.AppendLine($"location = \"上海-浦东新区-张江机房-{group}\"");
            sb.AppendLine($"capacity = {5000 + group * 100}");
            sb.AppendLine($"active = true");
            sb.AppendLine(FormattableString.Invariant($"threshold = {99.95:F2}"));
            sb.AppendLine();

            for (int sub = 0; sub < 8; sub++)
            {
                sb.AppendLine($"[[clusters.cluster_{group}.endpoints]]");
                sb.AppendLine($"endpoint_id = \"ep_{group}_{sub}\"");
                sb.AppendLine($"url = \"https://ep{sub}.cluster{group}.internal.net/v1/api\"");
                sb.AppendLine($"max_connections = {1000 + sub * 200}");
                sb.AppendLine($"timeout_ms = 500");
                sb.AppendLine($"retry_limit = 3");
                sb.AppendLine($"features = [ \"http2\", \"tls1.3\", \"keep-alive\", \"compression\" ]");
                sb.AppendLine($"description = \"上海核心接入点 #{sub}，支持双向认证与限流熔断保护机制。\"");
                sb.AppendLine();
            }
        }

        return sb.ToString();
    }

    public static string GenerateHuge()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Huge configuration sample (~1 MB) for throughput stress tests");

        for (int i = 0; i < 4500; i++)
        {
            sb.AppendLine("[[records]]");
            sb.AppendLine($"seq = {i}");
            sb.AppendLine($"uuid = \"rec-{i:D8}-abcd-ef01-2345-6789abcdef01\"");
            sb.AppendLine($"timestamp = 2026-11-04T08:{i % 60:D2}:{i % 60:D2}Z");
            sb.AppendLine($"status = \"PROCESSED\"");
            sb.AppendLine(FormattableString.Invariant($"latency_ms = {12.5 + (i % 100) * 0.1:F2}"));
            sb.AppendLine($"retry_count = {i % 4}");
            sb.AppendLine($"success = {(i % 50 != 0 ? "true" : "false")}");
            sb.AppendLine($"attributes = [ \"tag_{i % 10}\", \"bucket_{i % 5}\", \"v1.1\" ]");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public const int DeepGroupCount = 40;

    /// <summary>Deep-path sample (~10 KB): 40 tables reached through an 8-segment
    /// key path (<c>deep.gNN.a.b.c.d.e.val</c>), for flat-pass-through vs cursor-chain
    /// lookup comparisons at path depths the medium sample does not reach.</summary>
    public static string GenerateDeep()
    {
        var sb = new StringBuilder(12 * 1024);
        sb.AppendLine("# Deep-path configuration sample (~10 KB, 40 x 7-level chains)");
        for (int i = 0; i < DeepGroupCount; i++)
        {
            sb.AppendLine($"[deep.g{i:D2}.a.b.c.d.e]");
            sb.AppendLine($"val = {1000 + i}");
            sb.AppendLine($"name = \"leaf-{i:D2}\"");
            sb.AppendLine($"tags = [ \"d1\", \"d2\" ]");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------
    // Edit-sample: a document whose whole point is Preserve-mode fidelity
    // (comments + formatting that naive serializers drop).
    // ------------------------------------------------------------------

    public const string EditSample = """
        # ==========================================
        # Application core config (comments/roundtrip fidelity)
        # ==========================================
        [application]
        name = "Tomlite App"               # application name
        version = "2.1.0"                  # semver
        environment = "staging"            # runtime env
        debug_mode = true                  # debug switch

        [server]
        host = "127.0.0.1"                 # bind host
        port = 8080                        # listen port
        max_workers = 16                   # max worker threads
        keep_alive_timeout = 65.0          # keep-alive seconds

        # Cache cluster
        [server.cache]
        redis_url = "redis://10.0.0.1"     # Redis primary
        cluster_mode = false               # cluster switch
        """;

    // ------------------------------------------------------------------
    // Retained-memory probe sample: a mid-size doc held open by the caller
    // (the shape of "config loaded at startup, read for process lifetime").
    // ------------------------------------------------------------------

    public const int ProbeTableCount = 50;
    public const int ProbeRowsPerTable = 10;

    public static string GenerateProbeSample()
    {
        var sb = new StringBuilder(64 * 1024);
        sb.AppendLine("# Retained-memory probe sample (~40 KB, 50 tables x 10 rows)");
        for (int t = 0; t < ProbeTableCount; t++)
        {
            sb.AppendLine($"[shards.shard_{t:D2}]");
            sb.AppendLine($"name = \"shard-{t:D2}\"");
            sb.AppendLine($"region = \"r{t % 4}\"");
            sb.AppendLine(FormattableString.Invariant($"weight = {1.0 + t * 0.01:F2}"));
            for (int r = 0; r < ProbeRowsPerTable; r++)
            {
                sb.AppendLine($"key_{r:D2} = \"value-{t:D2}-{r:D2}-pad-pad-pad-pad\"");
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static (byte[] Source, string[] Keys) GenerateNameLookupSample(int keyCount)
    {
        var text = new StringBuilder("root = 1\n");
        var keys = new string[keyCount];
        keys[0] = "root";
        for (int i = 1; i < keyCount; i++)
        {
            string key = FormattableString.Invariant($"k{i - 1}");
            text.Append(key).Append("=1\n");
            keys[i] = key;
        }
        new Random(443291).Shuffle(keys);
        return (ToUtf8(text.ToString()), keys);
    }

    public static byte[] ToUtf8(string text) => Encoding.UTF8.GetBytes(text);
}
