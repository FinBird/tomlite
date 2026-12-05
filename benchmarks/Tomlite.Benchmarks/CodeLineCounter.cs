namespace Tomlite.Benchmarks;

internal static class CodeLineCounter
{
    private static readonly (string Label, string Category, string RelativePath)[] TomliteGroups =
    [
        ("src/Tomlite", "Core", Path.Combine("src", "Tomlite")),
        ("src/Tomlite.Generator", "Peripheral", Path.Combine("src", "Tomlite.Generator")),
        ("tests", "Tests", "tests"),
        ("examples", "Peripheral", "examples"),
        ("benchmarks", "Peripheral", "benchmarks"),
    ];

    public static int Run(string? targetDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(targetDirectory))
        {
            string fullTarget = Path.GetFullPath(targetDirectory);
            if (!Directory.Exists(fullTarget))
            {
                Console.Error.WriteLine($"Directory not found: {fullTarget}");
                return 1;
            }

            RunExternal(fullTarget);
            return 0;
        }

        string? repoRoot = FindRepoRoot();
        if (repoRoot is null)
        {
            Console.Error.WriteLine("Could not locate repository root (tomlite.slnx).");
            return 1;
        }

        RunTomlite(repoRoot);
        return 0;
    }

    private static void RunTomlite(string repoRoot)
    {
        Console.WriteLine($"Source Line Count ({repoRoot})");
        Console.WriteLine();
        Console.WriteLine("| Area | Category | Files | Total Lines | Non-Empty | Code Lines |");
        Console.WriteLine("|---|---|---:|---:|---:|---:|");

        int totalFiles = 0;
        int totalLines = 0;
        int totalNonEmpty = 0;
        int totalCode = 0;
        int coreCode = 0;
        int testsCode = 0;
        int peripheralCode = 0;

        foreach (var (label, category, relPath) in TomliteGroups)
        {
            var counts = CountDirectory(Path.Combine(repoRoot, relPath));
            totalFiles += counts.Files;
            totalLines += counts.TotalLines;
            totalNonEmpty += counts.NonEmptyLines;
            totalCode += counts.CodeLines;

            switch (category)
            {
                case "Core":
                    coreCode += counts.CodeLines;
                    break;
                case "Tests":
                    testsCode += counts.CodeLines;
                    break;
                default:
                    peripheralCode += counts.CodeLines;
                    break;
            }

            Console.WriteLine(
                $"| `{label}` | {category} | {counts.Files:N0} | {counts.TotalLines:N0} | {counts.NonEmptyLines:N0} | {counts.CodeLines:N0} |");
        }

        Console.WriteLine(
            $"| **Total** | **All** | **{totalFiles:N0}** | **{totalLines:N0}** | **{totalNonEmpty:N0}** | **{totalCode:N0}** |");
        Console.WriteLine();
        Console.WriteLine($"Summary (Code Lines): Core={coreCode:N0} | Tests={testsCode:N0} | Peripheral/Tooling={peripheralCode:N0} | Total={totalCode:N0}");
    }

    private static void RunExternal(string rootDir)
    {
        var buckets = new Dictionary<string, (int Files, int TotalLines, int NonEmptyLines, int CodeLines)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (string file in EnumerateCsFiles(rootDir))
        {
            string bucket = FindProjectBucket(rootDir, Path.GetDirectoryName(file)!);
            var fileCounts = CountSingleFile(file);

            buckets.TryGetValue(bucket, out var existing);
            buckets[bucket] = (
                existing.Files + 1,
                existing.TotalLines + fileCounts.TotalLines,
                existing.NonEmptyLines + fileCounts.NonEmptyLines,
                existing.CodeLines + fileCounts.CodeLines);
        }

        Console.WriteLine($"Source Line Count ({rootDir})");
        Console.WriteLine();
        Console.WriteLine("| Project / Directory | Files | Total Lines | Non-Empty | Code Lines |");
        Console.WriteLine("|---|---:|---:|---:|---:|");

        int totalFiles = 0;
        int totalLines = 0;
        int totalNonEmpty = 0;
        int totalCode = 0;

        foreach (var entry in buckets.OrderBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            var c = entry.Value;
            totalFiles += c.Files;
            totalLines += c.TotalLines;
            totalNonEmpty += c.NonEmptyLines;
            totalCode += c.CodeLines;

            Console.WriteLine(
                $"| `{entry.Key}` | {c.Files:N0} | {c.TotalLines:N0} | {c.NonEmptyLines:N0} | {c.CodeLines:N0} |");
        }

        Console.WriteLine(
            $"| **Total** | **{totalFiles:N0}** | **{totalLines:N0}** | **{totalNonEmpty:N0}** | **{totalCode:N0}** |");
    }

    private static string FindProjectBucket(string rootDir, string startDir)
    {
        var dir = new DirectoryInfo(startDir);
        string fullRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        while (dir is not null)
        {
            if (Directory.EnumerateFiles(dir.FullName, "*.csproj", SearchOption.TopDirectoryOnly).Any())
            {
                string rel = Path.GetRelativePath(fullRoot, dir.FullName).Replace('\\', '/');
                return rel == "." ? "(root)" : rel;
            }

            if (string.Equals(
                    dir.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    fullRoot,
                    StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            dir = dir.Parent;
        }

        string fallback = Path.GetRelativePath(fullRoot, startDir).Replace('\\', '/');
        int slash = fallback.IndexOf('/');
        return slash > 0 ? fallback[..slash] : (fallback == "." ? "(root)" : fallback);
    }

    private static string? FindRepoRoot()
    {
        foreach (string seed in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(seed);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "tomlite.slnx")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
        }
        return null;
    }

    private static (int Files, int TotalLines, int NonEmptyLines, int CodeLines) CountDirectory(string rootDir)
    {
        if (!Directory.Exists(rootDir))
        {
            return (0, 0, 0, 0);
        }

        int files = 0;
        int total = 0;
        int nonEmpty = 0;
        int code = 0;

        foreach (string file in EnumerateCsFiles(rootDir))
        {
            files++;
            var c = CountSingleFile(file);
            total += c.TotalLines;
            nonEmpty += c.NonEmptyLines;
            code += c.CodeLines;
        }

        return (files, total, nonEmpty, code);
    }

    private static (int TotalLines, int NonEmptyLines, int CodeLines) CountSingleFile(string file)
    {
        int total = 0;
        int nonEmpty = 0;
        int code = 0;

        foreach (string rawLine in File.ReadLines(file))
        {
            total++;
            ReadOnlySpan<char> trimmed = rawLine.AsSpan().Trim();
            if (trimmed.IsEmpty)
            {
                continue;
            }

            nonEmpty++;
            if (trimmed.StartsWith("//") || trimmed.StartsWith("/*") || trimmed.StartsWith('*') || trimmed.StartsWith("*/"))
            {
                continue;
            }

            code++;
        }

        return (total, nonEmpty, code);
    }

    private static IEnumerable<string> EnumerateCsFiles(string dir)
    {
        var stack = new Stack<string>();
        stack.Push(dir);

        while (stack.Count > 0)
        {
            string current = stack.Pop();
            foreach (string file in Directory.EnumerateFiles(current, "*.cs"))
            {
                yield return file;
            }

            foreach (string subDir in Directory.EnumerateDirectories(current))
            {
                string name = Path.GetFileName(subDir);
                if (name.Equals("bin", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("obj", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("artifacts", StringComparison.OrdinalIgnoreCase)
                    || name.Equals(".git", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("packages", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("TestResults", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("node_modules", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                stack.Push(subDir);
            }
        }
    }
}
