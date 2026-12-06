namespace Tomlite.Benchmarks;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] is "--compare-corpus")
        {
            return ExternalCorpusProbe.Run(args.AsSpan(1));
        }

        return ExternalCorpusProbe.Run(args);
    }
}
