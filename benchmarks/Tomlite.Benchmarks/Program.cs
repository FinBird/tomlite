using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Running;

namespace Tomlite.Benchmarks;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] is "--count-loc")
        {
            return CodeLineCounter.Run(args.Length > 1 ? args[1] : null);
        }

        if (args.Length > 0 && args[0] is "--retained-probe" or "--probe")
        {
            int documents = 32;
            if (args.Length > 3 || (args.Length >= 2 && (!int.TryParse(args[1], out documents) || documents <= 0))
                || (args.Length == 3 && args[2] != "name-cache"))
            {
                Console.Error.WriteLine("Usage: --retained-probe [positive document count] [name-cache]");
                return 2;
            }
            RetainedMemoryProbe.Run(documents, nameCache: args.Length == 3);
            return 0;
        }

        if (args.Length > 0 && args[0] is "--endurance")
        {
            return EnduranceProbe.Run(args.AsSpan(1));
        }

        if (args.Length > 0 && args[0] is "--compare-corpus")
        {
            return ExternalCorpusProbe.Run(args.AsSpan(1));
        }

        // Supply the default through the CLI so --job can actually select another job.
        bool hasJob = args.Any(a => a is "--job" or "-j"
            || a.StartsWith("--job=", StringComparison.Ordinal) || a.StartsWith("-j=", StringComparison.Ordinal));
        var summaries = BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly)
            .Run(hasJob ? args : ["--job", "short", .. args],
                DefaultConfig.Instance.WithArtifactsPath(Path.Combine("artifacts", "benchmarks",
                    $"bdn-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}")));
        return summaries.Any(summary => summary.HasCriticalValidationErrors
            || summary.Reports.Any(report => !report.Success || report.ResultStatistics is null)) ? 1 : 0;
    }
}
