using System.Diagnostics;
using System.Security.Cryptography;

namespace Tomlite.Benchmarks;

/// <summary>
/// Repeatable retained-memory probe (NOT a BenchmarkDotNet benchmark).
///
/// Measures the managed-heap cost of keeping a parsed document OPEN — the dominant
/// memory scenario for config-as-a-service workloads. It reports:
///   * the input size (what the caller must hold anyway),
///   * the heap growth attributable to one held-open parsed document,
///   * the ratio retained/input.
///
/// Why not [MemoryDiagnoser]? "Allocated" per operation counts TRANSIENT allocations
/// during a benchmark iteration (which for Parse is roughly the same order as the
/// retained graph, but is not a GC-verified steady-state number). This probe forces
/// full blocking/compacting GCs before and after, which is the right tool for
/// "how big is a held-open document".
///
/// The probe holds a batch of independently parsed documents across the second
/// collection, then reports the heap delta per document. The caller's input is
/// live in both measurements; only the documents' own copies count.
///
/// Reproduce:
///   dotnet run -c Release --project benchmarks/Tomlite.Benchmarks -- --retained-probe
///   dotnet run -c Release --project benchmarks/Tomlite.Benchmarks -- --retained-probe 50
/// </summary>
public static class RetainedMemoryProbe
{
    public static void Run(int documents, bool nameCache)
    {
        if (nameCache)
        {
            var (source, keys) = TestDataGenerator.GenerateNameLookupSample(6_001);
            Measure(source, documents, "6001 keys / repeated root", ["root"], 64);
            Measure(source, documents, "6001 keys / two full passes", keys, keys.Length * 2);
        }
        else
        {
            byte[] source = TestDataGenerator.ToUtf8(TestDataGenerator.GenerateProbeSample());
            Measure(source, documents, "mixed 50 tables", [], 0);
        }
    }

    private static void Measure(byte[] bytes, int documents, string sample, string[] keys, int reads)
    {
        Console.WriteLine($"RetainedMemoryProbe ({sample}, held={documents}, input={bytes.Length:N0} B, sha256={Convert.ToHexString(SHA256.HashData(bytes))})");
        Console.WriteLine();
        Console.WriteLine("| Metric | Value |");
        Console.WriteLine("| :--- | ---: |");

        using (var warmup = TomlDocument.Parse(bytes)) ReadKeys(warmup); // JIT before counting live bytes.
        var held = new TomlDocument[documents];
        ForceGc();
        long before = GC.GetTotalMemory(forceFullCollection: false);
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long started = Stopwatch.GetTimestamp();
        for (int i = 0; i < held.Length; i++)
        {
            held[i] = TomlDocument.Parse(bytes);
        }
        TimeSpan elapsed = Stopwatch.GetElapsedTime(started);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        ForceGc();
        long cold = GC.GetTotalMemory(forceFullCollection: false);
        long warm = cold;
        long queryAllocated = 0;
        if (reads != 0)
        {
            long queryStart = GC.GetAllocatedBytesForCurrentThread();
            foreach (var doc in held) ReadKeys(doc);
            queryAllocated = GC.GetAllocatedBytesForCurrentThread() - queryStart;
            ForceGc();
            warm = GC.GetTotalMemory(forceFullCollection: false);
        }
        GC.KeepAlive(held);
        GC.KeepAlive(bytes);
        foreach (var doc in held) doc.Dispose();

        double retained = (cold - before) / (double)documents;
        Console.WriteLine($"| input bytes (UTF-8 sample) | {bytes.Length:N0} B |");
        Console.WriteLine($"| cold retained per held-open doc | {retained:N0} B |");
        Console.WriteLine($"| cold retained / input ratio | {retained / bytes.Length:F2}x |");
        Console.WriteLine($"| allocated per parse | {allocated / (double)documents:N0} B |");
        Console.WriteLine($"| parse time (batch mean, not a throughput benchmark) | {elapsed.TotalMilliseconds / documents:F2} ms |");
        if (reads != 0)
        {
            Console.WriteLine($"| warm retained per held-open doc ({reads:N0} reads) | {(warm - before) / (double)documents:N0} B |");
            Console.WriteLine($"| additional retained per doc after reads | {(warm - cold) / (double)documents:N0} B |");
            Console.WriteLine($"| total query allocations per doc | {queryAllocated / (double)documents:N0} B |");
        }
        Console.WriteLine();
        Console.WriteLine("Retained is a managed-heap delta after full GC, not process memory or peak usage.");

        void ReadKeys(TomlDocument doc)
        {
            for (int i = 0; i < reads; i++) _ = doc.Get<int>(keys[i % keys.Length]);
        }
    }

    private static void ForceGc()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
    }
}
