using System.Buffers;
using System.Text;

namespace Tomlite;

partial class TomlEdit
{
    private Dictionary<int, TomlWriteTable>? _writeRoots;

    /// <summary>Opens a table in this transaction, creating missing plain-table ancestors at commit.</summary>
    public TomlTableWriter Table(params ReadOnlySpan<string> path)
    {
        var table = OpenWriteRoot(0, []);
        foreach (string key in path) table = table.Table(key);
        return new TomlTableWriter(table, 0);
    }

    internal TomlWriteTable OpenWriteRoot(int nodeId, string[] path)
    {
        if (_writeRoots is not null && _writeRoots.TryGetValue(nodeId, out var table)) return table;
        table = new TomlWriteTable(this, _doc, nodeId, path);
        (_writeRoots ??= new()).Add(nodeId, table);
        return table;
    }

    internal void CompleteTableWrites()
    {
        if (_writeRoots is null) return;
        var pending = new List<(TomlWriteTable Table, int At, bool ArrayElement)>();
        foreach (var table in _writeRoots.Values) StageExistingTable(table, pending);
        // All baseline-owned keys must precede newly emitted headers at shared offsets.
        foreach (var (table, at, arrayElement) in pending)
        {
            var buffer = at == _doc.SourceArray.Length ? GetEofBuffer()
                : GetBufferAt(at, TomlPatchBuilder.DetectNewline(_doc.Source, at));
            EmitTable(table, buffer, arrayElement);
        }
    }

    private void StageExistingTable(TomlWriteTable table, List<(TomlWriteTable, int, bool)> pending)
    {
        if (table.Entries is null) return;
        if (_doc.GetNode(table.NodeId).Kind == TomlKind.InlineTable)
        {
            ReplaceNodeValue(table.NodeId, EncodeInlineTable(table));
            return;
        }
        foreach (var entry in table.Entries)
        {
            bool exists = _doc.TryFindDirectChild(table.NodeId, entry.Key, out int oldId);
            switch (entry.Kind)
            {
                case TomlWriteKind.Scalar:
                    UpsertNode(table.NodeId, entry.Key, entry.Encoded!);
                    break;
                case TomlWriteKind.Remove:
                    if (exists) RemoveWriteSubtree(oldId);
                    break;
                case TomlWriteKind.Table:
                    if (entry.Table!.NodeId >= 0) StageExistingTable(entry.Table, pending);
                    else pending.Add((entry.Table, WriteSubtreeEnd(table.NodeId), false));
                    break;
                case TomlWriteKind.TableArray:
                    int at = exists ? WriteSubtreeEnd(oldId) : WriteSubtreeEnd(table.NodeId);
                    if (exists) RemoveWriteSubtree(oldId);
                    if (entry.Tables!.Count == 0) InsertNode(table.NodeId, entry.Key, "[]"u8);
                    else foreach (var element in entry.Tables) pending.Add((element, at, true));
                    break;
            }
        }
    }

    private void EmitTable(TomlWriteTable table, TomlInsertBuffer buffer, bool arrayElement)
    {
        var header = arrayElement ? TomlPatchBuilder.AppendArrayTableHeader(_doc.Source, table.Path)
            : TomlPatchBuilder.AppendTableHeader(_doc.Source, table.Path);
        AppendInsertLine(buffer, header.Line, blankLineBefore: true);
        if (table.Entries is null) return;
        foreach (var entry in table.Entries)
        {
            if (entry.Kind == TomlWriteKind.Scalar)
                AppendInsertLine(buffer, TomlPatchBuilder.EncodeKeyValueLine([entry.Key], entry.Encoded!), false);
            else if (entry.Kind == TomlWriteKind.TableArray && entry.Tables!.Count == 0)
                AppendInsertLine(buffer, TomlPatchBuilder.EncodeKeyValueLine([entry.Key], "[]"u8), false);
        }
        foreach (var entry in table.Entries)
        {
            if (entry.Kind == TomlWriteKind.Table) EmitTable(entry.Table!, buffer, false);
            else if (entry.Kind == TomlWriteKind.TableArray)
                foreach (var element in entry.Tables!) EmitTable(element, buffer, true);
        }
    }

    private byte[] EncodeInlineTable(TomlWriteTable table)
    {
        if (table.NodeId >= 0 && _doc.GetNode(table.NodeId).Kind == TomlKind.InlineTable)
            return EncodePreservingInlineTable(table);
        var values = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (table.NodeId >= 0)
        {
            for (int id = _doc.GetNode(table.NodeId).FirstChildId; id >= 0; id = _doc.GetNode(id).NextSiblingId)
            {
                var node = _doc.GetNode(id);
                string key = Encoding.UTF8.GetString(_doc.Keys.GetSpan(node.NameId));
                values[key] = node.ValueLength > 0 ? _doc.Source.Slice(node.ValueStart, node.ValueLength).ToArray()
                    : EncodeInlineTable(new TomlWriteTable(this, _doc, id, []));
            }
        }
        if (table.Entries is not null)
        {
            foreach (var entry in table.Entries)
            {
                switch (entry.Kind)
                {
                    case TomlWriteKind.Scalar: values[entry.Key] = entry.Encoded!; break;
                    case TomlWriteKind.Remove: values.Remove(entry.Key); break;
                    case TomlWriteKind.Table: values[entry.Key] = EncodeInlineTable(entry.Table!); break;
                    case TomlWriteKind.TableArray:
                        var array = new ArrayBufferWriter<byte>();
                        array.Write("["u8);
                        for (int i = 0; i < entry.Tables!.Count; i++)
                        {
                            if (i > 0) array.Write(", "u8);
                            array.Write(EncodeInlineTable(entry.Tables[i]));
                        }
                        array.Write("]"u8);
                        values[entry.Key] = array.WrittenSpan.ToArray();
                        break;
                }
            }
        }
        var writer = new ArrayBufferWriter<byte>();
        writer.Write("{ "u8);
        int n = 0;
        foreach (var (key, value) in values)
        {
            if (n++ > 0) writer.Write(", "u8);
            writer.Write(TomlPatchBuilder.EncodeKeyValueLine([key], value));
        }
        writer.Write(" }"u8);
        return writer.WrittenSpan.ToArray();
    }

    // Walk only statement-owning containers, not the tokens inside array/inline values.
    private int WriteSubtreeEnd(int nodeId)
    {
        if (nodeId == 0) return _doc.SourceArray.Length;
        int end = 0;
        var stack = new Stack<int>();
        stack.Push(nodeId);
        while (stack.TryPop(out int id))
        {
            var node = _doc.GetNode(id);
            end = Math.Max(end, TomlPatchBuilder.StatementEnd(node));
            if (node.Kind is TomlKind.Table or TomlKind.ArrayOfTables)
                for (int child = node.FirstChildId; child >= 0; child = _doc.GetNode(child).NextSiblingId) stack.Push(child);
        }
        return end;
    }

    private void RemoveWriteSubtree(int nodeId)
    {
        var stack = new Stack<int>();
        stack.Push(nodeId);
        while (stack.TryPop(out int id))
        {
            var node = _doc.GetNode(id);
            if (node.Kind is TomlKind.Table or TomlKind.ArrayOfTables)
            {
                if (node.Kind == TomlKind.Table && node.IsHeaderNode) RemoveWriteStatement(id, node);
                for (int child = node.FirstChildId; child >= 0; child = _doc.GetNode(child).NextSiblingId) stack.Push(child);
            }
            else RemoveWriteStatement(id, node);
        }
    }

    private void RemoveWriteStatement(int id, in NodeEntry node)
    {
        var patch = TomlPatchBuilder.RemoveStatement(_doc.Source, node);
        int suffix = node.ValueLength > 0 ? node.ValueStart + node.ValueLength : node.KeyStart + node.KeyLength;
        int comment = _doc.Source.Slice(suffix, node.StatementStart + node.StatementLength - suffix).IndexOf((byte)'#');
        if (comment >= 0)
        {
            int start = suffix + comment;
            patch = TomlPatch.Replace(patch.Start, patch.Length, _doc.Source[start..TomlPatchBuilder.StatementEnd(node)].ToArray());
        }
        PatchesByTarget[PatchKey.ForNode(id)] = patch;
    }
}

internal enum TomlWriteKind : byte { Scalar, Table, TableArray, Remove }
internal readonly record struct TomlWriteEntry(string Key, TomlWriteKind Kind, byte[]? Encoded = null,
    TomlWriteTable? Table = null, List<TomlWriteTable>? Tables = null);

// Transaction-owned staging only: no model instance or field value is stored as object.
internal sealed class TomlWriteTable(TomlEdit transaction, TomlDocument document, int nodeId, string[] path)
{
    internal TomlEdit Transaction { get; } = transaction;
    internal TomlDocument Document { get; } = document;
    internal int NodeId { get; } = nodeId;
    internal string[] Path { get; } = path;
    internal List<TomlWriteEntry>? Entries { get; private set; }

    internal void Set(TomlWriteEntry entry)
    {
        Entries ??= [];
        for (int i = 0; i < Entries.Count; i++)
            if (string.Equals(Entries[i].Key, entry.Key, StringComparison.Ordinal)) { Entries[i] = entry; return; }
        Entries.Add(entry);
    }

    internal TomlWriteTable Table(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (Entries is not null)
            foreach (var entry in Entries)
                if (entry.Key == key && entry.Kind == TomlWriteKind.Table) return entry.Table!;
        int child = -1;
        if (NodeId >= 0 && Document.TryFindDirectChild(NodeId, key, out child))
        {
            var kind = Document.GetNode(child).Kind;
            if (kind is not (TomlKind.Table or TomlKind.InlineTable))
                throw ThrowHelper.TypeMismatch(Document.GetValuePath(child), TomlKind.Table, kind);
        }
        var table = new TomlWriteTable(Transaction, Document, child, ChildPath(key));
        Set(new(key, TomlWriteKind.Table, Table: table));
        return table;
    }

    internal List<TomlWriteTable> ReplaceTableArray(string key, int count)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (NodeId >= 0 && Document.TryFindDirectChild(NodeId, key, out int id)) TomlTableReader.RequireArray(Document, id);
        var tables = new List<TomlWriteTable>(count);
        string[] path = ChildPath(key);
        for (int i = 0; i < count; i++) tables.Add(new TomlWriteTable(Transaction, Document, -1, path));
        Set(new(key, TomlWriteKind.TableArray, Tables: tables));
        return tables;
    }

    private string[] ChildPath(string key)
    {
        var path = new string[Path.Length + 1];
        Path.CopyTo(path, 0);
        path[^1] = key;
        return path;
    }
}
