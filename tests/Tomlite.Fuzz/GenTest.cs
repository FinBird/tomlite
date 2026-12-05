using System.Globalization;
using System.Text;

#if !BASELINE_BUILD

namespace Tomlite.Fuzz;

/// <summary>
/// Grammar-aware random compatibility testing: generates VALID TOML documents in several
/// feature styles (escape-heavy, unicode-heavy, dotted-heavy, AoT-heavy, ...), then applies
/// sequences of RANDOM EDITS through the public API, verifying after every step that
/// <list type="bullet">
/// <item>the edit is observable (read-back of the written value),</item>
/// <item>Canonical and Format re-renders parse and keep the semantics (structural dump),</item>
/// <item>Format output is idempotent,</item>
/// <item>the random document also behaves consistently under a TOML 1.0 parse gate.</item>
/// </list>
/// The generator is required to emit valid TOML: a parse failure is a generator bug.
/// </summary>
public static class GenTest
{
    public enum DocStyle
    {
        Balanced,
        CommentsHeavy,
        DottedHeavy,
        AotHeavy,
        InlineHeavy,
        EscapeHeavy,
        UnicodeHeavy,
        NestedArrays,
    }

    public static readonly DocStyle[] AllStyles =
    [
        DocStyle.Balanced, DocStyle.CommentsHeavy, DocStyle.DottedHeavy, DocStyle.AotHeavy,
        DocStyle.InlineHeavy, DocStyle.EscapeHeavy, DocStyle.UnicodeHeavy, DocStyle.NestedArrays,
    ];

    /// <summary>Scale ladder: (approx bytes, edit ops per round).</summary>
    public static readonly (int Bytes, int Ops)[] Scales = [(600, 40), (4 * 1024, 16), (64 * 1024, 6), (256 * 1024, 2)];

    public static void RunRound(Random random, DocStyle style, int targetBytes, int editOps)
        => RunEdits(GenDoc.Generate(random, style, targetBytes), random, editOps);

    internal static void RunEdits(string source, Random random, int editOps)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(source);
        using var doc = TomlDocument.Parse(bytes, Harness.ParseOptions);
        Harness.CheckPreserve(doc, bytes, "generated document");
        Harness.CheckRenders(doc, "generated document");

        using var v1_0 = ParseV1_0(bytes);
        if (v1_0 is not null)
        {
            Harness.CheckPreserve(v1_0, bytes, "TOML 1.0 document");
            if (!string.Equals(Harness.Dump(doc.Root), Harness.Dump(v1_0.Root), StringComparison.Ordinal))
            {
                throw new Harness.FuzzFailure("TOML 1.0 and 1.1 parse results differ.");
            }
        }

        for (int op = 0; op < editOps; op++)
        {
            string opLog = RandomEdit.Apply(doc, random, op);
            Harness.CheckRenders(doc, $"after edit {op + 1} ({opLog})");
        }
    }

    private static TomlDocument? ParseV1_0(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return TomlDocument.Parse(bytes, Harness.ParseOptionsV1_0);
        }
        catch (TomlSyntaxException)
        {
            return null;
        }
    }
}

/// <summary>Random VALID-TOML document generator with per-style feature weighting.</summary>
public static class GenDoc
{
    private static readonly string[] CommentTexts =
    [
        "section header", "user preference", "tuned value", "legacy key", "TODO review",
        "default from installer", "see docs", "keep in sync", "generated block", "",
    ];

    public static string Generate(Random random, GenTest.DocStyle style, int targetBytes)
    {
        var g = new Gen(random, style);
        var sb = new StringBuilder(targetBytes + 4096);

        g.RootBlock(sb);
        int section = 0;
        while (sb.Length < targetBytes)
        {
            g.SectionBlock(sb, section);
            section++;
        }
        g.AotBlock(sb, "items", 1 + random.Next(3));
        return sb.ToString();
    }

    private sealed class Gen(Random random, GenTest.DocStyle style)
    {
        private readonly Random _r = random;
        private readonly GenTest.DocStyle _style = style;
        private int _keys;

        private bool Weighted(double p) => _r.NextDouble() < p;

        private double Weight(GenTest.DocStyle style) => style == _style ? 6.0 : 1.0;

        private void MaybeComment(StringBuilder sb)
        {
            // Comments are cheap; comment-heavy style multiplies their frequency.
            if (_r.NextDouble() < 0.15 * Weight(GenTest.DocStyle.CommentsHeavy))
            {
                sb.Append("# ").Append(CommentTexts[_r.Next(CommentTexts.Length)]).Append('\n');
            }
            if (_r.NextDouble() < 0.10)
            {
                sb.Append('\n');
            }
        }

        private void MaybeTrailingComment(StringBuilder sb)
        {
            if (_r.NextDouble() < 0.12 * Weight(GenTest.DocStyle.CommentsHeavy))
            {
                sb.Append("  # ").Append(CommentTexts[_r.Next(CommentTexts.Length)]);
            }
        }

        private string NextKey()
        {
            _keys++;
            // Quoted keys with separator-like content exercise segment immunity.
            if (Weighted(0.08))
            {
                return _r.Next(2) == 0 ? $"\"k{_keys}.dot\"" : $"\"k{_keys} with space\"";
            }
            return $"k{_keys}";
        }

        private string NextDottedKey(int depth)
        {
            var parts = new string[depth];
            for (int i = 0; i < depth; i++)
            {
                parts[i] = $"d{_keys++}";
            }
            return string.Join('.', parts);
        }

        private string NextString()
        {
            int kind = _r.Next(10);
            if (kind < 5)
            {
                return "\"" + BasicContent() + "\"";
            }
            if (kind < 7)
            {
                return "'" + LiteralContent() + "'"; // literal strings never contain '
            }
            if (kind < 9)
            {
                return "\"\"\"\n" + BasicContent() + "\n\"\"\"";
            }
            return "'''\n" + LiteralContent() + "\n'''";
        }

        private string BasicContent()
        {
            var sb = new StringBuilder();
            int length = _r.Next(0, 12);
            for (int i = 0; i < length; i++)
            {
                switch (_r.Next(12))
                {
                    case 0 when Weighted(0.16 * Weight(GenTest.DocStyle.EscapeHeavy)):
                        sb.Append(Escape11()); // \xHH / \e (TOML 1.1 escapes)
                        break;
                    case 1 when Weighted(0.16 * Weight(GenTest.DocStyle.EscapeHeavy)):
                        sb.Append("\\u");
                        sb.Append(ValidHex4(_r));
                        break;
                    case 2:
                        sb.Append("\\t");
                        break;
                    case 3:
                        sb.Append("\\n");
                        break;
                    case 4:
                        sb.Append("\\\"");
                        break;
                    case 5 when Weighted(0.16 * Weight(GenTest.DocStyle.UnicodeHeavy)):
                        sb.Append(UnicodeChar());
                        break;
                    default:
                        sb.Append((char)('a' + _r.Next(26)));
                        break;
                }
            }
            return sb.ToString();
        }

        private string Escape11()
            => _r.Next(2) == 0 ? "\\x" + _r.Next(256).ToString("x2") : "\\e";

        private static string ValidHex4(Random r)
        {
            // Valid scalar BMP value or a (high, low) surrogate pair packed as two escapes.
            int v = r.Next(0x10000);
            if (v is >= 0xD800 and <= 0xDFFF)
            {
                v = 0x4E2D; // snap to a safe BMP codepoint
            }
            return v.ToString("x4");
        }

        private string UnicodeChar()
        {
            int v = _r.Next(4) switch
            {
                0 => 'A' + _r.Next(26),
                1 => 0x4E00 + _r.Next(100),
                2 => 0x00E0 + _r.Next(0x60),
                _ => 0x1F600 + _r.Next(0x40),
            };
            return char.ConvertFromUtf32(v);
        }

        private string LiteralContent()
        {
            var sb = new StringBuilder();
            for (int i = _r.Next(0, 8); i > 0; i--)
            {
                sb.Append((char)('a' + _r.Next(26)));
                if (Weighted(0.16 * Weight(GenTest.DocStyle.UnicodeHeavy)))
                {
                    sb.Append(UnicodeChar());
                }
            }
            return sb.ToString();
        }

        private string NextValue(int depth)
        {
            int kind = _r.Next(20);
            return kind switch
            {
                < 4 => NextString(),
                < 7 => NextNumber(),
                7 => _r.Next(2) == 0 ? "true" : "false",
                < 10 => NextDate(),
                < 14 => NextArray(depth),
                < 17 when Weighted(0.16 * Weight(GenTest.DocStyle.NestedArrays)) => NextArray(depth),
                < 17 => NextInlineTable(depth),
                _ when Weighted(0.16 * Weight(GenTest.DocStyle.InlineHeavy)) => NextInlineTable(depth),
                _ => NextNumber(),
            };
        }

        private string NextNumber()
        {
            int kind = _r.Next(10);
            return kind switch
            {
                0 => "0x" + _r.Next(0xFFFF).ToString("x"),
                1 => "0o" + Convert.ToString(_r.Next(511), 8),
                2 => "0b" + Convert.ToString(_r.Next(0xFF), 2),
                3 => "1_0" + _r.Next(100),
                4 => $"-{_r.Next(10000)}",
                5 => $"{_r.Next(100)}.{_r.Next(100)}e{(_r.Next(-3, 4))}",
                6 => "inf",
                7 => "-nan",
                _ => _r.Next(100000).ToString(),
            };
        }

        private string NextDate()
        {
            int y = 1979 + _r.Next(40);
            int mo = 1 + _r.Next(12);
            int d = 1 + _r.Next(28);
            int h = _r.Next(24);
            int mi = _r.Next(60);
            int s = _r.Next(60);
            int kind = _r.Next(5);
            string time = Weighted(0.25) ? $"{h:00}:{mi:00}" : $"{h:00}:{mi:00}:{s:00}";
            return kind switch
            {
                0 => $"{y:0000}-{mo:00}-{d:00}",
                1 => $"{time}",
                2 => $"{y:0000}-{mo:00}-{d:00}T{time}Z",
                3 => $"{y:0000}-{mo:00}-{d:00}T{time}",
                _ => $"{y:0000}-{mo:00}-{d:00}T{time}+08:00",
            };
        }

        private string NextArray(int depth)
        {
            if (depth <= 0)
            {
                return "[1]";
            }

            var sb = new StringBuilder("[");
            int count = 1 + _r.Next(4);
            for (int i = 0; i < count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }
                sb.Append(_r.Next(3) == 0 && depth > 1 ? NextArray(depth - 1) : NextValue(depth - 1));
            }
            if (Weighted(0.25))
            {
                sb.Append(','); // TOML 1.1 trailing comma
            }
            sb.Append(']');
            return sb.ToString();
        }

        private string NextInlineTable(int depth)
        {
            if (depth <= 0)
            {
                return "{ a = 1 }";
            }

            var sb = new StringBuilder("{ ");
            int count = 1 + _r.Next(3);
            for (int i = 0; i < count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }
                sb.Append($"m{i} = ").Append(_r.Next(3) == 0 && depth > 1 ? NextInlineTable(depth - 1) : NextValue(depth - 1));
            }
            if (Weighted(0.25))
            {
                sb.Append(','); // TOML 1.1 trailing comma
            }
            sb.Append(" }");

            // Multi-line inline table (TOML 1.1): newlines between members.
            if (Weighted(0.2))
            {
                return sb.ToString().Replace(", ", ",\n  ");
            }
            return sb.ToString();
        }

        public void RootBlock(StringBuilder sb)
        {
            sb.Append("# generated random document (").Append(_style).Append(")\n");
            int count = 2 + _r.Next(3);
            for (int i = 0; i < count; i++)
            {
                sb.Append(NextKey()).Append(" = ").Append(NextValue(3));
                MaybeTrailingComment(sb);
                sb.Append('\n');
            }
            sb.Append('\n');
        }

        public void SectionBlock(StringBuilder sb, int section)
        {
            sb.Append(CultureInfo.InvariantCulture, $"[sec{section}]\n");
            bool nested = Weighted(0.08 * Weight(GenTest.DocStyle.DottedHeavy));
            if (nested) sb.Append("meta.label = \"group\"\n");
            int plain = 4 + _r.Next(6);
            for (int i = 0; i < plain; i++)
            {
                MaybeComment(sb);
                string key = Weighted(0.16 * Weight(GenTest.DocStyle.DottedHeavy))
                    ? NextDottedKey(1 + _r.Next(3))
                    : NextKey();
                sb.Append(key).Append(" = ").Append(NextValue(3));
                MaybeTrailingComment(sb);
                sb.Append('\n');
            }
            sb.Append('\n');

            if (nested)
            {
                AotBlock(sb, $"sec{section}.meta.items", 2);
            }

            // An array-of-tables block per section (AoT-heavy style adds more).
            int aotCount = (int)Math.Round(0.4 * Weight(GenTest.DocStyle.AotHeavy)) + (_r.Next(2) == 0 ? 1 : 0);
            for (int a = 0; a < aotCount; a++)
            {
                sb.Append($"[[aot{section}_{a}]]\n");
                for (int k = 3 + _r.Next(3); k > 0; k--)
                {
                    sb.Append(NextKey()).Append(" = ").Append(NextValue(2)).Append('\n');
                }
                sb.Append('\n');
            }
        }

        public void AotBlock(StringBuilder sb, string name, int elements)
        {
            for (int e = 0; e < elements; e++)
            {
                sb.Append($"[[{name}]]\nname = \"item-{e}\"\nweight = {e}\n");
                if (Weighted(0.5))
                {
                    sb.Append("flags = [true, false]\n");
                }
                sb.Append('\n');
            }
        }
    }
}

/// <summary>
/// Random public-API edit sequences. Every op verifies its own read-back; the caller runs
/// the render invariants (GenTest.CheckRenders) between ops.
/// </summary>
public static class RandomEdit
{
    public static string Apply(TomlDocument doc, Random random, int op)
    {
        try
        {
            return random.Next(12) switch
            {
                0 => OpIndexerWrite(doc, random),
                1 => OpSet(doc, random),
                2 => OpSetArray(doc, random),
                3 => OpInlineMember(doc, random),
                4 => OpSetInlineTable(doc, random),
                5 => OpRemove(doc, random),
                6 => OpTransaction(doc, random),
                7 => OpAppendTable(doc, random),
                8 => OpAotWrite(doc, random),
                9 => OpEnsureSection(doc, random),
                10 => OpAotSetInlineTable(doc, random),
                _ => OpSet(doc, random),
            };
        }
        catch (TomlException ex)
        {
            throw new Harness.FuzzFailure($"Edit {op + 1} failed: {ex.Message}", ex);
        }
    }

    private static void Check(bool ok, string operation)
    {
        if (!ok) throw new Harness.FuzzFailure($"Edit read-back failed: {operation}.");
    }

    private static string RandScalar(Random random) => random.Next(6) switch
    {
        0 => $"s{random.Next(100)}",
        1 => random.Next(-1000, 1000).ToString(),
        2 => (random.NextDouble() * 100).ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        3 => random.Next(2) == 0 ? "true" : "false",
        4 => $"1979-05-{1 + random.Next(28):00}",
        _ => $"\"quoted {random.Next(100)}\"",
    };

    private static (string Table, string Key) PickPath(TomlDocument doc, Random random, bool includeInline = true)
    {
        var sections = new List<string>();
        foreach (var (key, value) in doc.Root.Entries)
        {
            if (value.IsTable && (includeInline || !value.IsInlineTable))
            {
                sections.Add(key);
            }
        }

        string section = sections.Count > 0 && random.Next(3) != 0
            ? sections[random.Next(sections.Count)]
            : $"fresh{random.Next(1000)}";
        return (section, $"v{random.Next(1000)}");
    }

    private static string OpIndexerWrite(TomlDocument doc, Random random)
    {
        var (table, key) = PickPath(doc, random);
        string value = RandScalar(random);
        doc[table][key] = value;
        Check(doc.Get<string>(table, key) == value, $"indexer {table}.{key}");
        return $"indexer {table}.{key}";
    }

    private static string OpSet(TomlDocument doc, Random random)
    {
        var (table, key) = PickPath(doc, random);
        int value = random.Next(1000);
        doc.Set(value, table, key);
        Check(doc[table][key].Get<long>() == value, $"set {table}.{key}");
        return $"set {table}.{key}";
    }

    private static string OpSetArray(TomlDocument doc, Random random)
    {
        string key = $"arr{random.Next(1000)}";
        int first = random.Next(1000);
        int second = random.Next(1000);
        var array = doc[key];
        array.SetArray(first, second);
        Check(array.Count == 2 && array[0].Get<long>() == first && array[1].Get<long>() == second, $"setArray {key}");
        return $"setArray {key}";
    }

    private static string OpInlineMember(TomlDocument doc, Random random)
    {
        // Find (or create) an inline table and append/replace a member inside its braces.
        string host = FindOrCreateInline(doc, random);
        string member = $"m{random.Next(1000)}";
        int value = random.Next(1000);
        doc[host][member] = value;
        Check(doc[host][member].Get<long>() == value, $"inline {host}.{member}");
        return $"inline {host}.{member}";
    }

    private static string FindOrCreateInline(TomlDocument doc, Random random)
    {
        foreach (var (key, value) in doc.Root.Entries)
        {
            if (value.IsInlineTable)
            {
                return key;
            }
        }
        string host = $"inlineHost{random.Next(1000)}";
        doc[host].SetInlineTable(new Dictionary<string, object?> { ["seed"] = 1 });
        return host;
    }

    private static string OpSetInlineTable(TomlDocument doc, Random random)
    {
        var (table, key) = PickPath(doc, random);
        int x = random.Next(1000);
        string y = $"s{random.Next(100)}";
        var target = doc[table][key];
        target.SetInlineTable(new Dictionary<string, object?> { ["x"] = x, ["y"] = y });
        Check(target.IsInlineTable && target["x"].Get<long>() == x && target["y"].Get<string>() == y,
            $"setInline {table}.{key}");
        return $"setInline {table}.{key}";
    }

    private static string OpRemove(TomlDocument doc, Random random)
    {
        // Only assignment statements are removable; keep the generated section structure.
        var keys = new List<string>();
        foreach (var (key, value) in doc.Root.Entries)
        {
            keys.Add(key);
        }
        if (keys.Count == 0) return "remove skip";
        string target = keys[random.Next(keys.Count)];
        if (doc[target].Kind is TomlKind.Table or TomlKind.ArrayOfTables)
        {
            return $"remove skip header {target}";
        }

        Check(doc.Root.Remove(target) && !doc[target].Exists, $"remove {target}");
        return $"remove {target}";
    }

    private static string OpTransaction(TomlDocument doc, Random random)
    {
        // tx.Upsert requires the PARENT table to exist (documented contract); ensure it in
        // the same transaction — this also exercises the EnsureSection+Upsert composition.
        int n = 2 + random.Next(4);
        var (table, _) = PickPath(doc, random, includeInline: false);
        var values = new int[n];
        doc.Edit(tx =>
        {
            tx.EnsureSection([table]);
            for (int i = 0; i < n; i++)
            {
                values[i] = random.Next(1000);
                tx.Upsert([table, $"txn{i}"], values[i]);
            }
        });
        for (int i = 0; i < n; i++)
        {
            Check(doc.Get<long>(table, $"txn{i}") == values[i], $"txn {table}.txn{i}");
        }
        return $"txn {table} x{n}";
    }

    private static string OpAppendTable(TomlDocument doc, Random random)
    {
        string container = $"appended{random.Next(1000)}";
        int count = doc[container].Count;
        var element = doc[container].AppendTable();
        int n = 2 + random.Next(3);
        var values = new int[n];
        for (int i = 0; i < n; i++)
        {
            values[i] = random.Next(1000);
            element[$"e{i}"] = values[i];
        }
        Check(doc[container].Count == count + 1, $"appendTable {container}");
        for (int i = 0; i < n; i++)
        {
            Check(element[$"e{i}"].Get<long>() == values[i], $"appendTable {container}.e{i}");
        }
        return $"appendTable {container}";
    }

    private static string OpAotWrite(TomlDocument doc, Random random)
    {
        var container = doc["items"];
        int index = random.Next(container.Count);
        var element = container[index];
        int weight = random.Next(1000);
        int extra = random.Next(1000);
        string key = $"extra{random.Next(1000)}";
        element["weight"] = weight;
        element[key] = extra;
        Check(element["weight"].Get<long>() == weight && element[key].Get<long>() == extra, $"aotWrite items[{index}]");
        return $"aotWrite items[{index}]";
    }

    private static string OpAotSetInlineTable(TomlDocument doc, Random random)
    {
        var container = doc["items"];
        int count = container.Count;
        int index = random.Next(count);
        var target = random.Next(2) == 0 ? container[index] : container;
        string name = $"renamed-{random.Next(1000)}";
        target.SetInlineTable(new Dictionary<string, object?> { ["name"] = name });
        var element = target.Kind == TomlKind.ArrayOfTables ? target[^1] : target;
        Check(container.Count == count && element["name"].Get<string>() == name, "setInline on array of tables");
        return $"setInline {target.PathText}";
    }

    private static string OpEnsureSection(TomlDocument doc, Random random)
    {
        string section = $"ensured{random.Next(1000)}";
        doc.EnsureTable(section);
        doc.Set(1, section, "k");
        Check(doc.Get<long>(section, "k") == 1, $"ensure {section}");
        return $"ensure {section}";
    }
}
#endif
