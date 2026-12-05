using System.Diagnostics;
using System.Globalization;

namespace Tomlite.Fuzz;

public static class Program
{
    public static int Main(string[] args)
    {
#if ENABLE_SHARPFUZZ
        if (args.Length == 1 && args[0] == "--instrument")
        {
            string assembly = Path.Combine(AppContext.BaseDirectory, "Tomlite.dll");
            int count = SharpFuzz.Fuzzer.Instrument(assembly, static _ => true, SharpFuzz.Options.Value).Count();
            Console.WriteLine($"Instrumented {count} Tomlite types in {assembly}");
            return count > 0 ? 0 : 1;
        }

        if (args.Length == 1 && args[0] == "--libfuzzer")
        {
            SharpFuzz.Fuzzer.LibFuzzer.Run(static input => { Harness.Run(input); });
            return 0;
        }

        if (args.Length == 1 && args[0] == "--sharpfuzz")
        {
            SharpFuzz.Fuzzer.Run(static stream => { CheckInput(stream); });
            return 0;
        }
#endif

        if (args.Length == 2 && args[0] == "--check-input")
        {
            using var stream = File.OpenRead(args[1]);
            Console.WriteLine(CheckInput(stream) ? "accepted; checks passed" : "rejected by parser");
            return 0;
        }

        if (args.Length is 0 || args[0] is "--help" or "-h")
        {
            Console.WriteLine("""
                tomlite fuzzer
                  --selftest [iterations] [seed] [--corpus <dir>]
                      Deterministic mutation fuzzing: Preserve byte equality and
                      semantic round trips and fixed points for Canonical / Format.
                      Runs on Windows; reports and saves the first failing input.
                  --perf [reps]
                      Mode x scale performance probe (1KB/100KB/1MB parse+renders,
                      query/edit/render/append/concurrent scenarios), ns/op + alloc/op.
                  --modes
                      Mode x scale correctness matrix: every scenario asserts semantics,
                      Format idempotency, comment preservation and round-trip oracles.
                  --gentest [rounds] [seed]
                      Grammar-aware random compatibility (32 rounds by default): 8 feature
                      styles x 4 scales, with public-API edits and render checks at each step.
                  --check-input <file>
                      Check one input through the same parse and render oracles.
                  --instrument, --libfuzzer, --sharpfuzz
                      Build with -p:EnableSharpFuzz=true and publish to a disposable
                      directory. --instrument instruments the adjacent Tomlite.dll;
                      --libfuzzer uses the native libfuzzer-dotnet driver (also on Windows).
                      --sharpfuzz is the AFL stream entry (Linux/macOS).
                """);
            return 0;
        }

        if (args[0] == "--selftest")
        {
            return RunSelfTest(args);
        }

        if (args[0] == "--perf")
        {
            return Probe.RunPerf(args);
        }

        if (args[0] == "--modes")
        {
            return Probe.RunModes();
        }

#if !BASELINE_BUILD
        if (args[0] == "--gentest")
        {
            return RunGenTest(args);
        }
#endif

        Console.Error.WriteLine($"Unknown argument: {args[0]} (see --help)");
        return 2;
    }

#if !BASELINE_BUILD
    private static int RunGenTest(string[] args)
    {
        int combinations = GenTest.AllStyles.Length * GenTest.Scales.Length;
        if (!TryGetInt(args, 1, combinations, out int rounds) || rounds <= 0
            || !TryGetInt(args, 2, 0x9E37, out int seed) || args.Length > 3)
        {
            Console.Error.WriteLine("Usage: --gentest [positive rounds] [seed]");
            return 2;
        }

        var random = new Random(seed);
        var sw = Stopwatch.StartNew();
        var covered = new HashSet<(GenTest.DocStyle Style, int Bytes)>();
        for (int round = 0; round < rounds; round++)
        {
            var style = GenTest.AllStyles[round % GenTest.AllStyles.Length];
            var (targetBytes, ops) = GenTest.Scales[(round / GenTest.AllStyles.Length) % GenTest.Scales.Length];
            int roundSeed = random.Next();
            var roundRandom = new Random(roundSeed);
            string? source = null;
            try
            {
                source = GenDoc.Generate(roundRandom, style, targetBytes);
                GenTest.RunEdits(source, roundRandom, ops);
                covered.Add((style, targetBytes));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"GENTEST FAILURE at round {round + 1} ({style}, ~{targetBytes}B, round seed {roundSeed}): {ex}");
                if (source is not null)
                {
                    string path = $"tomlite-gentest-failure-{Guid.NewGuid():N}.toml";
                    File.WriteAllText(path, source);
                    Console.Error.WriteLine($"Round input saved to {Path.GetFullPath(path)}");
                }
                Console.Error.WriteLine($"Replay: --gentest {round + 1} {seed}");
                return 1;
            }
        }

        Console.WriteLine($"gentest: {rounds}/{rounds} rounds clean, {covered.Count}/{combinations} style/scale combinations ({sw.Elapsed.TotalSeconds:F1}s, seed {seed})");
        return 0;
    }
#endif

    private static int RunSelfTest(string[] args)
    {
        int corpusFlag = Array.IndexOf(args, "--corpus");
        if (corpusFlag >= 0 && (corpusFlag != args.Length - 2 || !Directory.Exists(args[^1])))
        {
            Console.Error.WriteLine("--corpus requires an existing directory as the last argument.");
            return 2;
        }

        string? corpusDir = corpusFlag >= 0 ? args[^1] : null;
        ReadOnlySpan<string> positional = corpusFlag >= 0 ? args.AsSpan(0, corpusFlag) : args;
        if (!TryGetInt(positional, 1, 10_000, out int iterations) || iterations <= 0
            || !TryGetInt(positional, 2, 0x5EED, out int seed) || positional.Length > 3)
        {
            Console.Error.WriteLine("Usage: --selftest [positive iterations] [seed] [--corpus <dir>]");
            return 2;
        }

        var random = new Random(seed);
        List<byte[]> seeds = Mutator.LoadCorpus(corpusDir);
        Console.WriteLine($"selftest: {iterations} iterations, seed {seed}, {seeds.Count} seed(s)");

        var sw = Stopwatch.StartNew();
        int accepted = 0;
        for (int i = 0; i < iterations; i++)
        {
            byte[] input = Mutator.Mutate(random, seeds);
            try
            {
                if (Harness.Run(input)) accepted++;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"SELFTEST FAILURE at iteration {i + 1} (seed {seed}): {ex}");
                string path = $"tomlite-fuzz-failure-{Guid.NewGuid():N}.toml";
                File.WriteAllBytes(path, input);
                Console.Error.WriteLine($"Input saved to {Path.GetFullPath(path)}");
                return 1;
            }
        }

        Console.WriteLine($"selftest: {iterations}/{iterations} inputs clean ({accepted} accepted), {sw.Elapsed.TotalSeconds:F1}s");
        return 0;
    }

    private static bool CheckInput(Stream stream)
    {
        var input = new byte[Harness.MaxInputLength];
        int length = stream.ReadAtLeast(input, input.Length, throwOnEndOfStream: false);
        return Harness.Run(input.AsSpan(0, length));
    }

    private static bool TryGetInt(ReadOnlySpan<string> args, int index, int defaultValue, out int value)
    {
        value = defaultValue;
        return index >= args.Length || int.TryParse(args[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }
}
