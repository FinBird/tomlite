using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Tomlite.Benchmarks;

internal static class ExternalCorpusProbe
{
    private static readonly string[] Tracks =
        ["parse", "parse-owned", "materialize", "materialize-owned", "lossless", "lossless-owned", "lossless-bytes", "edit-write", "edit-write-owned"];

    public static int Run(ReadOnlySpan<string> args)
    {
        if (args.Length != 2 || (args[0] != "verify" && !Tracks.Contains(args[0])))
        {
            Console.Error.WriteLine("Usage: --compare-corpus <verify|parse[-owned]|materialize[-owned]|lossless[-owned]|lossless-bytes|edit-write[-owned]> <file>");
            return 2;
        }

        try
        {
            string track = args[0];
            byte[] input = File.ReadAllBytes(args[1]);
            var options = new TomlParseOptions { Version = TomlVersion.V1_0, MaxFileSize = Math.Max(input.Length * 2, 1024) };
            using var first = TomlDocument.Parse(input, options);
            var tree = (Dictionary<string, object>)Materialize(first, 0, first.GetNode(0));
            var counts = new AuditCounts();
            counts.Visit(tree);
            string audit = counts.Digest(tree.Count);
            bool lossless = first.ToUtf8Bytes().AsSpan().SequenceEqual(input)
                && Encoding.UTF8.GetBytes(first.ToTomlString()).AsSpan().SequenceEqual(input);
            if (!lossless) throw new InvalidOperationException("Lossless byte identity check failed.");

            if (track == "verify")
            {
                using var output = new Utf8JsonWriter(Console.OpenStandardOutput());
                WriteTagged(output, tree);
                output.Flush();
                return 0;
            }

            if (track.StartsWith("edit-write", StringComparison.Ordinal))
            {
                using var editCheckDoc = TomlDocument.Parse(input, options);
                ApplyStandardEdit(editCheckDoc);
                string edited = editCheckDoc.ToTomlString(TomlWriteMode.Preserve);
                using var reparsed = TomlDocument.Parse(edited, options);
                if (reparsed["app"]["version"].Get<string>() != "2.1.0-patched"
                    || reparsed["server"]["port"].Get<long>() != 9443L
                    || !reparsed["server"]["cache"]["cluster_mode"].Get<bool>()
                    || (Encoding.UTF8.GetString(input).Contains("# edit-config-marker", StringComparison.Ordinal)
                        && !edited.Contains("# edit-config-marker", StringComparison.Ordinal)))
                {
                    throw new InvalidOperationException("edit-write verification failed.");
                }
            }

            bool owned = track.EndsWith("-owned", StringComparison.Ordinal);
            long Operation()
            {
                using var doc = owned ? TomlDocument.ParseOwned(input, options) : TomlDocument.Parse(input, options);
                if (track.StartsWith("materialize", StringComparison.Ordinal))
                    return FastDigest((Dictionary<string, object>)Materialize(doc, 0, doc.GetNode(0)));
                if (track.StartsWith("edit-write", StringComparison.Ordinal))
                {
                    ApplyStandardEdit(doc);
                    return doc.ToTomlString(TomlWriteMode.Preserve).Length;
                }
                if (track == "lossless-bytes") return doc.ToUtf8Bytes().Length;
                if (track.StartsWith("lossless", StringComparison.Ordinal)) return doc.ToTomlString().Length;
                return FastDigest(doc);
            }

            long sink = 0;
            int warmIters = 0;
            long warmStart = Stopwatch.GetTimestamp();
            do
            {
                sink = unchecked(sink + Operation());
                warmIters++;
            } while (warmIters < 3 || Stopwatch.GetElapsedTime(warmStart).TotalSeconds < 1);

            double estimateUs = Stopwatch.GetElapsedTime(warmStart).TotalMicroseconds / warmIters;
            int batch = Math.Max(1, (int)Math.Ceiling(55_000 / Math.Max(estimateUs, 1)));
            double[] samples = new double[10];
            long totalIters = 0;
            long allocated = 0;
            for (int sample = 0; sample < samples.Length; sample++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                int iterations = 0;
                do
                {
                    for (int i = 0; i < batch; i++) sink = unchecked(sink + Operation());
                    iterations += batch;
                } while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < 55);
                samples[sample] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / iterations;
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
                totalIters += iterations;
            }

            double mean = samples.Average();
            double stdev = Math.Sqrt(samples.Sum(x => (x - mean) * (x - mean)) / (samples.Length - 1));
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                track,
                bytes = input.Length,
                samples = samples.Length,
                total_iters = totalIters,
                mean_us = mean,
                stdev_us = stdev,
                throughput_mb_s = input.Length / mean,
                allocated_bytes_per_op = (double)allocated / totalIters,
                audit_digest = audit,
                sink,
                lossless_ok = lossless,
                samples_us = samples,
                runtime = RuntimeInformation.FrameworkDescription,
                os = RuntimeInformation.OSDescription,
                architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                server_gc = System.Runtime.GCSettings.IsServerGC,
                tiered_compilation = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") ?? "default",
            }));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void ApplyStandardEdit(TomlDocument doc)
    {
        doc.Edit(static tx =>
        {
            tx.Set(["app", "version"], "2.1.0-patched");
            tx.Set(["server", "port"], 9443L);
            tx.Set(["server", "cache", "cluster_mode"], true);
        });
    }

    // This adapter deliberately materializes every key and scalar. It uses friend
    // access to avoid cursor/path allocations, not a new public library API.
    private static object Materialize(TomlDocument doc, int id, in NodeEntry node)
    {
        if (node.Kind is TomlKind.Table or TomlKind.InlineTable)
        {
            int count = 0;
            for (int child = node.FirstChildId; child >= 0; child = doc.GetNode(child).NextSiblingId)
                if (doc.GetNode(child).NameId >= 0) count++;
            // Size each complete table once instead of growing the default three-entry
            // dictionary for every package in a lockfile.
            var table = new Dictionary<string, object>(count, StringComparer.Ordinal);
            for (int child = node.FirstChildId; child >= 0;)
            {
                var entry = doc.GetNode(child);
                if (entry.NameId >= 0) table[doc.Keys.GetName(entry.NameId)] = Materialize(doc, child, entry);
                child = entry.NextSiblingId;
            }
            return table;
        }
        if (node.Kind is TomlKind.Array or TomlKind.ArrayOfTables)
        {
            int count = 0;
            for (int child = node.FirstChildId; child >= 0; child = doc.GetNode(child).NextSiblingId) count++;
            var array = new List<object>(count);
            for (int child = node.FirstChildId; child >= 0;)
            {
                var entry = doc.GetNode(child);
                array.Add(Materialize(doc, child, entry));
                child = entry.NextSiblingId;
            }
            return array;
        }
        var raw = doc.Source.Slice(node.ValueStart, node.ValueLength);
        return node.Kind switch
        {
            TomlKind.String => TomlValueDecoder.DecodeStringTrusted(raw),
            TomlKind.Integer => TomlValueDecoder.DecodeInteger(raw, doc.Source),
            TomlKind.Float => TomlValueDecoder.DecodeFloat(raw, doc.Source),
            TomlKind.Boolean => TomlValueDecoder.DecodeBoolean(raw, doc.Source),
            TomlKind.OffsetDateTime or TomlKind.LocalDateTime or TomlKind.LocalDate or TomlKind.LocalTime
                => TomlValueDecoder.DecodeDateTime(raw, doc.Source, node.Kind),
            _ => throw new InvalidOperationException($"Unsupported kind: {node.Kind}"),
        };
    }

    private static long FastDigest(Dictionary<string, object> root)
    {
        long result = root.Count;
        foreach (object child in root.Values)
            result += child switch
            {
                Dictionary<string, object> table => table.Count,
                List<object> array => array.Count,
                _ => 1,
            };
        return result;
    }

    private static long FastDigest(TomlDocument doc)
    {
        long result = doc.Root.Count;
        foreach (var property in doc.Root.Entries)
        {
            var child = property.Value;
            result += child.IsTable || child.IsArray ? child.Count : 1;
        }
        return result;
    }

    private static void WriteTagged(Utf8JsonWriter writer, object value)
    {
        if (value is Dictionary<string, object> table)
        {
            writer.WriteStartObject();
            foreach (var (key, child) in table)
            {
                writer.WritePropertyName(key);
                WriteTagged(writer, child);
            }
            writer.WriteEndObject();
            return;
        }
        if (value is List<object> array)
        {
            writer.WriteStartArray();
            foreach (object child in array) WriteTagged(writer, child);
            writer.WriteEndArray();
            return;
        }
        var (type, text) = value switch
        {
            string s => ("string", s),
            long i => ("integer", i.ToString(CultureInfo.InvariantCulture)),
            double f => ("float", f.ToString("R", CultureInfo.InvariantCulture)),
            bool b => ("bool", b ? "true" : "false"),
            TomlOffsetDateTime dt => ("datetime", dt.ToString()),
            TomlLocalDateTime dt => ("datetime-local", dt.ToString()),
            TomlLocalDate dt => ("date-local", dt.ToString()),
            TomlLocalTime dt => ("time-local", dt.ToString()),
            _ => throw new InvalidOperationException($"Unsupported scalar: {value.GetType()}"),
        };
        writer.WriteStartObject();
        writer.WriteString("type", type);
        writer.WriteString("value", text);
        writer.WriteEndObject();
    }

    private sealed class AuditCounts
    {
        private long _nodes, _keys, _tables, _arrays, _strings, _ints, _floats, _bools, _datetimes;

        public void Visit(object value)
        {
            _nodes++;
            switch (value)
            {
                case Dictionary<string, object> table:
                    _tables++;
                    _keys += table.Count;
                    foreach (object child in table.Values) Visit(child);
                    break;
                case List<object> array:
                    _arrays++;
                    foreach (object child in array) Visit(child);
                    break;
                case string: _strings++; break;
                case long: _ints++; break;
                case double: _floats++; break;
                case bool: _bools++; break;
                default: _datetimes++; break;
            }
        }

        public string Digest(int rootKeys) =>
            $"rk={rootKeys},n={_nodes},k={_keys},t={_tables},a={_arrays},s={_strings},i={_ints},f={_floats},b={_bools},dt={_datetimes}";
    }
}
