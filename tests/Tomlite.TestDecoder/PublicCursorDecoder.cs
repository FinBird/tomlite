using System.Globalization;
using System.Text.Json.Nodes;
using Tomlite;

namespace Tomlite.TestDecoder;

/// <summary>
/// toml-test tagged-JSON emitter over the PUBLIC Tomlite cursor API
/// (<see cref="TomlDocument.Root"/>, <see cref="TomlNode.Entries"/>,
/// <see cref="TomlNode.Elements"/>, <see cref="TomlNode.Get{T}"/>) — the
/// <c>--public-cursor</c> decoder mode. The default (internal) mode stays the
/// node-walking reference in <see cref="Program"/>; both modes must emit
/// byte-identical JSON for every input.
/// </summary>
/// <remarks>
/// Traversal notes:
/// <list type="bullet">
/// <item>Tables and inline tables use <see cref="TomlNode.Entries"/> values directly,
/// so this mode also verifies that enumeration preserves array-element anchors.</item>
/// <item>Arrays and arrays of tables are emitted from <see cref="TomlNode.Elements"/>,
/// which transparently covers both node-backed elements and raw sub-span elements.</item>
/// <item>Scalars go through <see cref="TomlNode.Get{T}"/>, which decodes with the same
/// <c>TomlValueDecoder</c> used by the internal mode, so integer/float/bool/string and
/// all four date-time kinds are value-identical by construction.</item>
/// <item>Float tags reuse <c>TomlValueEncoder.FormatFloat</c> (internal, visible to this
/// test host via InternalsVisibleTo) — the exact formatter the internal mode uses —
/// after mapping NaN/+inf/-inf to the toml-test spellings "nan"/"+inf"/"-inf". This
/// keeps -0.0 ("-0.0"), zero ("0.0") and shortest round-trip output byte-identical.</item>
/// </list>
/// </remarks>
public static class PublicCursorDecoder
{
    /// <summary>Emits the toml-test tagged JSON object for the document root.</summary>
    public static JsonObject ToJson(TomlDocument doc)
    {
        return (JsonObject)NodeToJson(doc.Root);
    }

    private static JsonNode NodeToJson(TomlNode node)
    {
        switch (node.Kind)
        {
            case TomlKind.Table:
            case TomlKind.InlineTable:
                {
                    var obj = new JsonObject();
                    foreach (var (key, value) in node.Entries)
                    {
                        obj[key] = NodeToJson(value);
                    }
                    return obj;
                }

            case TomlKind.Array:
            case TomlKind.ArrayOfTables:
                {
                    var arr = new JsonArray();
                    foreach (var element in node.Elements)
                    {
                        arr.Add(NodeToJson(element));
                    }
                    return arr;
                }

            case TomlKind.String:
                return Tag("string", node.Get<string>());

            case TomlKind.Integer:
                return Tag("integer", node.Get<long>().ToString(CultureInfo.InvariantCulture));

            case TomlKind.Float:
                return Tag("float", FormatFloat(node.Get<double>()));

            case TomlKind.Boolean:
                return Tag("bool", node.Get<bool>() ? "true" : "false");

            case TomlKind.OffsetDateTime:
                return Tag("datetime", node.Get<TomlOffsetDateTime>().ToString());

            case TomlKind.LocalDateTime:
                return Tag("datetime-local", node.Get<TomlLocalDateTime>().ToString());

            case TomlKind.LocalDate:
                return Tag("date-local", node.Get<TomlLocalDate>().ToString());

            case TomlKind.LocalTime:
                return Tag("time-local", node.Get<TomlLocalTime>().ToString());

            default:
                throw new InvalidOperationException(
                    $"Public cursor decode: kind '{node.Kind}' at '{node.PathText}' " +
                    "is not representable in toml-test JSON.");
        }
    }

    private static string FormatFloat(double value)
    {
        if (double.IsNaN(value)) return "nan";
        if (double.IsPositiveInfinity(value)) return "+inf";
        if (double.IsNegativeInfinity(value)) return "-inf";
        // Exact same formatter as the internal decoder path (see remarks).
        return TomlValueEncoder.FormatFloat(value);
    }

    private static JsonObject Tag(string type, string value)
    {
        return new JsonObject
        {
            ["type"] = type,
            ["value"] = value,
        };
    }
}
