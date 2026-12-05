using System.Buffers;
using System.Text;

namespace Tomlite;

partial class TomlEdit
{
    // Inline edits are composed against one immutable token. Only member/value spans and
    // structural commas are changed; gaps (including TOML 1.1 comments) stay byte-for-byte.
    private byte[] EncodePreservingInlineTable(TomlWriteTable table)
    {
        var host = _doc.GetNode(table.NodeId);
        int end = host.ValueStart + host.ValueLength;
        if (table.Entries is null) return _doc.Source[host.ValueStart..end].ToArray();
        var physical = new List<(int Id, string Key)>();
        CollectInlineStatements(table.NodeId, null, physical);
        physical.Sort((a, b) => _doc.GetNode(a.Id).StatementStart.CompareTo(_doc.GetNode(b.Id).StatementStart));
        var removed = new HashSet<string>(StringComparer.Ordinal);
        var added = new List<(string Key, byte[] Value)>();
        var edits = new List<TomlPatch>();
        foreach (var entry in table.Entries)
        {
            if (entry.Kind == TomlWriteKind.Remove) { removed.Add(entry.Key); continue; }
            byte[] encoded;
            if (entry.Kind == TomlWriteKind.Scalar) encoded = entry.Encoded!;
            else if (entry.Kind == TomlWriteKind.Table) encoded = EncodeInlineTable(entry.Table!);
            else
            {
                var array = new ArrayBufferWriter<byte>();
                array.Write("["u8);
                for (int i = 0; i < entry.Tables!.Count; i++)
                {
                    if (i > 0) array.Write(", "u8);
                    array.Write(EncodeInlineTable(entry.Tables[i]));
                }
                array.Write("]"u8);
                encoded = array.WrittenSpan.ToArray();
            }
            if (_doc.TryFindDirectChild(table.NodeId, entry.Key, out int id) && _doc.GetNode(id).ValueLength > 0)
            {
                var old = _doc.GetNode(id);
                edits.Add(TomlPatch.Replace(old.ValueStart, old.ValueLength, encoded));
            }
            else
            {
                // A dotted-key group may occupy several entries; replace that group with
                // one equivalent nested value without deleting any inter-entry comments.
                removed.Add(entry.Key);
                added.Add((entry.Key, encoded));
            }
        }
        int last = -1;
        foreach (var (id, key) in physical) if (!removed.Contains(key)) last = id;
        bool lastHasComma = false;
        foreach (var (id, key) in physical)
        {
            var node = _doc.GetNode(id);
            int valueEnd = node.ValueStart + node.ValueLength;
            int comma = SkipInlineGap(_doc.SourceArray, valueEnd, end - 1);
            bool hasComma = comma < end - 1 && _doc.Source[comma] == (byte)',';
            bool remove = removed.Contains(key);
            if (remove) edits.Add(TomlPatch.Delete(node.StatementStart, valueEnd - node.StatementStart));
            if (hasComma && (remove || (id == last && added.Count == 0 && removed.Count > 0)))
                edits.Add(TomlPatch.Delete(comma, 1));
            else if (id == last) lastHasComma = hasComma;
        }
        if (added.Count > 0)
        {
            if (last >= 0 && !lastHasComma)
            {
                var node = _doc.GetNode(last);
                edits.Add(TomlPatch.Insert(node.ValueStart + node.ValueLength, ","u8.ToArray()));
            }
            var addition = new ArrayBufferWriter<byte>();
            addition.Write(" "u8);
            for (int i = 0; i < added.Count; i++)
            {
                if (i > 0) addition.Write(", "u8);
                addition.Write(TomlPatchBuilder.EncodeKeyValueLine([added[i].Key], added[i].Value));
            }
            addition.Write(" "u8);
            edits.Add(TomlPatch.Insert(end - 1, addition.WrittenSpan.ToArray()));
        }
        edits.Sort(static (a, b) => { int order = a.Start.CompareTo(b.Start); return order != 0 ? order : a.Length.CompareTo(b.Length); });
        var result = new ArrayBufferWriter<byte>(host.ValueLength);
        int cursor = host.ValueStart;
        foreach (var edit in edits)
        {
            if (edit.Start < cursor) throw new TomlUnsupportedEditException("Overlapping inline-table binding edits.");
            result.Write(_doc.Source[cursor..edit.Start]);
            result.Write(edit.NewBytes);
            cursor = edit.Start + edit.Length;
        }
        result.Write(_doc.Source[cursor..end]);
        return result.WrittenSpan.ToArray();
    }

    private void CollectInlineStatements(int parentId, string? owner, List<(int Id, string Key)> statements)
    {
        for (int id = _doc.GetNode(parentId).FirstChildId; id >= 0; id = _doc.GetNode(id).NextSiblingId)
        {
            var node = _doc.GetNode(id);
            string key = owner ?? Encoding.UTF8.GetString(_doc.Keys.GetSpan(node.NameId));
            if (node.ValueLength > 0) statements.Add((id, key));
            else if (node.Kind == TomlKind.Table) CollectInlineStatements(id, key, statements);
        }
    }
}
