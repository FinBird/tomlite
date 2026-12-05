namespace Tomlite;

/// <summary>Outcome of a flat key-path walk (<see cref="TomlPathWalker.ResolveTable"/>).</summary>
internal enum TomlResolveStatus
{
    Found,
    Missing,
    NotATable,
}

/// <summary>
/// Single implementation of flat key-path walking (key segments only, no index steps).
/// <para>
/// Reads and edits walk the same parser-built child index: interned-name direct-child lookup per segment (ordinal,
/// case-sensitive), arrays of tables descend into their <b>last</b> element, inline tables are
/// traversable, and a scalar in the middle of a path ends the walk as missing.
/// </para>
/// </summary>
internal static class TomlPathWalker
{
    /// <summary>
    /// Walks <paramref name="path"/> as a chain of tables. On success <paramref name="nodeId"/>
    /// is the addressed node (root for an empty path). On <see cref="TomlResolveStatus.Missing"/>
    /// or <see cref="TomlResolveStatus.NotATable"/> it is the deepest table reached,
    /// <paramref name="failedIndex"/> the failing segment, and
    /// <paramref name="actualKind"/> the offending kind for the latter.
    /// </summary>
    public static TomlResolveStatus ResolveTable(
        TomlDocument doc,
        ReadOnlySpan<string> path,
        out int nodeId,
        out int failedIndex,
        out TomlKind actualKind)
    {
        nodeId = 0;
        failedIndex = -1;
        actualKind = TomlKind.None;

        int current = 0;
        for (int i = 0; i < path.Length; i++)
        {
            if (!doc.TryFindDirectChild(current, path[i], out int child))
            {
                failedIndex = i;
                nodeId = current;
                return TomlResolveStatus.Missing;
            }

            var node = doc.GetNode(child);

            if (node.Kind == TomlKind.ArrayOfTables)
            {
                current = LastArrayElement(doc, child);
                continue;
            }

            if (node.Kind == TomlKind.Table || node.Kind == TomlKind.InlineTable)
            {
                current = child;
                continue;
            }

            failedIndex = i;
            actualKind = node.Kind;
            nodeId = current;
            return TomlResolveStatus.NotATable;
        }

        nodeId = current;
        return TomlResolveStatus.Found;
    }

    /// <summary>
    /// Node id of an existing value (tables, inline tables and array-of-tables included), or
    /// -1. An empty path has no value node (the root table is not a value).
    /// </summary>
    public static int ResolveValue(TomlDocument doc, ReadOnlySpan<string> path)
    {
        if (path.Length == 0) return -1;

        int current = 0;
        for (int i = 0; i < path.Length; i++)
        {
            if (!doc.TryFindDirectChild(current, path[i], out int child)) return -1;

            if (i == path.Length - 1) return child;

            var node = doc.GetNode(child);
            if (node.Kind == TomlKind.ArrayOfTables)
            {
                current = LastArrayElement(doc, child);
                continue;
            }

            if (node.Kind == TomlKind.Table || node.Kind == TomlKind.InlineTable)
            {
                current = child;
                continue;
            }

            return -1; // a scalar in the middle of a path: the requested key cannot exist
        }

        return -1;
    }

    /// <summary>
    /// The node id of the last element of an array-of-tables container. A container without
    /// element children is degenerate and addresses itself.
    /// </summary>
    public static int LastArrayElement(TomlDocument doc, int containerId)
    {
        var container = doc.GetNode(containerId);
        if (container.LastChildId >= 0) return container.LastChildId;
        if (container.FirstChildId >= 0) return container.FirstChildId;
        return containerId;
    }

    /// <summary>
    /// True when the node is an inline table or is nested (at any depth) inside one. Used to
    /// reject edits that would try to extend a self-contained inline table.
    /// </summary>
    public static bool HasInlineAncestor(TomlDocument doc, int nodeId)
    {
        int current = nodeId;
        int guard = 0;

        while (current > 0 && guard++ < 4096)
        {
            var node = doc.GetNode(current);
            if (node.Kind == TomlKind.InlineTable) return true;
            current = node.ParentId;
        }

        return false;
    }

    /// <summary>True when the node or any ancestor is an array-of-tables container/element.</summary>
    public static bool HasArrayOfTablesAncestor(TomlDocument doc, int nodeId)
    {
        int current = nodeId;
        int guard = 0;

        while (current > 0 && guard++ < 4096)
        {
            var node = doc.GetNode(current);
            if (node.Kind == TomlKind.ArrayOfTables || (node.Flags & TomlNodeFlags.ArrayElement) != 0)
            {
                return true;
            }
            current = node.ParentId;
        }

        return false;
    }
}
