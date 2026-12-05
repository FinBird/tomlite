using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tomlite;

namespace Tomlite.TestDecoder;

public static class Program
{
    private const string Usage =
        """
        Tomlite toml-test decoder.

        Usage: Tomlite.TestDecoder [--public-cursor] [--toml-version=1.0|1.1]

        Reads TOML from stdin, writes the toml-test tagged JSON description to stdout.
        Exits 1 (with a message on stderr) when the input is not valid TOML.

        Modes:
          (default)          Internal node traversal (doc.GetNode / sibling ids) —
                             the differential reference.
          --public-cursor    Public cursor API traversal (doc.Root, Entries,
                             Elements, Get<T>); must emit byte-identical JSON.
          --toml-version=N   Parse with the given spec version's gates (toml-test runs
                             with -toml=1.0 forward this so 1.1-only syntax is rejected).
          --help, -h         Show this help.
        """;

    public static int Main(string[] args)
    {
        bool publicCursor = false;
        TomlVersion version = TomlVersion.Latest;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--public-cursor":
                    publicCursor = true;
                    break;
                case "--help":
                case "-h":
                    Console.Error.WriteLine(Usage);
                    return 0;
                default:
                    if (args[i].StartsWith("--toml-version=", StringComparison.Ordinal))
                    {
                        if (!TryParseVersion(args[i]["--toml-version=".Length..], out version))
                        {
                            Console.Error.WriteLine($"Unknown TOML version '{args[i]}'." + Environment.NewLine + Usage);
                            return 2;
                        }
                        break;
                    }
                    Console.Error.WriteLine($"Unknown argument '{args[i]}'." + Environment.NewLine + Usage);
                    return 2;
            }
        }

        byte[] inputBytes;
        using (var ms = new MemoryStream())
        {
            Console.OpenStandardInput().CopyTo(ms);
            inputBytes = ms.ToArray();
        }

        TomlDocument doc;
        try
        {
            // MaxFileSize = -1 (unlimited for tests), MaxDepth = 512; the spec version
            // gates the 1.1-only constructs when toml-test runs the 1.0 suite.
            var options = new TomlParseOptions
            {
                Version = version,
                MaxFileSize = -1,
                MaxDepth = 512,
                MaxTokenLength = 10 * 1024 * 1024,
                MaxNodeCount = 1_000_000,
            };
            doc = TomlDocument.Parse(inputBytes, options);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        try
        {
            var rootObj = publicCursor
                ? PublicCursorDecoder.ToJson(doc)
                : (JsonObject)NodeToJson(doc, 0)!;
            var jsonString = rootObj.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = false,
            });
            byte[] utf8 = Encoding.UTF8.GetBytes(jsonString);
            using var stdout = Console.OpenStandardOutput();
            stdout.Write(utf8, 0, utf8.Length);
            stdout.Flush();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Error serializing to JSON: " + ex);
            return 1;
        }
    }

    private static bool TryParseVersion(string text, out TomlVersion version)
    {
        switch (text)
        {
            case "1.0":
                version = TomlVersion.V1_0;
                return true;
            case "1.1":
            case "latest":
                version = TomlVersion.Latest;
                return true;
            default:
                version = TomlVersion.Latest;
                return false;
        }
    }

    private static JsonNode? NodeToJson(TomlDocument doc, int nodeId)
    {
        var node = doc.GetNode(nodeId);

        switch (node.Kind)
        {
            case TomlKind.Table:
                {
                    var obj = new JsonObject();
                    for (int childId = node.FirstChildId; childId >= 0; childId = doc.GetNode(childId).NextSiblingId)
                    {
                        var childNode = doc.GetNode(childId);
                        if (childNode.NameId < 0) continue;

                        string keyName = Encoding.UTF8.GetString(doc.Keys.GetSpan(childNode.NameId));
                        var childJson = NodeToJson(doc, childId);
                        if (childJson is not null)
                        {
                            obj[keyName] = childJson;
                        }
                    }
                    return obj;
                }

            case TomlKind.ArrayOfTables:
                {
                    var arr = new JsonArray();
                    for (int elemId = node.FirstChildId; elemId >= 0; elemId = doc.GetNode(elemId).NextSiblingId)
                    {
                        var elemJson = NodeToJson(doc, elemId);
                        if (elemJson is not null)
                        {
                            arr.Add(elemJson);
                        }
                    }
                    return arr;
                }

            case TomlKind.Array:
                {
                    var arr = new JsonArray();
                    for (int childId = node.FirstChildId; childId >= 0; childId = doc.GetNode(childId).NextSiblingId)
                    {
                        var childJson = NodeToJson(doc, childId);
                        if (childJson is not null)
                        {
                            arr.Add(childJson);
                        }
                    }
                    return arr;
                }

            case TomlKind.InlineTable:
                {
                    var obj = new JsonObject();
                    for (int childId = node.FirstChildId; childId >= 0; childId = doc.GetNode(childId).NextSiblingId)
                    {
                        var childNode = doc.GetNode(childId);
                        if (childNode.NameId < 0) continue;

                        string keyName = Encoding.UTF8.GetString(doc.Keys.GetSpan(childNode.NameId));
                        var childJson = NodeToJson(doc, childId);
                        if (childJson is not null)
                        {
                            obj[keyName] = childJson;
                        }
                    }
                    return obj;
                }

            case TomlKind.String:
                {
                    var raw = doc.Source.Slice(node.ValueStart, node.ValueLength);
                    string decoded = TomlValueDecoder.DecodeString(raw, doc.Source);
                    return MakeVal("string", decoded);
                }

            case TomlKind.Integer:
                {
                    var raw = doc.Source.Slice(node.ValueStart, node.ValueLength);
                    long decoded = TomlValueDecoder.DecodeInteger(raw, doc.Source);
                    return MakeVal("integer", decoded.ToString(CultureInfo.InvariantCulture));
                }

            case TomlKind.Float:
                {
                    var raw = doc.Source.Slice(node.ValueStart, node.ValueLength);
                    double decoded = TomlValueDecoder.DecodeFloat(raw, doc.Source);

                    string valStr;
                    if (double.IsNaN(decoded))
                    {
                        valStr = "nan";
                    }
                    else if (double.IsPositiveInfinity(decoded))
                    {
                        valStr = "+inf";
                    }
                    else if (double.IsNegativeInfinity(decoded))
                    {
                        valStr = "-inf";
                    }
                    else
                    {
                        valStr = TomlValueEncoder.FormatFloat(decoded);
                    }
                    return MakeVal("float", valStr);
                }

            case TomlKind.Boolean:
                {
                    var raw = doc.Source.Slice(node.ValueStart, node.ValueLength);
                    bool decoded = TomlValueDecoder.DecodeBoolean(raw, doc.Source);
                    return MakeVal("bool", decoded ? "true" : "false");
                }

            case TomlKind.LocalDate:
                {
                    var raw = doc.Source.Slice(node.ValueStart, node.ValueLength);
                    var dt = (TomlLocalDate)TomlValueDecoder.DecodeDateTime(raw, doc.Source, TomlKind.LocalDate);
                    return MakeVal("date-local", dt.ToString());
                }

            case TomlKind.LocalTime:
                {
                    var raw = doc.Source.Slice(node.ValueStart, node.ValueLength);
                    var dt = (TomlLocalTime)TomlValueDecoder.DecodeDateTime(raw, doc.Source, TomlKind.LocalTime);
                    return MakeVal("time-local", dt.ToString());
                }

            case TomlKind.LocalDateTime:
                {
                    var raw = doc.Source.Slice(node.ValueStart, node.ValueLength);
                    var dt = (TomlLocalDateTime)TomlValueDecoder.DecodeDateTime(raw, doc.Source, TomlKind.LocalDateTime);
                    return MakeVal("datetime-local", dt.ToString());
                }

            case TomlKind.OffsetDateTime:
                {
                    var raw = doc.Source.Slice(node.ValueStart, node.ValueLength);
                    var dt = (TomlOffsetDateTime)TomlValueDecoder.DecodeDateTime(raw, doc.Source, TomlKind.OffsetDateTime);
                    return MakeVal("datetime", dt.ToString());
                }

            default:
                return null;
        }
    }

    private static JsonObject MakeVal(string type, string value)
    {
        return new JsonObject
        {
            ["type"] = type,
            ["value"] = value,
        };
    }
}
