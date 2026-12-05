using System.Text;

namespace Tomlite.Fuzz;

/// <summary>
/// Checks byte preservation, render semantics and fixed points for accepted TOML inputs.
/// </summary>
public static class Harness
{
    /// <summary>Upper bound for fuzz inputs; keeps iterations fast and failures minimal.</summary>
    public const int MaxInputLength = 64 * 1024;

    internal static readonly TomlParseOptions ParseOptions = new() { MaxFileSize = -1 };
    internal static readonly TomlParseOptions ParseOptionsV1_0 = new() { MaxFileSize = -1, Version = TomlVersion.V1_0 };

    /// <summary>Thrown on oracle violations; the driver saves the failing input.</summary>
    public sealed class FuzzFailure(string message, Exception? inner = null) : Exception(message, inner);

    /// <summary>Returns false for rejected input. Failures after a successful parse propagate.</summary>
    public static bool Run(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxInputLength)
        {
            data = data[..MaxInputLength];
        }

        TomlDocument doc;
        try
        {
            doc = TomlDocument.Parse(data, ParseOptions);
        }
        catch (TomlSyntaxException)
        {
            return false;
        }
        catch (TomlResourceLimitException)
        {
            return false;
        }

        using (doc)
        {
            CheckPreserve(doc, data, "accepted input");
            CheckRenders(doc, "accepted input");
        }
        return true;
    }

    internal static void CheckPreserve(TomlDocument doc, ReadOnlySpan<byte> source, string context)
    {
        if (!doc.ToUtf8Bytes(TomlWriteMode.Preserve).AsSpan().SequenceEqual(source))
        {
            throw new FuzzFailure($"{context}: Preserve changed the input bytes.");
        }
    }

    internal static void CheckRenders(TomlDocument doc, string context)
    {
        string before = Dump(doc.Root);
        CheckRender(doc, before, TomlWriteMode.Canonical, context);
#if !BASELINE_BUILD
        CheckRender(doc, before, TomlWriteMode.Format, context);
#endif
    }

    private static void CheckRender(TomlDocument doc, string before, TomlWriteMode mode, string context)
    {
        byte[] output = doc.ToUtf8Bytes(mode);
        TomlDocument reparsed;
        try
        {
            reparsed = TomlDocument.Parse(output, ParseOptions);
        }
        catch (TomlException ex)
        {
            throw new FuzzFailure($"{context}: {mode} output did not reparse: {ex.Message}", ex);
        }

        using (reparsed)
        {
            if (!string.Equals(before, Dump(reparsed.Root), StringComparison.Ordinal))
            {
                throw new FuzzFailure($"{context}: {mode} changed the document structure or value lexemes.");
            }
            if (!output.AsSpan().SequenceEqual(reparsed.ToUtf8Bytes(mode)))
            {
                throw new FuzzFailure($"{context}: {mode} output is not idempotent.");
            }
        }
    }

    /// <summary>
    /// Structural signature through the public cursor API: sorted table keys, ordered array
    /// elements and raw scalar tokens. Ignores layout, not the spelling of a scalar.
    /// </summary>
    public static string Dump(Tomlite.TomlNode node)
    {
        var sb = new StringBuilder();
        Dump(node, sb, depth: 0);
        return sb.ToString();
    }

    private static void Dump(Tomlite.TomlNode node, StringBuilder sb, int depth)
    {
        if (depth > 128)
        {
            throw new FuzzFailure("Dump exceeded the nesting guard.");
        }

        switch (node.Kind)
        {
            case Tomlite.TomlKind.String:
            case Tomlite.TomlKind.Integer:
            case Tomlite.TomlKind.Float:
            case Tomlite.TomlKind.Boolean:
            case Tomlite.TomlKind.OffsetDateTime:
            case Tomlite.TomlKind.LocalDateTime:
            case Tomlite.TomlKind.LocalDate:
            case Tomlite.TomlKind.LocalTime:
                AppendLeaf(node, sb);
                return;
        }

        if (node.IsArray)
        {
            sb.Append('[');
            bool first = true;
            foreach (var element in node.Elements)
            {
                if (!first) sb.Append(',');
                first = false;
                Dump(element, sb, depth + 1);
            }
            sb.Append(']');
            return;
        }

        sb.Append('{');
        // Tables are unordered maps in TOML; the canonical emitter's documented convention
        // (own keys before nested headers) legitimately changes child enumeration order,
        // so table entries are sorted by key. Arrays keep their element order.
        var entries = new List<(string Key, string Dumped)>();
        foreach (var (key, value) in node.Entries)
        {
            var entry = new StringBuilder();
            Dump(value, entry, depth + 1);
            entries.Add((key, entry.ToString()));
        }
        entries.Sort(static (x, y) => string.CompareOrdinal(x.Key, y.Key));
        for (int i = 0; i < entries.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(Convert.ToHexString(Encoding.UTF8.GetBytes(entries[i].Key))).Append(':').Append(entries[i].Dumped);
        }
        sb.Append('}');
    }

    private static void AppendLeaf(TomlNode node, StringBuilder sb)
    {
        sb.Append((char)('a' + (byte)node.Kind)).Append(':').Append(Convert.ToHexString(node.RawUtf8));
    }
}

/// <summary>
/// Deterministic mutation engine over a seed corpus: bit flips, byte injections with
/// TOML-significant bytes (escape introducers, brace/bracket/comma/comment, invalid UTF-8
/// continuations, lone surrogates), chunk splice/duplicate/delete/truncate.
/// </summary>
public static class Mutator
{
    private static readonly byte[] Interesting =
    [
        (byte)'"', (byte)'\'', (byte)'\\', (byte)'#', (byte)'=', (byte)',', (byte)'.',
        (byte)'{', (byte)'}', (byte)'[', (byte)']', (byte)'\n', (byte)'\r', (byte)'\t', (byte)' ',
        (byte)'x', (byte)'e', (byte)'u', (byte)'U', (byte)'0', (byte)'F', (byte)'f',
        0x7F, 0x80, 0xC3, 0xA9, 0xED, 0xA0, 0x80, 0xFF, 0xFE, 0x00,
    ];

    public static List<byte[]> LoadCorpus(string? corpusDir)
    {
        var seeds = new List<byte[]>(EmbeddedSeeds);
        if (corpusDir is not null)
        {
            foreach (string file in Directory.EnumerateFiles(corpusDir, "*.toml", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                if (new FileInfo(file).Length <= Harness.MaxInputLength)
                {
                    seeds.Add(File.ReadAllBytes(file));
                }
            }
        }
        return seeds;
    }

    public static byte[] Mutate(Random random, IReadOnlyList<byte[]> seeds)
    {
        byte[] seed = seeds[random.Next(seeds.Count)];
        byte[] data = (byte[])seed.Clone();

        int ops = 1 + random.Next(4);
        for (int op = 0; op < ops && data.Length > 0; op++)
        {
            switch (random.Next(8))
            {
                case 0: // bit flip
                    int flipIndex = random.Next(data.Length);
                    data[flipIndex] ^= (byte)(1 << random.Next(8));
                    break;

                case 1: // interesting byte replace
                    data[random.Next(data.Length)] = Interesting[random.Next(Interesting.Length)];
                    break;

                case 2: // random byte replace
                    data[random.Next(data.Length)] = (byte)random.Next(256);
                    break;

                case 3: // insert run of interesting bytes
                    data = Insert(data, random, runLength: 1 + random.Next(6));
                    break;

                case 4: // delete chunk
                    int delStart = random.Next(data.Length);
                    int delLength = Math.Min(1 + random.Next(32), data.Length - delStart);
                    data = data[..delStart].Concat(data[(delStart + delLength)..]).ToArray();
                    break;

                case 5: // duplicate chunk
                    int dupStart = random.Next(data.Length);
                    int dupLength = Math.Min(1 + random.Next(64), data.Length - dupStart);
                    byte[] chunk = data[dupStart..(dupStart + dupLength)];
                    data = data[..dupStart].Concat(chunk).Concat(chunk).Concat(data[dupStart..]).ToArray();
                    break;

                case 6: // splice two seeds
                    byte[] other = seeds[random.Next(seeds.Count)];
                    int cut = random.Next(data.Length);
                    int take = random.Next(Math.Min(other.Length, Harness.MaxInputLength / 2) + 1);
                    data = data[..cut].Concat(other[..take]).ToArray();
                    break;

                default: // truncate
                    data = data[..(1 + random.Next(data.Length))];
                    break;
            }

            if (data.Length > Harness.MaxInputLength)
            {
                data = data[..Harness.MaxInputLength];
            }
        }

        return data;
    }

    private static byte[] Insert(byte[] data, Random random, int runLength)
    {
        int at = random.Next(data.Length + 1);
        var insert = new byte[runLength];
        for (int i = 0; i < runLength; i++)
        {
            insert[i] = Interesting[random.Next(Interesting.Length)];
        }
        return data[..at].Concat(insert).Concat(data[at..]).ToArray();
    }

    /// <summary>
    /// Embedded seeds focusing on the parser's risk surfaces: escape decoding
    /// (<c>\xHH</c>, <c>\e</c>, <c>\u</c> surrogates), multi-line strings, UTF-8 boundaries,
    /// numeric lexemes, containers and their 1.1 syntax.
    /// </summary>
    public static readonly byte[][] EmbeddedSeeds =
    [
        "a = 1\n"u8.ToArray(),
        "[t]\nx = \"plain\"\ny = 'literal'\n"u8.ToArray(),
        "esc = \"\\x41\\e\\t\\n\\\\\\\"\"\n"u8.ToArray(),
        "uni = \"\\u0041\\uD83D\\uDE00\\U0001F600\"\n"u8.ToArray(),
        "bad = \"\\uD83D lone high surrogate\"\n"u8.ToArray(),
        "multi = \"\"\"\nline1\nline2\t\\\n\"\"\"\n"u8.ToArray(),
        "lit = '''raw \\n literal'''\n"u8.ToArray(),
        "nums = [0x1F, 0o17, 0b1010, 1_000, -0, +1, 1.5e10, -inf, nan]\n"u8.ToArray(),
        "dt = 1979-05-27T07:32:00Z\nld = 1979-05-27\nlt = 07:32:00\nlt2 = 07:32\n"u8.ToArray(),
        "inline = { a = 1, b = \"s\", c = { d = true } }\n"u8.ToArray(),
        "ml = {\n a = 1,\n b = 2,\n}\n"u8.ToArray(),
        "[[items]]\nn = 1\n[[items]]\nn = 2\n"u8.ToArray(),
        "[a.b.c]\nd = 1\n[e]\nf.g = 2\n"u8.ToArray(),
        "\xFF\xFE broken utf8 = \"x\"\n"u8.ToArray(),
        "arr = [[1, 2], [3], []]\nmixed = [1, \"a\", [2]]\n"u8.ToArray(),
        "trailing = { a = 1, }\ntrailArr = [1, 2, ]\n"u8.ToArray(),
        "# comment\nkey = 1 # trailing\n\n# eof comment"u8.ToArray(),
        "s = \"\"\"\\e \\x7F \\u0000\"\"\"\n"u8.ToArray(),
    ];
}
