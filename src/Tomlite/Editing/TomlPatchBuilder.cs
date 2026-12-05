using System.Text;

namespace Tomlite;

/// <summary>
/// The result of planning one insertion: the absolute insertion offset and the
/// (terminator-free) line bytes that must be written there.
/// </summary>
internal readonly struct TomlStatementInsertion
{
    public readonly int At;
    public readonly byte[] Line;

    public TomlStatementInsertion(int at, byte[] line)
    {
        At = at;
        Line = line;
    }
}

/// <summary>
/// Pure, side-effect-free patch computation for the editing engine
/// (contract §4). Every helper only reads the baseline source / node index and
/// returns bytes or an insertion descriptor; nothing here mutates a document.
/// </summary>
internal static class TomlPatchBuilder
{
    internal static readonly byte[] LfNewline = { (byte)'\n' };
    internal static readonly byte[] CrlfNewline = { (byte)'\r', (byte)'\n' };

    private const int NewlineProbeRadius = 512;

    // ------------------------------------------------------------------
    // Replace / remove
    // ------------------------------------------------------------------

    /// <summary>I02: replaces exactly the value token range, leaving every other byte untouched.</summary>
    public static TomlPatch ScalarReplace(in NodeEntry node, TomlValue value)
    {
        if (node.ValueLength <= 0)
        {
            throw ThrowHelper.UnsupportedEdit(
                "The selected node has no value token to replace (only table headers can lack one).");
        }

        return TomlPatch.Replace(node.ValueStart, node.ValueLength, TomlValueEncoder.EncodeValue(value));
    }

    /// <summary>
    /// Removes the whole statement line: its indentation, trailing comment and line
    /// terminator. Standalone comment lines above live in <c>LeadingTrivia</c> and are
    /// therefore preserved (contract §4 "Remove").
    /// </summary>
    public static TomlPatch RemoveStatement(ReadOnlySpan<byte> source, in NodeEntry node)
    {
        if (node.StatementLength <= 0)
        {
            throw ThrowHelper.UnsupportedEdit("The selected node has no standalone statement line to remove.");
        }

        // NodeEntry permits the line indentation to live in either the statement span or the
        // leading trivia. Extend backwards over spaces/tabs so no whitespace-only line remains,
        // but never past a preceding comment or blank line.
        int start = node.StatementStart;
        while (start > node.LeadingTriviaStart && start > 0
               && (source[start - 1] == (byte)' ' || source[start - 1] == (byte)'\t'))
        {
            start--;
        }

        int end = StatementEnd(node);
        if (end > source.Length) end = source.Length;
        if (end <= start)
        {
            throw ThrowHelper.UnsupportedEdit("The selected statement has an empty byte range.");
        }

        return TomlPatch.Delete(start, end - start);
    }

    // ------------------------------------------------------------------
    // Insertion planning
    // ------------------------------------------------------------------

    /// <summary>Plans a plain <c>[a.b]</c> header appended at the very end of the document.</summary>
    public static TomlStatementInsertion AppendTableHeader(ReadOnlySpan<byte> source, ReadOnlySpan<string> headerSegments)
    {
        byte[] key = TomlValueEncoder.EncodeKey(headerSegments);
        var line = new byte[key.Length + 2];
        line[0] = (byte)'[';
        key.CopyTo(line, 1);
        line[^1] = (byte)']';
        return new TomlStatementInsertion(source.Length, line);
    }

    /// <summary>Plans an array-of-tables <c>[[a.b]]</c> header appended at the very end of the document.</summary>
    public static TomlStatementInsertion AppendArrayTableHeader(ReadOnlySpan<byte> source, ReadOnlySpan<string> headerSegments)
    {
        byte[] key = TomlValueEncoder.EncodeKey(headerSegments);
        var line = new byte[key.Length + 4];
        line[0] = (byte)'[';
        line[1] = (byte)'[';
        key.CopyTo(line, 2);
        line[^2] = (byte)']';
        line[^1] = (byte)']';
        return new TomlStatementInsertion(source.Length, line);
    }

    /// <summary>Encodes a <c>key = value</c> line without its line terminator.</summary>
    public static byte[] EncodeKeyValueLine(ReadOnlySpan<string> keySegments, TomlValue value)
        => EncodeKeyValueLine(keySegments, TomlValueEncoder.EncodeValue(value));

    public static byte[] EncodeKeyValueLine(ReadOnlySpan<string> keySegments, ReadOnlySpan<byte> encoded)
    {
        byte[] key = TomlValueEncoder.EncodeKey(keySegments);
        var line = new byte[key.Length + 3 + encoded.Length];
        key.CopyTo(line, 0);
        " = "u8.CopyTo(line.AsSpan(key.Length));
        encoded.CopyTo(line.AsSpan(key.Length + 3));
        return line;
    }

    /// <summary>
    /// The absolute offset for a new root-table key: the first header's leading-trivia start,
    /// or EOF when the document has no header at all.
    /// </summary>
    public static int RootInsertionPoint(TomlDocument doc, ReadOnlySpan<byte> source)
    {
        int headerId = FindFirstHeaderNode(doc);
        if (headerId < 0)
        {
            return source.Length;
        }

        var header = doc.GetNode(headerId);
        int at = header.LeadingTriviaStart >= 0 ? header.LeadingTriviaStart : header.StatementStart;

        // A UTF-8 BOM must remain the first bytes of the document.
        if (at <= 0 && source.Length >= 3 && source[0] == 0xEF && source[1] == 0xBB && source[2] == 0xBF)
        {
            at = 3;
        }

        return Math.Clamp(at, 0, source.Length);
    }

    /// <summary>
    /// The node whose statement end is the insertion point for a new key of
    /// <paramref name="tableNodeId"/>: the last own statement of the table (dotted-key
    /// sub-statements included), never a nested header's content.
    /// </summary>
    /// <exception cref="TomlUnsupportedEditException">The table has no statement to anchor to.</exception>
    public static int FindTableTailNode(TomlDocument doc, int tableNodeId)
    {
        int best = -1;
        int bestEnd = -1;

        var anchor = doc.GetNode(tableNodeId);
        if (anchor.StatementLength > 0)
        {
            best = tableNodeId;
            bestEnd = StatementEnd(anchor);
        }

        int budget = doc.ParseResult.NodeCount + 1;
        FindLastStatementEnd(doc, tableNodeId, ref best, ref bestEnd, ref budget, depth: 0);

        if (best < 0)
        {
            // An array-of-tables element without its own statement span: the container's
            // header line is the closest anchor (we always resolve to the last element).
            var parent = anchor.ParentId;
            if (parent > 0)
            {
                var container = doc.GetNode(parent);
                if (container.Kind == TomlKind.ArrayOfTables && container.StatementLength > 0)
                {
                    return parent;
                }
            }

            throw ThrowHelper.UnsupportedEdit(
                $"Cannot insert into table '{doc.GetValuePath(tableNodeId)}': it has no explicit statement to insert after.");
        }

        return best;
    }

    /// <summary>
    /// The dotted-key prefix re-emitted in front of a new key inserted into
    /// <paramref name="parentId"/>: empty for a table that owns a header (a bare key lands
    /// in the right place), the <c>a.b</c> names of dotted-key tables otherwise. Callers
    /// append the new key segment themselves. A pure function of the baseline parent chain,
    /// so transaction callers may cache it per parent id instead of re-walking the chain
    /// for every staged insert.
    /// </summary>
    /// <exception cref="TomlUnsupportedEditException">The parent is inline, or only implied by a deeper header.</exception>
    public static string[] RelativeKeyPrefix(TomlDocument doc, int parentId)
    {
        if (parentId <= 0)
        {
            return Array.Empty<string>();
        }

        var parts = new List<string>();
        int current = parentId;
        int guard = 0;

        while (current > 0 && guard++ < 4096)
        {
            var node = doc.GetNode(current);

            if (node.Kind == TomlKind.InlineTable)
            {
                throw ThrowHelper.UnsupportedEdit("Inline tables are self-contained and cannot be extended with new keys.");
            }

            if (node.Kind != TomlKind.Table && node.Kind != TomlKind.ArrayOfTables)
            {
                throw ThrowHelper.UnsupportedEdit("The insertion parent is not a table.");
            }

            if (node.IsHeaderNode)
            {
                break; // this table owns a section; a bare key lands in the right place
            }

            if ((node.Flags & TomlNodeFlags.DottedKeyTable) == 0)
            {
                throw ThrowHelper.UnsupportedEdit(
                    $"Cannot insert into table '{doc.GetValuePath(current)}': it is only implied by a deeper " +
                    "header, so it has no section that a bare key could be written into.");
            }

            if (node.NameId >= 0)
            {
                parts.Add(Encoding.UTF8.GetString(doc.Keys.GetSpan(node.NameId)));
            }

            current = node.ParentId;
        }

        parts.Reverse();
        return parts.ToArray();
    }

    // ------------------------------------------------------------------
    // Node / newline helpers
    // ------------------------------------------------------------------

    /// <summary>End of the statement including its line terminator (0-length terminator at EOF).</summary>
    public static int StatementEnd(in NodeEntry node)
    {
        int end = node.StatementStart + node.StatementLength;
        if (node.NewlineStart >= 0 && node.NewlineStart + node.NewlineLength > end)
        {
            end = node.NewlineStart + node.NewlineLength;
        }
        return end;
    }

    /// <summary>The header node with the smallest statement start, or -1.</summary>
    public static int FindFirstHeaderNode(TomlDocument doc)
    {
        int best = -1;
        int bestStart = int.MaxValue;
        int count = doc.ParseResult.NodeCount;

        for (int id = 1; id < count; id++)
        {
            var node = doc.GetNode(id);
            if (!node.IsHeaderNode || node.StatementStart < 0) continue;

            if (node.StatementStart < bestStart)
            {
                bestStart = node.StatementStart;
                best = id;
            }
        }

        return best;
    }

    /// <summary>Newline style of the region around <paramref name="around"/>: CRLF when it dominates.</summary>
    public static byte[] DetectNewline(ReadOnlySpan<byte> source, int around)
    {
        int start = Math.Max(0, around - NewlineProbeRadius);
        int end = Math.Min(source.Length, around + NewlineProbeRadius);

        int crlf = 0;
        int lf = 0;
        for (int i = start; i < end; i++)
        {
            if (source[i] != (byte)'\n') continue;
            if (i > 0 && source[i - 1] == (byte)'\r') crlf++;
            else lf++;
        }

        return crlf > lf ? CrlfNewline : LfNewline;
    }

    private static void FindLastStatementEnd(
        TomlDocument doc,
        int parentId,
        ref int bestNode,
        ref int bestEnd,
        ref int budget,
        int depth)
    {
        // Same rule as TomlEdit's entry-end walk: the cap matches the parser's hard
        // depth limit, so a parsed document never reaches it — hitting it means a
        // corrupted node index and must fail loudly, not plan a truncated insertion point.
        if (depth > TomlDepthLimits.MaxParseDepthHardLimit)
        {
            throw ThrowHelper.UnsupportedEdit(
                $"Internal error: statement-end walk exceeded the parse depth limit of " +
                $"{TomlDepthLimits.MaxParseDepthHardLimit}; the node index is corrupted.");
        }

        if (--budget < 0) return;

        int count = doc.ParseResult.NodeCount;
        int child = doc.GetNode(parentId).FirstChildId;
        int guard = 0;

        while (child >= 0 && guard++ <= count + 1)
        {
            var node = doc.GetNode(child);

            // Nested sections are physically later than this table's own keys; never let
            // them move the insertion point past the next header.
            if (!node.IsHeaderNode)
            {
                int end = StatementEnd(node);
                if (end > bestEnd)
                {
                    bestEnd = end;
                    bestNode = child;
                }

                // Table-only descent (C-F2 audit). ArrayOfTables containers are header
                // nodes — IsHeaderNode is unconditionally true for that kind, because
                // only InlineTable ever carries the Inline flag — so this walk never
                // enters one: each AoT element owns its own statement region and an
                // insertion into it anchors to the element node itself, never through
                // the container.
                //
                // Invariant: the only descendable edges are non-header Table nodes
                // (dotted-key and header-implied intermediates), exactly the edges the
                // parser counts toward the depth limit, so any legally parsed document
                // keeps this walk below the Internal-error cap at the top of this
                // method. Nested AoT breaks that ratio: one header segment adds two
                // tree edges (container, then element), so opening descent into
                // ArrayOfTables here or in TomlEdit's WalkEntryEnds would let a legal
                // ~257-level nested-AoT document trip the cap, whose "corrupted node
                // index" reading would then be wrong. Re-derive the cap semantics before
                // ever allowing that descent.
                if (node.Kind == TomlKind.Table)
                {
                    FindLastStatementEnd(doc, child, ref bestNode, ref bestEnd, ref budget, depth + 1);
                }
            }

            child = node.NextSiblingId;
        }
    }
}

/// <summary>
/// Collects the lines that a transaction wants to insert at one absolute offset (several adds
/// to the same table, a new header followed by keys, ...) so they become one ordered,
/// non-overlapping insertion patch.
/// <para>
/// Lines stay editable until commit: a later <c>Set</c> on a key that was added in the same
/// transaction rewrites the buffered line, and a later <c>Remove</c> deactivates it. Rendering
/// happens once, at commit, and reproduces the source's newline style plus exactly the blank
/// lines the contract asks for (and the missing terminator at EOF).
/// </para>
/// </summary>
internal sealed class TomlInsertBuffer
{
    private readonly List<BufferedLine> _lines = new();
    private int _lastLine = -1;
    private readonly int _at;
    private readonly byte[] _newline;
    private readonly bool _anyContentBefore;
    private readonly bool _atLineStart;
    private readonly bool _lastLineEmpty;

    public TomlInsertBuffer(ReadOnlySpan<byte> source, int at, byte[] newline)
    {
        _at = at;
        _newline = newline;

        bool bomOnly = at == 3
            && source.Length >= 3
            && source[0] == 0xEF && source[1] == 0xBB && source[2] == 0xBF;
        bool emptyDocument = at == 0 || bomOnly;

        _anyContentBefore = !emptyDocument;
        _atLineStart = emptyDocument || at <= 0 || source[at - 1] == (byte)'\n';
        _lastLineEmpty = ComputeLastLineEmpty(source, at, emptyDocument, _atLineStart);
    }

    /// <summary>Appends one line and returns its handle for later rewrite/deactivation.</summary>
    public int AppendLine(byte[] text, bool blankLineBefore)
        => InsertLineAfter(_lastLine, text, blankLineBefore);

    /// <summary>Inserts without moving existing handles, so staged rewrites and removals stay valid.</summary>
    public int InsertLineAfter(int afterIndex, byte[] text, bool blankLineBefore)
    {
        if ((uint)afterIndex >= (uint)_lines.Count && !(afterIndex == -1 && _lines.Count == 0))
        {
            throw new ArgumentOutOfRangeException(nameof(afterIndex));
        }

        int index = _lines.Count;
        int next = -1;
        if (afterIndex >= 0)
        {
            var previous = _lines[afterIndex];
            next = previous.Next;
            previous.Next = index;
            _lines[afterIndex] = previous;
        }
        _lines.Add(new BufferedLine { Bytes = text, BlankLineBefore = blankLineBefore, Active = true, Next = next });
        if (afterIndex == _lastLine) _lastLine = index;
        return index;
    }

    public void UpdateLine(int index, byte[] text)
    {
        if ((uint)index >= (uint)_lines.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        var line = _lines[index];
        line.Bytes = text;
        line.Active = true;
        _lines[index] = line;
    }

    /// <summary>Drops a line that a later operation cancelled (e.g. Add followed by Remove).</summary>
    public void DeactivateLine(int index)
    {
        if ((uint)index >= (uint)_lines.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        var line = _lines[index];
        line.Active = false;
        _lines[index] = line;
    }

    /// <summary>Builds the single insertion patch, or returns false when every line was cancelled.</summary>
    /// <remarks>
    /// Renders in two passes over the same state machine (length, then write) so the output
    /// lands in ONE exact-size allocation: no <c>List&lt;byte&gt;</c> growth and no final
    /// <c>ToArray</c> copy. The separator conditions live in <see cref="RenderState"/>,
    /// which both passes share.
    /// </remarks>
    public bool TryBuildPatch(out TomlPatch patch)
    {
        patch = default;

        var state = new RenderState(_anyContentBefore, _atLineStart, _lastLineEmpty);

        // Pass 1: exact rendered length.
        int total = 0;
        for (int index = _lines.Count > 0 ? 0 : -1; index >= 0; index = _lines[index].Next)
        {
            var line = _lines[index];
            if (!line.Active) continue;

            total += _newline.Length * (1 + state.SeparatorNewlines(line.BlankLineBefore))
                     + line.Bytes.Length;
            state = state.AfterLine();
        }

        if (total == 0)
        {
            return false;
        }

        // Pass 2: sequential writes into the exact-size buffer. The state restarts from the
        // buffer's initial values so both passes see identical separator conditions.
        state = new RenderState(_anyContentBefore, _atLineStart, _lastLineEmpty);
        var bytes = new byte[total];
        int write = 0;
        for (int index = _lines.Count > 0 ? 0 : -1; index >= 0; index = _lines[index].Next)
        {
            var line = _lines[index];
            if (!line.Active) continue;

            for (int i = 0; i < state.SeparatorNewlines(line.BlankLineBefore); i++)
            {
                Buffer.BlockCopy(_newline, 0, bytes, write, _newline.Length);
                write += _newline.Length;
            }

            Buffer.BlockCopy(line.Bytes, 0, bytes, write, line.Bytes.Length);
            write += line.Bytes.Length;

            Buffer.BlockCopy(_newline, 0, bytes, write, _newline.Length);
            write += _newline.Length;

            state = state.AfterLine();
        }

        patch = TomlPatch.Insert(_at, bytes);
        return true;
    }

    private static bool ComputeLastLineEmpty(ReadOnlySpan<byte> source, int at, bool emptyDocument, bool atLineStart)
    {
        if (emptyDocument) return true;
        if (!atLineStart) return false;

        int before = at - 2; // source[at - 1] is the '\n' that starts our line
        if (before >= 0 && source[before] == (byte)'\r') before--;
        return before < 0 || source[before] == (byte)'\n';
    }

    /// <summary>
    /// The mutable render context shared by the length and write passes of
    /// <see cref="TryBuildPatch"/>: whether content precedes the insertion point, whether
    /// that content ends at a line start, and whether that last line is blank.
    /// </summary>
    private struct RenderState
    {
        private bool _anyContentBefore;
        private bool _atLineStart;
        private bool _lastLineEmpty;

        public RenderState(bool anyContentBefore, bool atLineStart, bool lastLineEmpty)
        {
            _anyContentBefore = anyContentBefore;
            _atLineStart = atLineStart;
            _lastLineEmpty = lastLineEmpty;
        }

        /// <summary>Separator newlines required before one active line in the current state.</summary>
        public readonly int SeparatorNewlines(bool blankLineBefore)
        {
            int count = 0;
            // A document that does not end in a terminator needs one before new content.
            if (_anyContentBefore && !_atLineStart) count++;
            if (_anyContentBefore && blankLineBefore && !_lastLineEmpty) count++;
            return count;
        }

        /// <summary>The state after one active line: content exists, at a line start that is not blank.</summary>
        public RenderState AfterLine() => new(anyContentBefore: true, atLineStart: true, lastLineEmpty: false);
    }

    private struct BufferedLine
    {
        public byte[] Bytes;
        public bool BlankLineBefore;
        public bool Active;
        public int Next;
    }
}
