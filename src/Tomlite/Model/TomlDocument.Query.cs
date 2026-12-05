using System.Text;

namespace Tomlite;

/// <summary>
/// Read-side key resolution for <see cref="TomlDocument"/>: direct child lookup through the
/// parser-built <see cref="TomlParseResult.ChildIndex"/> plus interned-name matching.
/// <para>
/// Segment names are matched by their interned <c>NameId</c> (ordinal, case-sensitive, never
/// Unicode-normalized), so <c>a</c> and <c>"a"</c> address the same key. Multi-segment
/// traversal rules (arrays of tables resolve to their last element, inline tables are
/// traversable) live once in <see cref="TomlPathWalker"/>; this file owns the per-segment
/// lookup they all build on.
/// </para>
/// </summary>
public sealed partial class TomlDocument
{
    /// <summary>Direct child lookup by decoded key name (quotes already removed).</summary>
    internal bool TryFindDirectChild(int parentId, string segment, out int childId)
    {
        ThrowIfDisposed();
        int nameId = _parseResult.Keys.TryGetId(segment);
        if (nameId >= 0)
        {
            return TryGetChildDirect(parentId, nameId, out childId);
        }

        childId = -1;
        return false;
    }

    /// <summary>Dotted, quoted-safe rendering of the first <paramref name="count"/> path segments.</summary>
    internal static string BuildPathString(ReadOnlySpan<string> segments, int count)
    {
        if (count <= 0)
        {
            return string.Empty;
        }

        if (count > segments.Length)
        {
            count = segments.Length;
        }

        var builder = new StringBuilder();
        for (int i = 0; i < count; i++)
        {
            if (i > 0)
            {
                builder.Append('.');
            }
            builder.Append(TomlPath.EncodeSegment(segments[i]));
        }

        return builder.ToString();
    }

    /// <summary>Best-effort full path of a node ("a.b.c").</summary>
    internal string GetValuePath(int nodeId)
    {
        if (nodeId <= 0 || !_parseResult.IsValidNodeId(nodeId))
        {
            return string.Empty;
        }

        var parts = new List<string>();
        int current = nodeId;
        int guard = 0;

        while (current > 0 && _parseResult.IsValidNodeId(current) && guard++ < 4096)
        {
            var node = GetNode(current);

            // Array-of-tables elements are named by their container; skip the duplicate name.
            if (node.NameId >= 0 && (node.Flags & TomlNodeFlags.ArrayElement) == 0)
            {
                parts.Add(TomlPath.EncodeSegment(Encoding.UTF8.GetString(_parseResult.Keys.GetSpan(node.NameId))));
            }

            current = node.ParentId;
        }

        if (parts.Count == 0)
        {
            return string.Empty;
        }

        parts.Reverse();
        return string.Join(".", parts);
    }
}
