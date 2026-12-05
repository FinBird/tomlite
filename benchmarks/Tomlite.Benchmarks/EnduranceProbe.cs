using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Tomlite.Benchmarks;

/// <summary>
/// Long-running endurance and memory/throughput telemetry probe.
/// Periodically measures fixed-payload parse efficiency (1 KB, ~100 KB, ~1 MB),
/// managed heap (pre-GC &amp; post-full-GC), GC counts/fragmentation, and process working set.
/// </summary>
public static class EnduranceProbe
{
    private readonly record struct SampleMetrics(
        TimeSpan Elapsed,
        long Iterations,
        double TotalParsedMiB,
        double SmallUs,
        double SmallMbps,
        double MediumUs,
        double MediumMbps,
        double HugeUs,
        double HugeMbps,
        long ManagedBeforeGcBytes,
        long LiveHeapAfterGcBytes,
        long HeapCommittedBytes,
        long FragmentedBytes,
        long WorkingSetBytes,
        long PrivateMemoryBytes,
        long TotalAllocatedBytes,
        int Gen0,
        int Gen1,
        int Gen2,
        int Errors);

    public static int Run(ReadOnlySpan<string> args)
    {
        double durationSeconds = 120.0 * 60.0;
        int intervalSeconds = 300;
        string? logPath = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "--help" or "-h")
            {
                PrintUsage();
                return 0;
            }
            if (arg == "--minutes" && i + 1 < args.Length
                && double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out double mins)
                && mins > 0)
            {
                durationSeconds = mins * 60.0;
            }
            else if (arg == "--seconds" && i + 1 < args.Length
                && double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out double secs)
                && secs > 0)
            {
                durationSeconds = secs;
            }
            else if (arg == "--interval-seconds" && i + 1 < args.Length
                && int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int interval)
                && interval > 0)
            {
                intervalSeconds = interval;
            }
            else if (arg == "--log" && i + 1 < args.Length)
            {
                logPath = args[++i];
            }
            else
            {
                Console.Error.WriteLine($"Invalid or incomplete argument: {arg}");
                PrintUsage();
                return 2;
            }
        }

        StreamWriter? logWriter = null;
        if (!string.IsNullOrWhiteSpace(logPath))
        {
            string fullLogPath = Path.GetFullPath(logPath);
            string? dir = Path.GetDirectoryName(fullLogPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            logWriter = new StreamWriter(fullLogPath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true,
            };
        }

        try
        {
            return Execute(TimeSpan.FromSeconds(durationSeconds), TimeSpan.FromSeconds(intervalSeconds), logWriter);
        }
        finally
        {
            logWriter?.Dispose();
        }
    }

    private static int Execute(TimeSpan duration, TimeSpan interval, StreamWriter? log)
    {
        byte[] smallBytes = TestDataGenerator.ToUtf8(TestDataGenerator.GenerateSmall());
        byte[] medium100KbBytes = BuildMedium100KbPayload();
        byte[] huge1MbBytes = TestDataGenerator.ToUtf8(TestDataGenerator.GenerateHuge());
        byte[] editBytes = TestDataGenerator.ToUtf8(TestDataGenerator.EditSample);

        // Warm up Tiered Compilation / Dynamic PGO across parse, query, edit, and all render modes before t=0 baseline.
        for (int i = 0; i < 40; i++)
        {
            RunWorkloadIteration(smallBytes, medium100KbBytes, huge1MbBytes, editBytes, includeHuge: i % 10 == 0);
        }
        _ = MeasureThroughput(smallBytes, 2_000);
        _ = MeasureThroughput(medium100KbBytes, 60);
        _ = MeasureThroughput(huge1MbBytes, 8);

        WriteLine(log, $"# Tomlite Endurance Probe started at {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        WriteLine(log, $"# Target duration: {duration.TotalMinutes:F2} min ({duration.TotalSeconds:F0}s), interval: {interval.TotalSeconds:F0}s");
        WriteLine(log, $"# Payloads: Small={smallBytes.Length:N0} B, Medium100K={medium100KbBytes.Length:N0} B, Huge1M={huge1MbBytes.Length:N0} B");
        WriteLine(log, $"# Environment: {Environment.OSVersion}, .NET {Environment.Version}, {Environment.ProcessorCount} logical cores");
        WriteLine(log, string.Empty);
        WriteLine(log,
            "| Elapsed | Iter | Parsed MiB | Small (us/op, MB/s) | Medium ~100KB (us/op, MB/s) | Huge ~1MB (us/op, MB/s) | Managed | Live Heap (post-GC) | Working Set | Private Mem | Frag | GC (0/1/2) | Total Alloc | Err |");
        WriteLine(log,
            "|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");

        bool stopRequested = false;
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            stopRequested = true;
        };
        Console.CancelKeyPress += cancelHandler;

        long totalIterations = 0;
        long totalBytesParsed = 0;
        int errorCount = 0;

        var totalWatch = Stopwatch.StartNew();
        var intervalWatch = Stopwatch.StartNew();

        try
        {
            SampleMetrics baseline = CaptureAndPrint(
                totalWatch.Elapsed,
                totalIterations,
                totalBytesParsed,
                errorCount,
                smallBytes,
                medium100KbBytes,
                huge1MbBytes,
                log);

            SampleMetrics latest = baseline;

            while (!stopRequested && totalWatch.Elapsed < duration)
            {
                bool includeHuge = (totalIterations % 10) == 0;
                try
                {
                    totalBytesParsed += RunWorkloadIteration(smallBytes, medium100KbBytes, huge1MbBytes, editBytes, includeHuge);
                }
                catch (Exception ex)
                {
                    errorCount++;
                    WriteLine(log, $"# [ERROR] iter={totalIterations}: {ex.GetType().Name}: {ex.Message}");
                }

                totalIterations++;

                if (intervalWatch.Elapsed >= interval)
                {
                    latest = CaptureAndPrint(
                        totalWatch.Elapsed,
                        totalIterations,
                        totalBytesParsed,
                        errorCount,
                        smallBytes,
                        medium100KbBytes,
                        huge1MbBytes,
                        log);
                    intervalWatch.Restart();
                }
            }

            if (totalIterations > latest.Iterations)
            {
                latest = CaptureAndPrint(
                    totalWatch.Elapsed,
                    totalIterations,
                    totalBytesParsed,
                    errorCount,
                    smallBytes,
                    medium100KbBytes,
                    huge1MbBytes,
                    log);
            }

            WriteLine(log, string.Empty);
            WriteLine(log, "# Summary vs t=0 baseline");
            WriteLine(log, FormattableString.Invariant($"- Total elapsed: {latest.Elapsed:hh\\:mm\\:ss}, iterations: {latest.Iterations:N0}, parsed: {latest.TotalParsedMiB:F1} MiB, errors: {latest.Errors}"));
            WriteLine(log, FormattableString.Invariant($"- Live heap (post-GC): {FormatBytes(baseline.LiveHeapAfterGcBytes)} -> {FormatBytes(latest.LiveHeapAfterGcBytes)} (delta {FormatSignedBytes(latest.LiveHeapAfterGcBytes - baseline.LiveHeapAfterGcBytes)})"));
            WriteLine(log, FormattableString.Invariant($"- Working set: {FormatBytes(baseline.WorkingSetBytes)} -> {FormatBytes(latest.WorkingSetBytes)} (delta {FormatSignedBytes(latest.WorkingSetBytes - baseline.WorkingSetBytes)})"));
            WriteLine(log, FormattableString.Invariant($"- Parse Small: {baseline.SmallUs:F1} us ({baseline.SmallMbps:F1} MB/s) -> {latest.SmallUs:F1} us ({latest.SmallMbps:F1} MB/s)"));
            WriteLine(log, FormattableString.Invariant($"- Parse Medium: {baseline.MediumUs:F1} us ({baseline.MediumMbps:F1} MB/s) -> {latest.MediumUs:F1} us ({latest.MediumMbps:F1} MB/s)"));
            WriteLine(log, FormattableString.Invariant($"- Parse Huge: {baseline.HugeUs:F1} us ({baseline.HugeMbps:F1} MB/s) -> {latest.HugeUs:F1} us ({latest.HugeMbps:F1} MB/s)"));
            WriteLine(log, FormattableString.Invariant($"- End timestamp: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}"));

            return errorCount == 0 ? 0 : 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    private static SampleMetrics CaptureAndPrint(
        TimeSpan elapsed,
        long iterations,
        long totalBytesParsed,
        int errors,
        byte[] smallBytes,
        byte[] mediumBytes,
        byte[] hugeBytes,
        StreamWriter? log)
    {
        var (smallUs, smallMbps) = MeasureThroughput(smallBytes, 2_000);
        var (mediumUs, mediumMbps) = MeasureThroughput(mediumBytes, 60);
        var (hugeUs, hugeMbps) = MeasureThroughput(hugeBytes, 8);

        long managedBeforeGc = GC.GetTotalMemory(forceFullCollection: false);
        ForceGc();
        long liveHeapAfterGc = GC.GetTotalMemory(forceFullCollection: false);
        GCMemoryInfo gcInfo = GC.GetGCMemoryInfo();

        using var proc = Process.GetCurrentProcess();
        proc.Refresh();

        var metrics = new SampleMetrics(
            elapsed,
            iterations,
            totalBytesParsed / (1024.0 * 1024.0),
            smallUs,
            smallMbps,
            mediumUs,
            mediumMbps,
            hugeUs,
            hugeMbps,
            managedBeforeGc,
            liveHeapAfterGc,
            gcInfo.TotalCommittedBytes,
            gcInfo.FragmentedBytes,
            proc.WorkingSet64,
            proc.PrivateMemorySize64,
            GC.GetTotalAllocatedBytes(precise: false),
            GC.CollectionCount(0),
            GC.CollectionCount(1),
            GC.CollectionCount(2),
            errors);

        string row = FormattableString.Invariant(
            $"| {metrics.Elapsed:hh\\:mm\\:ss} | {metrics.Iterations:N0} | {metrics.TotalParsedMiB:F1} | {metrics.SmallUs:F1} ({metrics.SmallMbps:F0}) | {metrics.MediumUs:F1} ({metrics.MediumMbps:F0}) | {metrics.HugeUs:F0} ({metrics.HugeMbps:F0}) | {FormatBytes(metrics.ManagedBeforeGcBytes)} | {FormatBytes(metrics.LiveHeapAfterGcBytes)} | {FormatBytes(metrics.WorkingSetBytes)} | {FormatBytes(metrics.PrivateMemoryBytes)} | {FormatBytes(metrics.FragmentedBytes)} | {metrics.Gen0}/{metrics.Gen1}/{metrics.Gen2} | {FormatBytes(metrics.TotalAllocatedBytes)} | {metrics.Errors} |");
        WriteLine(log, row);
        return metrics;
    }

    private static (double UsPerOp, double MegabytesPerSec) MeasureThroughput(byte[] payload, int ops)
    {
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < ops; i++)
        {
            using var doc = TomlDocument.Parse(payload);
            _ = doc.Root.Count;
        }
        TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
        double usPerOp = elapsed.TotalMicroseconds / ops;
        double mbPerSec = (payload.Length * (double)ops) / (1024.0 * 1024.0 * Math.Max(elapsed.TotalSeconds, 1e-9));
        return (usPerOp, mbPerSec);
    }

    private static long RunWorkloadIteration(
        byte[] smallBytes,
        byte[] mediumBytes,
        byte[] hugeBytes,
        byte[] editBytes,
        bool includeHuge)
    {
        long bytes = 0;

        using (var smallDoc = TomlDocument.Parse(smallBytes))
        {
            if (smallDoc["app"]["workers"].Get<int>() != 8)
            {
                throw new InvalidOperationException("Unexpected app.workers value.");
            }
            bytes += smallBytes.Length;
        }

        using (var mediumDoc = TomlDocument.Parse(mediumBytes))
        {
            if (mediumDoc["nodes"].Count != 320)
            {
                throw new InvalidOperationException($"Unexpected nodes count: {mediumDoc["nodes"].Count}");
            }
            bytes += mediumBytes.Length;
        }

        if (includeHuge)
        {
            using var hugeDoc = TomlDocument.Parse(hugeBytes);
            if (hugeDoc["records"][4499]["seq"].Get<int>() != 4499)
            {
                throw new InvalidOperationException("Unexpected huge last record.");
            }
            bytes += hugeBytes.Length;
        }

        using (var editDoc = TomlDocument.Parse(editBytes))
        {
            editDoc["server"]["port"] = 9443;
            editDoc["server"]["cache"]["cluster_mode"] = true;
            string preserved = editDoc.ToTomlString(TomlWriteMode.Preserve);
            string canonical = editDoc.ToTomlString(TomlWriteMode.Canonical);
            string formatted = editDoc.ToTomlString(TomlWriteMode.Format);

            using var checkDoc = TomlDocument.Parse(preserved);
            if (checkDoc["server"]["port"].Get<int>() != 9443
                || !preserved.Contains("# bind host", StringComparison.Ordinal)
                || canonical.Length == 0
                || formatted.Length == 0)
            {
                throw new InvalidOperationException("Edit/render round-trip invariant failed.");
            }
            bytes += editBytes.Length + preserved.Length;
        }

        return bytes;
    }

    private static byte[] BuildMedium100KbPayload()
    {
        var sb = new StringBuilder(110 * 1024);
        sb.AppendLine("# Medium configuration sample (~100 KB) for endurance checks");
        for (int i = 0; i < 320; i++)
        {
            sb.AppendLine("[[nodes]]");
            sb.AppendLine(FormattableString.Invariant($"id = {1000 + i}"));
            sb.AppendLine(FormattableString.Invariant($"hostname = \"worker-{i:D3}.prod.internal\""));
            sb.AppendLine(FormattableString.Invariant($"ip = \"10.240.{(i / 254)}.{((i % 254) + 1)}\""));
            sb.AppendLine(FormattableString.Invariant($"cores = {(i % 4 + 1) * 4}"));
            sb.AppendLine(FormattableString.Invariant($"memory_gb = {(i % 4 + 1) * 16}"));
            sb.AppendLine(FormattableString.Invariant($"rack = \"rack-{(i / 10) + 1}\""));
            sb.AppendLine($"is_canary = {(i < 16 ? "true" : "false")}");
            sb.AppendLine($"labels = {{ env = \"prod\", role = \"worker\", tier = \"compute-{i % 3}\" }}");
            sb.AppendLine(FormattableString.Invariant($"metrics_port = {9100 + (i % 50)}"));
            sb.AppendLine(FormattableString.Invariant($"last_heartbeat = 2026-11-04T10:{i % 60:D2}:30Z"));
            sb.AppendLine(FormattableString.Invariant($"disk_usage_pct = {45.2 + (i % 30):F1}"));
            sb.AppendLine(FormattableString.Invariant($"notes = \"Primary worker node for batch pipeline {i}\""));
            sb.AppendLine();
        }
        return TestDataGenerator.ToUtf8(sb.ToString());
    }

    private static void ForceGc()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return FormattableString.Invariant($"{bytes} B");
        }
        if (bytes < 1024L * 1024)
        {
            return FormattableString.Invariant($"{bytes / 1024.0:F1} KB");
        }
        if (bytes < 1024L * 1024 * 1024)
        {
            return FormattableString.Invariant($"{bytes / (1024.0 * 1024.0):F2} MB");
        }
        return FormattableString.Invariant($"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB");
    }

    private static string FormatSignedBytes(long delta)
        => delta >= 0 ? "+" + FormatBytes(delta) : "-" + FormatBytes(-delta);

    private static void WriteLine(StreamWriter? log, string line)
    {
        Console.WriteLine(line);
        log?.WriteLine(line);
    }

    private static void PrintUsage()
    {
        Console.Error.WriteLine("Usage: --endurance [--minutes <double>] [--seconds <double>] [--interval-seconds <int>] [--log <path>]");
    }
}
