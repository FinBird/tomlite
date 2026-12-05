using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Tomlite;

namespace Tomlite.TestEncoder;

public static class Program
{
    public static int Main()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.InputEncoding = Encoding.UTF8;

        string inputJson;
        using (var reader = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8))
        {
            inputJson = reader.ReadToEnd();
        }

        try
        {
            var root = JsonNode.Parse(inputJson);
            if (root is not JsonObject rootObj)
            {
                Console.Error.WriteLine("Root JSON must be an object.");
                return 1;
            }

            var sb = new StringBuilder();
            EmitTable(rootObj, currentPath: Array.Empty<string>(), sb);

            byte[] utf8Bytes = Encoding.UTF8.GetBytes(sb.ToString());
            using var stdout = Console.OpenStandardOutput();
            stdout.Write(utf8Bytes, 0, utf8Bytes.Length);
            stdout.Flush();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Encoder error: " + ex);
            return 1;
        }
    }

    private static void EmitTable(JsonObject table, string[] currentPath, StringBuilder sb)
    {
        // 1. Emit simple scalar values & regular arrays first
        foreach (var (key, node) in table)
        {
            if (node is null) continue;

            if (IsValueObject(node))
            {
                var val = ConvertValueObject((JsonObject)node);
                EmitKeyValue(key, val, sb);
            }
            else if (node is JsonArray arr && !IsArrayOfTables(arr))
            {
                var val = ConvertRegularArray(arr);
                EmitKeyValue(key, val, sb);
            }
        }

        // 2. Emit regular child tables
        foreach (var (key, node) in table)
        {
            if (node is JsonObject childObj && !IsValueObject(childObj))
            {
                var nextPath = AppendPath(currentPath, key);
                sb.AppendLine();
                sb.Append('[').Append(FormatHeader(nextPath)).AppendLine("]");
                EmitTable(childObj, nextPath, sb);
            }
        }

        // 3. Emit arrays of tables
        foreach (var (key, node) in table)
        {
            if (node is JsonArray arr && IsArrayOfTables(arr))
            {
                var nextPath = AppendPath(currentPath, key);
                foreach (var item in arr)
                {
                    if (item is JsonObject elemObj)
                    {
                        sb.AppendLine();
                        sb.Append("[[").Append(FormatHeader(nextPath)).AppendLine("]]");
                        EmitTable(elemObj, nextPath, sb);
                    }
                }
            }
        }
    }

    private static void EmitKeyValue(string key, TomlValue value, StringBuilder sb)
    {
        string encodedKey = TomlValueEncoder.EncodeKeyString(new[] { key });
        byte[] encodedValue = TomlValueEncoder.EncodeValue(value);
        sb.Append(encodedKey).Append(" = ").AppendLine(Encoding.UTF8.GetString(encodedValue));
    }

    private static string FormatHeader(string[] path)
    {
        return TomlValueEncoder.EncodeKeyString(path);
    }

    private static string[] AppendPath(string[] current, string next)
    {
        var result = new string[current.Length + 1];
        current.CopyTo(result, 0);
        result[^1] = next;
        return result;
    }

    private static bool IsValueObject(JsonNode node)
    {
        return node is JsonObject obj
            && obj.Count == 2
            && obj["type"] is JsonValue typeNode && typeNode.TryGetValue<string>(out _)
            && obj["value"] is JsonValue valueNode && valueNode.TryGetValue<string>(out _);
    }

    private static bool IsArrayOfTables(JsonArray arr)
    {
        if (arr.Count == 0) return false;
        foreach (var item in arr)
        {
            if (item is not JsonObject o || IsValueObject(o))
            {
                return false;
            }
        }
        return true;
    }

    private static TomlValue ConvertValueObject(JsonObject obj)
    {
        string type = obj["type"]!.GetValue<string>();
        string val = obj["value"]!.GetValue<string>();

        switch (type)
        {
            case "string":
                return TomlValue.From(val);

            case "integer":
                return TomlValue.From(long.Parse(val, CultureInfo.InvariantCulture));

            case "float":
                {
                    double f = val switch
                    {
                        "nan" or "+nan" => double.NaN,
                        "-nan" => double.NaN,
                        "inf" or "+inf" => double.PositiveInfinity,
                        "-inf" => double.NegativeInfinity,
                        _ => double.Parse(val, CultureInfo.InvariantCulture),
                    };
                    return TomlValue.From(f);
                }

            case "bool":
                return TomlValue.From(bool.Parse(val));

            case "date-local":
                {
                    TomlLocalDate.TryParse(val, out var d);
                    return TomlValue.From(d);
                }

            case "time-local":
                {
                    TomlLocalTime.TryParse(val, out var t);
                    return TomlValue.From(t);
                }

            case "datetime-local":
                {
                    var parts = val.Split('T');
                    TomlLocalDate.TryParse(parts[0], out var d);
                    TomlLocalTime.TryParse(parts[1], out var t);
                    return TomlValue.From(new TomlLocalDateTime(d, t));
                }

            case "datetime":
                {
                    // RFC 3339 string
                    var rawBytes = Encoding.UTF8.GetBytes(val);
                    var dt = (TomlOffsetDateTime)TomlValueDecoder.DecodeDateTime(rawBytes, rawBytes, TomlKind.OffsetDateTime);
                    return TomlValue.From(dt);
                }

            default:
                throw new NotSupportedException($"Unknown toml-test type: {type}");
        }
    }

    private static TomlValue ConvertRegularArray(JsonArray arr)
    {
        var list = new List<TomlValue>(arr.Count);
        foreach (var item in arr)
        {
            if (item is null) continue;

            if (IsValueObject(item))
            {
                list.Add(ConvertValueObject((JsonObject)item));
            }
            else if (item is JsonArray subArr)
            {
                list.Add(ConvertRegularArray(subArr));
            }
            else if (item is JsonObject obj)
            {
                list.Add(ConvertInlineTable(obj));
            }
        }
        return TomlValue.FromArray(list);
    }

    private static TomlValue ConvertInlineTable(JsonObject obj)
    {
        var dict = new Dictionary<string, TomlValue>();
        foreach (var (k, v) in obj)
        {
            if (v is null) continue;

            if (IsValueObject(v))
            {
                dict[k] = ConvertValueObject((JsonObject)v);
            }
            else if (v is JsonArray subArr)
            {
                dict[k] = ConvertRegularArray(subArr);
            }
            else if (v is JsonObject subObj)
            {
                dict[k] = ConvertInlineTable(subObj);
            }
        }
        return TomlValue.FromInlineTable(dict);
    }
}
