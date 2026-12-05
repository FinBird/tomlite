using System.Diagnostics;
using System.Text;
using Tomlite;
using Tomlite.Fuzz;

namespace Tomlite.Fuzz;

/// <summary>
/// Mode × scale probe: deterministic documents at 1KB/100KB/1MB driven through every
/// public mode (parse / flat+cursor query / transactional+indexer edits / AoT replace+insert /
/// inline-table append / Preserve+Canonical+Format render / pending flush / concurrent writers
/// / atomic save / disk load / BOM and CRLF parse), asserting correctness per scenario and
/// reporting ns/op + allocated bytes/op.
/// Scenarios that use APIs added in this change (Format render, inline append, AoT insert,
/// SetInlineTable) are compiled out with BASELINE_BUILD so the same probe measures the
/// pre-change baseline from a git worktree.
/// </summary>
public static class Probe
{
    private static readonly int[] ParseScales = [1024, 100 * 1024, 1024 * 1024];

    public static int RunPerf(string[] args)
    {
        int reps = args.Length > 1 && int.TryParse(args[1], out int r) ? Math.Max(r, 1) : 3;
        var results = new Dictionary<string, (double NsPerOp, double AllocPerOp, int Gen2)>();

        foreach (var scale in ParseScales)
        {
            Measure(results, reps, () => ScenarioParse(scale), $"parse {FmtSize(scale)}");
            Measure(results, reps, () => ScenarioRender(scale, TomlWriteMode.Preserve), $"render_preserve {FmtSize(scale)}");
            Measure(results, reps, () => ScenarioRender(scale, TomlWriteMode.Canonical), $"render_canonical {FmtSize(scale)}");
#if !BASELINE_BUILD
            Measure(results, reps, () => ScenarioRender(scale, TomlWriteMode.Format), $"render_format {FmtSize(scale)}");
#endif
        }

        const int midScale = 100 * 1024;
        Measure(results, reps, () => ScenarioQueryFlat(midScale), "query_flat 100K");
        Measure(results, reps, () => ScenarioQueryCursor(midScale), "query_cursor 100K");
        Measure(results, reps, () => ScenarioEditTx(midScale, 100), "edit_tx100 100K");
        Measure(results, reps, () => ScenarioIndexerWrites(midScale, 100), "indexer_write100 100K");
        Measure(results, reps, () => ScenarioAotReplace(midScale, 100), "aot_replace100 100K");
        Measure(results, reps, () => ScenarioReparse(midScale), "reparse_only 100K");
#if !BASELINE_BUILD
        Measure(results, reps, () => ScenarioAotInsert(midScale, 100), "aot_insert100 100K");
        Measure(results, reps, () => ScenarioInlineAppend(midScale, 100), "inline_append100 100K");
        Measure(results, reps, () => ScenarioSetInlineTable(midScale, 100), "set_inline100 100K");
#endif
        Measure(results, reps, () => ScenarioPendingFlush(midScale, 10), "pending_flush10 100K");
        Measure(results, reps, () => ScenarioConcurrentWrites(midScale, 4, 100), "concurrent_write4x100 100K");
        Measure(results, reps, () => ScenarioSaveAtomic(midScale, 10), "save_atomic10 100K");
        Measure(results, reps, () => ScenarioParseBom(midScale), "parse_bom 100K");
        Measure(results, reps, () => ScenarioParseCrlf(midScale), "parse_crlf 100K");
        Measure(results, reps, () => ScenarioLoadDisk(midScale, 10), "load_disk10 100K");

        Console.WriteLine();
        Console.WriteLine($"{"scenario",-28} {"ns/op",12} {"alloc/op",12} {"gen2/gc",8}");
        foreach (var (name, (ns, alloc, gen2)) in results.OrderBy(kv => kv.Key))
        {
            if (ns < 0)
            {
                Console.WriteLine($"{name,-28} {"FAILED",12} {"-",12} {"-",8}");
            }
            else
            {
                Console.WriteLine($"{name,-28} {ns,12:F0} {alloc,12:F0} {gen2,8}");
            }
        }
        return results.Values.Any(result => result.NsPerOp < 0) ? 1 : 0;
    }

    public static int RunModes()
    {
        int failures = 0;
        var sw = Stopwatch.StartNew();
        foreach (var scale in ParseScales)
        {
            Console.WriteLine($"--- mode × correctness matrix @ {FmtSize(scale)} ---");

            // Parse + Preserve round trip.
            byte[] source = GenerateDoc(scale);
            using (var doc = TomlDocument.Parse(source, NoLimits))
            {
                if (!doc.ToUtf8Bytes(TomlWriteMode.Preserve).AsSpan().SequenceEqual(source))
                {
                    Report(ref failures, $"preserve bytes differ @ {scale}");
                }

                // Edits of every supported kind, then the round-trip oracle.
                ApplyAllEdits(doc);
                failures += VerifyAfterEdits(doc, scale);

                byte[] canonical = doc.ToUtf8Bytes(TomlWriteMode.Canonical);
                using var reCanonical = TomlDocument.Parse(canonical, NoLimits);
                if (!string.Equals(Harness.Dump(doc.Root), Harness.Dump(reCanonical.Root), StringComparison.Ordinal))
                {
                    Report(ref failures, $"canonical semantics differ @ {scale}");
                }

#if !BASELINE_BUILD
                // Format: idempotent, comment-preserving, semantically identical.
                byte[] format1 = doc.ToUtf8Bytes(TomlWriteMode.Format);
                using var reFormat = TomlDocument.Parse(format1, NoLimits);
                byte[] format2 = reFormat.ToUtf8Bytes(TomlWriteMode.Format);
                if (!format1.AsSpan().SequenceEqual(format2))
                {
                    Report(ref failures, $"format not idempotent @ {scale}");
                }
                using var reFormat2 = TomlDocument.Parse(format1, NoLimits);
                if (!string.Equals(Harness.Dump(doc.Root), Harness.Dump(reFormat2.Root), StringComparison.Ordinal))
                {
                    Report(ref failures, $"format semantics differ @ {scale}");
                }
                if (CountCommentLines(source) != CountCommentLines(format1))
                {
                    Report(ref failures, $"format lost comments @ {scale}");
                }
#endif
            }

            Console.WriteLine($"    ok ({sw.Elapsed.TotalSeconds:F1}s total)");
        }

        Console.WriteLine(failures == 0 ? "modes: ALL PASS" : $"modes: {failures} FAILURE(S)");
        return failures == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------
    // Scenarios
    // ------------------------------------------------------------------

    private static readonly TomlParseOptions NoLimits = new() { MaxFileSize = -1 };

    private static void Measure(
        Dictionary<string, (double Ns, double Alloc, int Gen2)> results,
        int reps,
        Func<(long Ns, long Alloc, long Ops)> scenario,
        string name)
    {
        try
        {
            // Warmup pass (also validates correctness), then `reps` measured passes; the min
            // ns/op wins to damp scheduling noise on a shared machine. At 100KB+ scales the
            // scenarios allocate LOH-sized buffers, so Gen2 collections punctuate the runs —
            // the recorded count tells the reader whether a number is compute-bound or
            // GC-pause-bound (a ~15ms Gen2 pause spread over 30 ops inflates the mean by
            // ~0.5ms/op).
            scenario();
            double bestNs = double.MaxValue;
            double bestAlloc = 0;
            int bestGen2 = 0;
            for (int i = 0; i < reps; i++)
            {
                int gen2Before = GC.CollectionCount(2);
                var (ns, alloc, _) = scenario();
                int gen2 = GC.CollectionCount(2) - gen2Before;
                if (ns < bestNs) { bestNs = ns; bestAlloc = alloc; bestGen2 = gen2; }
            }
            results[name] = (bestNs, bestAlloc, bestGen2);
        }
        catch (Exception ex)
        {
            // A scenario failure is itself a finding (e.g. the pre-change build races
            // and crashes under concurrent writers); record it and keep the rest running.
            Console.Error.WriteLine($"  scenario FAILED: {name}: {ex.GetType().Name}: {ex.Message}");
            results[name] = (-1, -1, 0);
        }
    }

    private static (long, long, long) ScenarioParse(int scale)
    {
        byte[] source = GenerateDoc(scale);
        const int ops = 30;
        long before = GC.GetTotalAllocatedBytes(precise: true);
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < ops; i++)
        {
            using var doc = TomlDocument.Parse(source, NoLimits);
            if (doc.Root.Count < 0) throw new InvalidOperationException();
        }
        sw.Stop();
        return (sw.Elapsed.Ticks * 100L / ops, (GC.GetTotalAllocatedBytes(precise: true) - before) / ops, ops);
    }

    private static (long, long, long) ScenarioRender(int scale, TomlWriteMode mode)
    {
        using var doc = TomlDocument.Parse(GenerateDoc(scale), NoLimits);
        const int ops = 30;
        long before = GC.GetTotalAllocatedBytes(precise: true);
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < ops; i++)
        {
            byte[] bytes = doc.ToUtf8Bytes(mode);
            if (bytes.Length < 0) throw new InvalidOperationException();
        }
        sw.Stop();
        return (sw.Elapsed.Ticks * 100L / ops, (GC.GetTotalAllocatedBytes(precise: true) - before) / ops, ops);
    }

    /// <summary>
    /// Parses a POST-EDIT document (the exact bytes an indexer write commit must
    /// re-parse). Comparing with the `parse` scenario isolates whether an edit commit's
    /// cost is dominated by the mandatory full re-parse or by patch planning.
    /// </summary>
    private static (long, long, long) ScenarioReparse(int scale)
    {
        using var doc = TomlDocument.Parse(GenerateDoc(scale), NoLimits);
        doc["sec0"]["probe"] = 1;                       // one committed edit
        byte[] edited = doc.ToUtf8Bytes(TomlWriteMode.Preserve);

        const int ops = 30;
        long before = GC.GetTotalAllocatedBytes(precise: true);
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < ops; i++)
        {
            using var re = TomlDocument.Parse(edited, NoLimits);
        }
        sw.Stop();
        return (sw.Elapsed.Ticks * 100L / ops, (GC.GetTotalAllocatedBytes(precise: true) - before) / ops, ops);
    }

    private static (long, long, long) ScenarioQueryFlat(int scale)
    {
        using var doc = TomlDocument.Parse(GenerateDoc(scale), NoLimits);
        const int lookups = 2000;
        long before = GC.GetTotalAllocatedBytes(precise: true);
        var sw = Stopwatch.StartNew();
        long sink = 0;
        for (int i = 0; i < lookups; i++)
        {
            sink += doc.Get<long>($"sec{i % 40}", $"key{i % 10}");
        }
        sw.Stop();
        if (sink < 0) throw new InvalidOperationException();
        return (sw.Elapsed.Ticks * 100L / lookups, (GC.GetTotalAllocatedBytes(precise: true) - before) / lookups, lookups);
    }

    private static (long, long, long) ScenarioQueryCursor(int scale)
    {
        using var doc = TomlDocument.Parse(GenerateDoc(scale), NoLimits);
        const int lookups = 2000;
        long before = GC.GetTotalAllocatedBytes(precise: true);
        var sw = Stopwatch.StartNew();
        long sink = 0;
        for (int i = 0; i < lookups; i++)
        {
            sink += doc[$"sec{i % 40}"][$"key{i % 10}"].Get<long>();
        }
        sw.Stop();
        if (sink < 0) throw new InvalidOperationException();
        return (sw.Elapsed.Ticks * 100L / lookups, (GC.GetTotalAllocatedBytes(precise: true) - before) / lookups, lookups);
    }

    private static (long, long, long) ScenarioEditTx(int scale, int writes)
    {
        byte[] source = GenerateDoc(scale);
        const int ops = 10;
        long ns = 0;
        long before = GC.GetTotalAllocatedBytes(precise: true);
        for (int i = 0; i < ops; i++)
        {
            using var doc = TomlDocument.Parse(source, NoLimits);
            long t0 = Stopwatch.GetTimestamp();
            doc.Edit(tx =>
            {
                for (int w = 0; w < writes; w++)
                {
                    tx.Upsert(new[] { $"sec{w % 40}", $"new_{w}" }, (long)w);
                }
            });
            ns += Stopwatch.GetTimestamp() - t0;
        }
        long alloc = GC.GetTotalAllocatedBytes(precise: true) - before;
        // ns per WRITE (a 100-write transaction measured as one commit).
        return (ns * 1_000_000_000L / Stopwatch.Frequency / ops / writes, alloc / ops / writes, ops);
    }

    private static (long, long, long) ScenarioIndexerWrites(int scale, int writes)
    {
        byte[] source = GenerateDoc(scale);
        const int ops = 5;
        long ns = 0;
        long before = GC.GetTotalAllocatedBytes(precise: true);
        for (int i = 0; i < ops; i++)
        {
            using var doc = TomlDocument.Parse(source, NoLimits);
            long t0 = Stopwatch.GetTimestamp();
            for (int w = 0; w < writes; w++)
            {
                doc[$"sec{w % 40}"][$"new_{w}"] = (long)w;
            }
            ns += Stopwatch.GetTimestamp() - t0;
        }
        long alloc = GC.GetTotalAllocatedBytes(precise: true) - before;
        return (ns * 1_000_000_000L / Stopwatch.Frequency / ops / writes, alloc / ops / writes, ops);
    }

    private static (long, long, long) ScenarioAotReplace(int scale, int writes)
    {
        byte[] source = GenerateDoc(scale);
        const int ops = 5;
        long ns = 0;
        long before = GC.GetTotalAllocatedBytes(precise: true);
        for (int i = 0; i < ops; i++)
        {
            using var doc = TomlDocument.Parse(source, NoLimits);
            long t0 = Stopwatch.GetTimestamp();
            for (int w = 0; w < writes; w++)
            {
                doc["items"][w % 20]["name"] = $"renamed-{w}";
            }
            ns += Stopwatch.GetTimestamp() - t0;
        }
        long alloc = GC.GetTotalAllocatedBytes(precise: true) - before;
        return (ns * 1_000_000_000L / Stopwatch.Frequency / ops / writes, alloc / ops / writes, ops);
    }

#if !BASELINE_BUILD
    private static (long, long, long) ScenarioAotInsert(int scale, int writes)
    {
        byte[] source = GenerateDoc(scale);
        const int ops = 5;
        long ns = 0;
        long before = GC.GetTotalAllocatedBytes(precise: true);
        for (int i = 0; i < ops; i++)
        {
            using var doc = TomlDocument.Parse(source, NoLimits);
            long t0 = Stopwatch.GetTimestamp();
            for (int w = 0; w < writes; w++)
            {
                doc["items"][w % 20][$"fresh_{w}"] = (long)w;   // new keys: anchored inserts
            }
            ns += Stopwatch.GetTimestamp() - t0;
        }
        long alloc = GC.GetTotalAllocatedBytes(precise: true) - before;
        return (ns * 1_000_000_000L / Stopwatch.Frequency / ops / writes, alloc / ops / writes, ops);
    }

    private static (long, long, long) ScenarioInlineAppend(int scale, int writes)
    {
        byte[] source = GenerateDoc(scale);
        const int ops = 5;
        long ns = 0;
        long before = GC.GetTotalAllocatedBytes(precise: true);
        for (int i = 0; i < ops; i++)
        {
            using var doc = TomlDocument.Parse(source, NoLimits);
            long t0 = Stopwatch.GetTimestamp();
            for (int w = 0; w < writes; w++)
            {
                doc["root_inline"][$"m_{w}"] = (long)w;   // member appends inside the braces
            }
            ns += Stopwatch.GetTimestamp() - t0;
        }
        long alloc = GC.GetTotalAllocatedBytes(precise: true) - before;
        return (ns * 1_000_000_000L / Stopwatch.Frequency / ops / writes, alloc / ops / writes, ops);
    }

    private static (long, long, long) ScenarioSetInlineTable(int scale, int writes)
    {
        byte[] source = GenerateDoc(scale);
        const int ops = 5;
        long ns = 0;
        long before = GC.GetTotalAllocatedBytes(precise: true);
        for (int i = 0; i < ops; i++)
        {
            using var doc = TomlDocument.Parse(source, NoLimits);
            long t0 = Stopwatch.GetTimestamp();
            for (int w = 0; w < writes; w++)
            {
                doc["root_inline"].SetInlineTable(new Dictionary<string, object?>
                {
                    ["a"] = w,
                    ["b"] = $"s{w}",
                });
            }
            ns += Stopwatch.GetTimestamp() - t0;
        }
        long alloc = GC.GetTotalAllocatedBytes(precise: true) - before;
        return (ns * 1_000_000_000L / Stopwatch.Frequency / ops / writes, alloc / ops / writes, ops);
    }
#endif

    private static (long, long, long) ScenarioPendingFlush(int scale, int keys)
    {
        byte[] source = GenerateDoc(scale);
        const int ops = 20;
        long ns = 0;
        long before = GC.GetTotalAllocatedBytes(precise: true);
        for (int i = 0; i < ops; i++)
        {
            using var doc = TomlDocument.Parse(source, NoLimits);
            var element = doc["items"].AppendTable();
            for (int k = 0; k < keys; k++)
            {
                element[$"k{k}"] = k;
            }
            long t0 = Stopwatch.GetTimestamp();
            int count = doc["items"][^1].Count;   // triggers the flush
            ns += Stopwatch.GetTimestamp() - t0;
            if (count != keys) throw new InvalidOperationException("flush lost keys");
        }
        long alloc = GC.GetTotalAllocatedBytes(precise: true) - before;
        return (ns * 1_000_000_000L / Stopwatch.Frequency / ops, alloc / ops, ops);
    }

    private static (long, long, long) ScenarioConcurrentWrites(int scale, int threads, int writesPerThread)
    {
        byte[] source = GenerateDoc(scale);
        const int ops = 3;
        long ns = 0;
        long before = GC.GetTotalAllocatedBytes(precise: true);
        for (int i = 0; i < ops; i++)
        {
            using var doc = TomlDocument.Parse(source, NoLimits);
            long t0 = Stopwatch.GetTimestamp();
            Parallel.For(0, threads, t =>
            {
                for (int w = 0; w < writesPerThread; w++)
                {
                    doc[$"t{t}"][$"w{w}"] = w;
                }
            });
            ns += Stopwatch.GetTimestamp() - t0;
            int expected = threads * writesPerThread;
            int seen = 0;
            for (int t = 0; t < threads; t++)
            {
                for (int w = 0; w < writesPerThread; w++)
                {
                    if (doc[$"t{t}"].ContainsKey($"w{w}")) seen++;
                }
            }
            if (seen != expected)
                throw new InvalidOperationException($"concurrent writes lost: expected {expected}, observed {seen}");
        }
        long alloc = GC.GetTotalAllocatedBytes(precise: true) - before;
        return (ns * 1_000_000_000L / Stopwatch.Frequency / ops / (threads * writesPerThread), alloc / ops, ops);
    }

    /// <summary>
    /// Atomic saves of a parsed document to one temp file. A parsed document has no file
    /// baseline, so a single seed save with ConflictPolicy.Overwrite (outside the timed
    /// loop) creates the file and records the baseline; every measured save then runs the
    /// full default FailIfChanged chain: baseline stat, the target streamed back through
    /// SHA-256, unique temp file + flush-to-disk + File.Replace, and the baseline update
    /// (fresh stat + content hash) — the streaming SHA-256 cost the scenario exists to expose.
    /// </summary>
    private static (long, long, long) ScenarioSaveAtomic(int scale, int saves)
    {
        byte[] source = GenerateDoc(scale);
        string path = Path.Combine(Path.GetTempPath(), "tomlite-probe-" + Path.GetRandomFileName() + ".toml");
        try
        {
            using var doc = TomlDocument.Parse(source, NoLimits);
            doc.SaveAtomic(path, new TomlSaveOptions { ConflictPolicy = TomlConflictPolicy.Overwrite });

            long before = GC.GetTotalAllocatedBytes(precise: true);
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < saves; i++)
            {
                doc.SaveAtomic(path);
            }
            sw.Stop();
            long alloc = GC.GetTotalAllocatedBytes(precise: true) - before;
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(source))
            {
                throw new InvalidOperationException("atomic save did not write the source bytes");
            }
            return (sw.Elapsed.Ticks * 100L / saves, alloc / saves, saves);
        }
        finally
        {
            try { File.Delete(path); } catch { /* best-effort; the run proves cleanup */ }
        }
    }

    /// <summary>
    /// Parses the document with a UTF-8 BOM prefix (built once outside the timed loop);
    /// each op is just Parse + Dispose, isolating the parser's BOM-tolerant leading-trivia
    /// path against the plain <c>parse</c> scenario at the same scale.
    /// </summary>
    private static (long, long, long) ScenarioParseBom(int scale)
    {
        byte[] source = GenerateDoc(scale);
        byte[] bomSource = new byte[source.Length + 3];
        Encoding.UTF8.GetPreamble().CopyTo(bomSource, 0);
        source.CopyTo(bomSource, 3);

        const int ops = 30;
        long before = GC.GetTotalAllocatedBytes(precise: true);
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < ops; i++)
        {
            using var doc = TomlDocument.Parse(bomSource, NoLimits);
            if (!doc.ContainsKey("root_text")) throw new InvalidOperationException("BOM parse lost the first key");
        }
        sw.Stop();
        return (sw.Elapsed.Ticks * 100L / ops, (GC.GetTotalAllocatedBytes(precise: true) - before) / ops, ops);
    }

    /// <summary>
    /// Parses the document with CRLF line endings (the generator emits LF only, so the
    /// CR bytes are spliced in once outside the timed loop); each op is Parse + Dispose
    /// through the parser's CRLF-tolerant newline handling.
    /// </summary>
    private static (long, long, long) ScenarioParseCrlf(int scale)
    {
        byte[] source = GenerateDoc(scale);
        int newlines = 0;
        foreach (byte b in source)
        {
            if (b == (byte)'\n') newlines++;
        }
        byte[] crlfSource = new byte[source.Length + newlines];
        int written = 0;
        foreach (byte b in source)
        {
            if (b == (byte)'\n') crlfSource[written++] = (byte)'\r';
            crlfSource[written++] = b;
        }

        const int ops = 30;
        long before = GC.GetTotalAllocatedBytes(precise: true);
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < ops; i++)
        {
            using var doc = TomlDocument.Parse(crlfSource, NoLimits);
            if (!doc.ContainsKey("root_text")) throw new InvalidOperationException("CRLF parse lost the first key");
        }
        sw.Stop();
        return (sw.Elapsed.Ticks * 100L / ops, (GC.GetTotalAllocatedBytes(precise: true) - before) / ops, ops);
    }

    /// <summary>
    /// Ten <see cref="TomlDocument.Load"/> passes over a temp file written once: each op is
    /// the full open chain (stat before the read, ReadAllBytes, parse, SHA-256 baseline
    /// attach) plus Dispose.
    /// </summary>
    private static (long, long, long) ScenarioLoadDisk(int scale, int loads)
    {
        byte[] source = GenerateDoc(scale);
        string path = Path.Combine(Path.GetTempPath(), "tomlite-probe-" + Path.GetRandomFileName() + ".toml");
        try
        {
            File.WriteAllBytes(path, source);

            long before = GC.GetTotalAllocatedBytes(precise: true);
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < loads; i++)
            {
                using var doc = TomlDocument.Load(path, NoLimits);
                if (!doc.ContainsKey("root_text")) throw new InvalidOperationException("load lost the first key");
            }
            sw.Stop();
            return (sw.Elapsed.Ticks * 100L / loads, (GC.GetTotalAllocatedBytes(precise: true) - before) / loads, loads);
        }
        finally
        {
            try { File.Delete(path); } catch { /* best-effort; the run proves cleanup */ }
        }
    }

    // ------------------------------------------------------------------
    // Correctness helpers
    // ------------------------------------------------------------------

    private static void ApplyAllEdits(TomlDocument doc)
    {
        // Plain-table replace/insert/remove via one transaction...
        doc.Edit(tx =>
        {
            tx.Upsert(new[] { "sec1", "key1" }, 42L);          // replace existing
            tx.Upsert(new[] { "sec1", "added" }, "v");          // insert new
            tx.Remove(new[] { "sec2", "key0" });                // remove existing
        });

        // ...indexer writes (auto-create)...
        doc["added_root"] = true;
        doc["sec3"]["nested"]["leaf"] = 1.5;

        // ...array-of-tables replace (both), insert (new capability)...
        doc["items"][0]["name"] = "renamed";
#if !BASELINE_BUILD
        doc["items"][0]["extra"] = 7L;
        doc["items"][^1]["extra"] = 8L;
#endif

#if !BASELINE_BUILD
        // ...inline-table whole replacement, then a member append on the replaced value...
        doc["root_inline"].SetInlineTable(new Dictionary<string, object?> { ["a"] = 1, ["b"] = "s", ["c"] = true });
        doc["root_inline"]["inlined"] = 3L;
#endif
    }

    private static int VerifyAfterEdits(TomlDocument doc, int scale)
    {
        int failures = 0;
        void Check(bool ok, string what)
        {
            if (!ok) Report(ref failures, $"{what} @ {scale}");
        }

        Check(doc.Get<long>("sec1", "key1") == 42L, "replace value");
        Check(doc.Get<string>("sec1", "added") == "v", "insert value");
        Check(!doc.ContainsKey("sec2", "key0"), "removed key");
        Check(doc.Get<bool>("added_root"), "auto-created root key");
        Check(Math.Abs(doc.Get<double>("sec3", "nested", "leaf") - 1.5) < 1e-9, "auto-created nested key");
        Check(doc["items"][0]["name"].Get<string>() == "renamed", "AoT replace");
#if !BASELINE_BUILD
        Check(doc["items"][0]["extra"].Get<long>() == 7L, "AoT insert first");
        Check(doc["items"][^1]["extra"].Get<long>() == 8L, "AoT insert last");
#endif
#if !BASELINE_BUILD
        Check(doc.Get<long>("root_inline", "inlined") == 3L, "inline member append");
        Check(doc.Get<bool>("root_inline", "c"), "inline whole replace");
#endif
        return failures;
    }

    private static int CountCommentLines(byte[] bytes)
    {
        int count = 0;
        bool inComment = false;
        foreach (byte b in bytes)
        {
            if (b == (byte)'\n') inComment = false;
            else if (b == (byte)'#' && !inComment) { count++; inComment = true; }
        }
        return count;
    }

    private static void Report(ref int failures, string message)
    {
        failures++;
        Console.Error.WriteLine($"  FAILURE: {message}");
    }

    private static string FmtSize(int bytes)
        => bytes >= 1024 * 1024 ? $"{bytes / (1024 * 1024)}MB" : bytes >= 1024 ? $"{bytes / 1024}KB" : $"{bytes}B";

    // ------------------------------------------------------------------
    // Deterministic document generator
    // ------------------------------------------------------------------

    /// <summary>
    /// Builds a deterministic TOML document of roughly <paramref name="targetBytes"/> bytes:
    /// root keys, numbered [secN] tables (10 keys each: scalars, an array, an inline table,
    /// dotted keys, comments) and 20 [[items]] elements. Byte-identical across runs.
    /// </summary>
    public static byte[] GenerateDoc(int targetBytes)
    {
        var sb = new StringBuilder(targetBytes + 4096);
        sb.Append("# generated probe document\n");
        sb.Append("root_value = 1\nroot_text = \"hello\"\n\n");
        sb.Append("root_inline = { a = 1, b = \"s\" }\n\n");

        int section = 0;
        int bytes = Encoding.UTF8.GetByteCount(sb.ToString());
        while (bytes < targetBytes)
        {
            string chunk = $"[sec{section}]\n" +
                           "# section comment\n" +
                           string.Join("", Enumerable.Range(0, 10).Select(k => $"key{k} = {1000 + k}\n")) +
                           "values = [1, 2, 3, 4, 5]\n" +
                           $"config = {{ enabled = true, mode = \"m{section}\" }}\n" +
                           "nested.flag = true\n" +
                           $"nested.level = {section}\n" +
                           $"label = \"section {section} trailing\" # trailing\n\n";
            sb.Append(chunk);
            bytes += Encoding.UTF8.GetByteCount(chunk);
            section++;
        }

        for (int item = 0; item < 20; item++)
        {
            sb.Append($"[[items]]\nname = \"item-{item}\"\nweight = {item}\n");
        }

        return Encoding.UTF8.GetBytes(sb.ToString());
    }
}
