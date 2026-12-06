
namespace Tomlite;

// ============================================================================
// TomlNode — the unified access cursor (design doc: 4 core concepts).
//
// One class represents everything a TOML document can contain: a table, an
// inline table, an array, an array of tables, a scalar value, or a MISSING
// path. Python-like navigation:
//
//     doc["database"]["primary"]["port"] = 5432;     // upsert, auto-creates tables
//     int port = doc["database"]["primary"]["port"]; // implicit conversion
//
// Staleness: TomlNode stores a PATH (TomlNodePath) of interleaved key/index
// steps — never node ids. Every access re-resolves against the document's
// current baseline, so handles never go stale.
//
// Missing semantics: indexing an absent key yields a Missing node instead of
// throwing. Reads on Missing return false/default or throw KeyNotFoundException;
// the first WRITE through a Missing node auto-creates the missing plain-table
// ancestors. Reads are mutation-free except for one case: resolving a cursor
// flushes (commits) a pending AppendTable element staged by TomlNode.AppendTable.
//
// Nested containers: key and index steps interleave freely in the path
// ("matrix[1][0]", "a[0].b[2].c", AoT inside AoT, inline tables inside arrays),
// and every step is resolved location-by-location on every access.
// ============================================================================

/// <summary>
/// The unified node cursor: table, array, array-of-tables, scalar or missing path.
/// Obtained via <see cref="TomlDocument.Root"/>, <see cref="TomlDocument.this[string]"/>
/// or nested indexers.
/// </summary>
public sealed partial class TomlNode : IEquatable<TomlNode>
{
    private readonly TomlDocument _document;

    // Interleaved key/index steps from the root to this node. The LAST step being
    // an index makes this an element cursor ("a[2]"); index steps before a key step
    // address tables inside array-of-tables / inline-table elements ("a[0].b").
    // An index step of -1 is the pending AppendTable marker.
    private readonly TomlNodePath _path;

    // Staged writes for a not-yet-committed AppendTable element (null otherwise).
    private readonly TomlPendingElement? _pendingElement;

    /// <summary>Compatibility constructor: pure key steps plus an optional element index.</summary>
    internal TomlNode(TomlDocument document, string[]? steps, bool isElement = false, int elementIndex = 0,
        TomlPendingElement? pendingElement = null)
    {
        _document = document;
        _path = TomlNodePath.FromKeys(steps);
        if (isElement)
        {
            _path = _path.AppendIndex(elementIndex);
        }
        _pendingElement = pendingElement;
    }

    private TomlNode(TomlDocument document, TomlNodePath path, TomlPendingElement? pendingElement = null)
    {
        _document = document;
        _path = path;
        _pendingElement = pendingElement;
    }

    internal TomlDocument Document => _document;

    /// <summary>Flat key steps (index steps skipped); the document flat-path shape.</summary>
    internal string[] PathSteps => _path.ToKeySteps();

    /// <summary>True when the LAST step is an index (element cursor, pending marker included).</summary>
    internal bool IsElement => _path.Length > 0 && _path.Last.IsIndex;

    /// <summary>True when an index step occurs anywhere in the path (mixed key/index levels).</summary>
    internal bool HasElementSteps => _path.HasIndexStep;

    /// <summary>
    /// True for a cursor that stages keys into a not-yet-committed AppendTable element
    /// (marker present, no index navigation after it).
    /// </summary>
    internal bool IsPendingStaging
    {
        get
        {
            if (_pendingElement is null)
            {
                return false;
            }
            int marker = _path.PendingMarkerIndex;
            return marker >= 0 && !_path.HasIndexAfter(marker);
        }
    }

    // ------------------------------------------------------------------
    // State
    // ------------------------------------------------------------------

    /// <summary>True when the node exists in the current document state.</summary>
    public bool Exists => ResolveLoc().Found;

    /// <summary>
    /// The node's kind; <see cref="TomlKind.Missing"/> when the path does not exist.
    /// Scalar-array elements report their own token kind (not the parent array's).
    /// Staging cursors (pending AppendTable) resolve too: the entry flush commits the
    /// element, so both the element and its staged child keys report their real kinds.
    /// </summary>
    public TomlKind Kind
    {
        get
        {
            if (_document is null)
            {
                return TomlKind.Missing;
            }

            var loc = ResolveLoc();
            if (!loc.Found)
            {
                return TomlKind.Missing;
            }

            if (loc.IsSubSpan)
            {
                return TomlNodeArrays.ClassifyArrayElement(loc.Span(_document));
            }

            var kind = _document.GetNode(loc.NodeId).Kind;
            if (kind == TomlKind.Array)
            {
                // An element child of an Array node may carry the parent's kind; the
                // token text is authoritative (a real array always starts with '[').
                var span = loc.Span(_document);
                if (span.IsEmpty || span[0] != (byte)'[')
                {
                    kind = TomlNodeArrays.ClassifyArrayElement(span);
                }
            }
            return kind;
        }
    }

    /// <summary>
    /// Number of direct child keys (tables) or array elements (arrays / arrays of tables).
    /// 0 for scalars and missing nodes.
    /// </summary>
    public int Count
    {
        get
        {
            if (_document is null) return 0;
            return CountAt(ResolveLoc());
        }
    }

    /// <summary>Child count at an already-resolved location (0 when not found).</summary>
    private int CountAt(Loc loc)
    {
        if (!loc.Found)
        {
            return 0;
        }

        if (loc.IsSubSpan)
        {
            // Hook point: sub-span arrays have no node id; token scan is the only source.
            // Counting does not need the element spans: one pass tallies the elements.
            var span = loc.Span(_document);
            return TomlNodeArrays.ClassifyArrayElement(span) == TomlKind.Array
                ? TomlNodeArrays.CountArrayElements(span)
                : 0;
        }

        var node = _document.GetNode(loc.NodeId);
        return node.Kind switch
        {
            // Hook point: compact scalar store + parser index (O(1)/sparse checkpoints).
            TomlKind.Array => CountArrayElements(loc.NodeId, node),
            TomlKind.ArrayOfTables => _document.GetArrayElementCount(loc.NodeId),
            TomlKind.Table or TomlKind.InlineTable => CountChildren(node),
            _ => 0,
        };
    }

    public bool IsTable => Kind is TomlKind.Table or TomlKind.InlineTable;
    public bool IsInlineTable => Kind == TomlKind.InlineTable;
    public bool IsArray => Kind is TomlKind.Array or TomlKind.ArrayOfTables;
    public bool IsScalar => Exists && !IsTable && !IsArray;

    /// <summary>
    /// The raw UTF-8 bytes of the value token exactly as written (quotes/escapes included
    /// for strings). Empty for missing nodes and tables.
    /// </summary>
    public ReadOnlySpan<byte> RawUtf8
    {
        get
        {
            if (_document is null) return default;

            var loc = ResolveLoc();
            return loc.Found ? loc.Span(_document) : default;
        }
    }

    /// <summary>
    /// Original UTF-8 bytes of the blank and comment lines preceding this statement, excluding
    /// a document BOM and the statement's own indentation. Empty for nodes without a statement.
    /// </summary>
    public ReadOnlySpan<byte> LeadingTriviaUtf8
    {
        get
        {
            if (!TryGetStatement(out var node)) return default;

            var source = _document.Source;
            int start = node.LeadingTriviaStart == 0 ? TomlSourceMath.SkipBom(source) : node.LeadingTriviaStart;
            return source[start..node.StatementStart];
        }
    }

    /// <summary>
    /// Original UTF-8 bytes of this statement's trailing comment, including the <c>#</c> but
    /// excluding preceding whitespace and the line terminator. Empty when no such comment exists.
    /// </summary>
    public ReadOnlySpan<byte> TrailingCommentUtf8
    {
        get
        {
            if (!TryGetStatement(out var node)) return default;

            // The key span of a header ends before its closing bracket(s). Starting there,
            // or after the value token, excludes any '#' inside quoted keys or values.
            int start = node.ValueLength > 0 ? node.ValueStart + node.ValueLength : node.KeyStart + node.KeyLength;
            var suffix = _document.Source[start..(node.StatementStart + node.StatementLength)];
            int comment = suffix.IndexOf((byte)'#');
            return comment < 0 ? default : suffix[comment..];
        }
    }

    private bool TryGetStatement(out NodeEntry node)
    {
        var loc = ResolveLoc();
        node = default;
        if (!loc.Found || loc.IsSubSpan || loc.NodeId == 0) return false;

        node = _document.GetNode(loc.NodeId);
        // An array-of-tables header belongs to its indexed element, not the container.
        if (node.IsHeaderNode) return node.Kind != TomlKind.ArrayOfTables;

        // Inline entries have spans for editing but do not own a document statement.
        return node.NameId >= 0 && node.ValueLength > 0 && !TomlPathWalker.HasInlineAncestor(_document, node.ParentId);
    }

    // ------------------------------------------------------------------
    // Resolution
    // ------------------------------------------------------------------

    /// <summary>A resolved node location: either a node id (possibly a compact-store handle) or an absolute sub-span.</summary>
    internal readonly struct Loc
    {
        public readonly TomlDocument Document;
        public readonly int NodeId;      // >= 0: node-backed (compact handles included)
        public readonly int Start;       // absolute offset (sub-span only)
        public readonly int Length;      // sub-span length (>= 0 when IsSubSpan)

        private Loc(TomlDocument doc, int nodeId, int start, int length)
        {
            Document = doc;
            NodeId = nodeId;
            Start = start;
            Length = length;
        }

        public static Loc Node(TomlDocument doc, int nodeId) => new(doc, nodeId, 0, -1);
        public static Loc Sub(TomlDocument doc, int start, int length) => new(doc, -1, start, length);
        public static Loc NotFound => default;

        public bool Found => Document is not null && (NodeId >= 0 || Length > 0);
        public bool IsSubSpan => NodeId < 0 && Length >= 0;

        public ReadOnlySpan<byte> Span(TomlDocument doc)
            => NodeId >= 0
                ? SpanOf(doc, doc.GetNode(NodeId))
                : doc.Source.Slice(Start, Length);

        public int TableNodeId => NodeId;

        private static ReadOnlySpan<byte> SpanOf(TomlDocument doc, NodeEntry node)
            => node.ValueLength > 0 ? doc.Source.Slice(node.ValueStart, node.ValueLength) : default;
    }

    /// <summary>Resolves this cursor's full location against the current baseline.</summary>
    internal Loc ResolveLoc()
    {
        if (_document is null) return Loc.NotFound;
        return ResolvePath(_path, extraIndex: null);
    }

    /// <summary>
    /// Resolves one element access beyond this cursor's path: the full path resolves
    /// first, then a single index step ("arr[2][0]" resolving "[0]" of element "[2]").
    /// </summary>
    internal Loc ResolveElementLoc(int index)
    {
        if (_document is null) return Loc.NotFound;
        return ResolvePath(_path, extraIndex: index);
    }

    /// <summary>
    /// Core step walker: resolves every step of <paramref name="path"/> in order, then
    /// one optional extra index step. Key steps find direct children (descending into
    /// the LAST element of an array of tables — TOML dotted-key semantics); index steps
    /// resolve array elements; a -1 index step addresses the element its pending
    /// AppendTable committed, resolved through the ancestor elements pinned at commit
    /// time (later appends to an ancestor array of tables cannot drift it).
    /// </summary>
    private Loc ResolvePath(TomlNodePath path, int? extraIndex)
    {
        _document.ThrowIfDisposed();

        // Any materialization commits a staged AppendTable element first, so cursors
        // observe committed state (staging cursors re-address the fresh element below).
        _document.FlushPendingElement();

        var loc = Loc.Node(_document, 0); // root
        int total = path.Length + (extraIndex is null ? 0 : 1);
        int start = 0;

        // Pending AppendTable marker: the element this cursor staged, pinned at flush
        // time. The marker's key prefix is NOT resolved with the loop below — the
        // pending element re-walks its container path through the ancestor elements
        // recorded at commit time. The flat prefix would descend into whatever
        // element is newest now, so after an ancestor array of tables grows it either
        // bails out before reaching the marker or hands the marker a foreign container
        // (identity drift); its result is discarded entirely.
        if (_pendingElement is not null)
        {
            int marker = path.PendingMarkerIndex;
            if (marker >= 0)
            {
                int elementId = _pendingElement.ResolveCommittedElementNode(_document);
                if (elementId < 0)
                {
                    return Loc.NotFound;
                }
                loc = Loc.Node(_document, elementId);
                start = marker + 1;
            }
        }

        for (int i = start; i < total; i++)
        {
            var step = i < path.Length ? path[i] : TomlNodeStep.FromIndex(extraIndex!.Value);
            // A negative index reaching the loop is a plain out-of-range lookup: the
            // only pending marker was consumed above, and a cursor that dropped its
            // pending element resolves such a step as missing.
            loc = step.IsIndex ? ResolveElement(loc, step.Index) : ResolveKeyChild(loc, step.Key!);
            if (!loc.Found) return Loc.NotFound;
        }
        return loc;
    }

    /// <summary>
    /// One key step: tables find the direct child; array-of-tables containers descend
    /// into their LAST element first (dotted keys address the newest table). Everything
    /// else (scalars, plain arrays, sub-spans) has no keyed children -> not found, which
    /// the safe-navigation layer turns into a Missing cursor.
    /// </summary>
    private Loc ResolveKeyChild(Loc loc, string key)
    {
        if (!loc.Found || loc.IsSubSpan) return Loc.NotFound;

        int holderId = loc.NodeId;
        var holder = _document.GetNode(holderId);
        if (holder.Kind == TomlKind.ArrayOfTables)
        {
            holderId = TomlPathWalker.LastArrayElement(_document, holderId);
            if (holderId < 0) return Loc.NotFound;
            holder = _document.GetNode(holderId);
        }

        if (holder.Kind is TomlKind.Table or TomlKind.InlineTable
            && _document.TryFindDirectChild(holderId, key, out int child))
        {
            return Loc.Node(_document, child);
        }
        return Loc.NotFound;
    }

    /// <summary>The <paramref name="index"/>-th element of an array / array-of-tables location.</summary>
    private Loc ResolveElement(Loc loc, int index)
    {
        if (!loc.Found || index < 0)
        {
            return Loc.NotFound;
        }

        if (loc.IsSubSpan)
        {
            // Hook point: sub-span arrays have no node id; token scan is the only source.
            // Single-target access does not need the full element list: the scan stops at
            // the requested element.
            var span = loc.Span(_document);
            var kind = TomlNodeArrays.ClassifyArrayElement(span);
            if (kind != TomlKind.Array) return Loc.NotFound;

            if (!TomlNodeArrays.TryScanArrayElementSpan(span, index, out int relStart, out int relLength))
            {
                return Loc.NotFound;
            }
            return Loc.Sub(_document, loc.Start + relStart, relLength);
        }

        var node = _document.GetNode(loc.NodeId);
        if (node.Kind == TomlKind.ArrayOfTables)
        {
            int el = _document.GetArrayElementNode(loc.NodeId, index);
            return el >= 0 ? Loc.Node(_document, el) : Loc.NotFound;
        }
        if (node.Kind == TomlKind.Array)
        {
            // Hook point: O(1)/sparse-checkpoint element index — covers the compact
            // scalar store (virtual handles) and parser-backed element children alike.
            int count = _document.GetArrayElementCount(loc.NodeId);
            if (count > 0)
            {
                int handle = _document.GetArrayElementNode(loc.NodeId, index);
                if (handle < 0) return Loc.NotFound;
                if (handle >= ScalarArrayEntry.HandleFlag)
                {
                    return Loc.Node(_document, handle);
                }
                var element = _document.GetNode(handle);
                if (element.ValueLength > 0)
                {
                    return Loc.Node(_document, handle);
                }
            }
            else if (node.FirstChildId >= 0)
            {
                // Unindexed fallback: parser-backed element child nodes.
                int child = node.FirstChildId;
                int i = 0;
                while (child >= 0 && i < index)
                {
                    child = _document.GetNode(child).NextSiblingId;
                    i++;
                }
                if (child >= 0 && i == index)
                {
                    var el = _document.GetNode(child);
                    if (el.ValueLength > 0)
                    {
                        return Loc.Node(_document, child);
                    }
                }
            }

            // Last resort: text scan of the array token (absolute sub-span). Single-target
            // access does not need the full element list: the scan stops at the requested
            // element.
            var valueSpan = GetArrayValueSpan(node);
            if (!TomlNodeArrays.TryScanArrayElementSpan(valueSpan, index, out int relStart, out int relLength))
            {
                return Loc.NotFound;
            }
            return Loc.Sub(_document, node.ValueStart + relStart, relLength);
        }
        return Loc.NotFound;
    }

    /// <summary>Node id when this location is node-backed; -1 otherwise (sub-spans).</summary>
    internal int ResolveNodeId()
    {
        var loc = ResolveLoc();
        return loc.Found ? loc.NodeId : -1;
    }

    /// <summary>Steps -> node id. Intermediate steps descend through arrays of tables.</summary>
    internal static int ResolveNodeBySteps(TomlDocument document, string[] steps)
    {
        if (steps.Length == 0)
        {
            return 0; // root
        }

        return TomlPathWalker.ResolveValue(document, steps);
    }

    // ------------------------------------------------------------------
    // Count helpers
    // ------------------------------------------------------------------

    private int CountSiblingsFrom(int firstChildId)
    {
        int count = 0;
        for (int child = firstChildId; child >= 0; child = _document.GetNode(child).NextSiblingId)
        {
            count++;
        }
        return count;
    }

    private int CountChildren(NodeEntry node) => CountSiblingsFrom(node.FirstChildId);

    private ReadOnlySpan<byte> GetArrayValueSpan(NodeEntry node)
        => node.ValueLength > 0 ? _document.Source.Slice(node.ValueStart, node.ValueLength) : default;

    /// <summary>
    /// Element count of a node-backed array: the O(1) sparse-checkpoint index first
    /// (compact store + parser index); the sibling chain only when the array is not
    /// indexed (no token scan on this path).
    /// </summary>
    private int CountArrayElements(int arrayId, NodeEntry node)
    {
        int count = _document.GetArrayElementCount(arrayId);
        if (count > 0 || node.FirstChildId < 0)
        {
            return count;
        }
        return CountSiblingsFrom(node.FirstChildId);
    }

    // ------------------------------------------------------------------
    // Child cursor construction (single shared shape for navigation,
    // Entries enumeration and element enumeration)
    // ------------------------------------------------------------------

    /// <summary>Cursor for a child key, preserving index steps already in the path.
    /// The pending element travels with derived cursors too: without it a pending
    /// marker left in the path degrades to an out-of-range index lookup and every
    /// derived cursor of a committed [[element]] would resolve as Missing.</summary>
    internal TomlNode ChildCursor(string key) => new(_document, _path.AppendKey(key), _pendingElement);

    /// <summary>Cursor for an element, preserving index steps already in the path
    /// (including the pending marker, as with <see cref="ChildCursor"/>).</summary>
    internal TomlNode ElementAt(int index) => new(_document, _path.AppendIndex(index), _pendingElement);

    // ------------------------------------------------------------------
    // Equality
    // ------------------------------------------------------------------

    public bool Equals(TomlNode? other)
        => other is not null
           && ReferenceEquals(_document, other._document)
           && ReferenceEquals(_pendingElement, other._pendingElement)
           && _path.StepsEqual(other._path);

    public override bool Equals(object? obj) => obj is TomlNode node && Equals(node);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(_document);
        hash.Add(_pendingElement);
        hash.Add(_path);
        return hash.ToHashCode();
    }

    /// <summary>
    /// Human-readable rendering: decoded text for scalars (strings without quotes),
    /// kind + count for containers, empty for missing nodes. Resolves the cursor's
    /// location exactly once and reads kind/raw text/count from that single result.
    /// </summary>
    public override string ToString()
    {
        if (_document is null)
        {
            return string.Empty;
        }

        var loc = ResolveLoc();
        if (!loc.Found)
        {
            return string.Empty;
        }

        var raw = loc.Span(_document);
        NodeEntry entry = default;
        TomlKind decodeKind = loc.IsSubSpan
            ? TomlNodeArrays.ClassifyArrayElement(raw)
            : (entry = _document.GetNode(loc.NodeId)).Kind;

        // Display kind matches the Kind property: an element child of an Array node may
        // carry the parent's kind; the token text is authoritative (a real array always
        // starts with '[').
        var displayKind = decodeKind;
        if (displayKind == TomlKind.Array && (raw.IsEmpty || raw[0] != (byte)'['))
        {
            displayKind = TomlNodeArrays.ClassifyArrayElement(raw);
        }

        if (displayKind is TomlKind.Table or TomlKind.InlineTable or TomlKind.Array or TomlKind.ArrayOfTables)
        {
            return $"{displayKind}({CountAt(loc)})";
        }

        if (decodeKind == TomlKind.String)
        {
            // Same decode rule as TryGet<string>: trusted (validation-skipping) for
            // node-backed reads over a validated baseline, validating for sub-spans.
            return loc.IsSubSpan
                ? TomlValueDecoder.DecodeString(raw, raw, TomlVersion.Latest)
                : _document.IsBaselineValidated
                    ? TomlValueDecoder.DecodeStringTrusted(raw, (entry.Flags & TomlNodeFlags.EscapeFree) != 0)
                    : TomlValueDecoder.DecodeString(raw, raw, TomlVersion.Latest);
        }

        return System.Text.Encoding.UTF8.GetString(raw);
    }

    public static bool operator ==(TomlNode? left, TomlNode? right) => ReferenceEquals(left, right) || (left is not null && left.Equals(right));
    public static bool operator !=(TomlNode? left, TomlNode? right) => !(left == right);
}

/// <summary>Shared low-level array token scanning (same rules as the parser-side scanner).</summary>
internal static class TomlNodeArrays
{
    private static bool IsTomlWhitespace(byte b)
        => b == (byte)' ' || b == (byte)'\t' || b == (byte)'\n' || b == (byte)'\r';

    /// <summary>
    /// Span of the <paramref name="index"/>-th element of an array token, scanned in a single
    /// pass that stops at the requested element. Single-target access does not need the full
    /// element list, so no list is materialized; false when the token has no such element.
    /// </summary>
    internal static bool TryScanArrayElementSpan(ReadOnlySpan<byte> span, int index, out int start, out int length)
    {
        if (index < 0)
        {
            start = 0;
            length = 0;
            return false;
        }
        int seen = WalkElementSpans(span, index, out start, out length);
        return seen > index;
    }

    /// <summary>
    /// Element count of an array token in a single pass; counting tallies elements without
    /// materializing their spans.
    /// </summary>
    internal static int CountArrayElements(ReadOnlySpan<byte> span)
        => WalkElementSpans(span, -1, out _, out _);

    /// <summary>
    /// Zero-allocation single-pass walk over an array token's element spans, with the same
    /// token rules and traversal order as the parser-side scanner: quoted strings skip their
    /// separators, nested brackets/braces raise depth, comments end at the newline, and empty
    /// elements are skipped. Stops as soon as the element at <paramref name="targetIndex"/> is
    /// committed (negative: never stop); returns how many elements were committed.
    /// </summary>
    private static int WalkElementSpans(ReadOnlySpan<byte> text, int targetIndex, out int targetStart, out int targetLength)
    {
        int seen = 0;
        int start = 0;
        int length = 0;

        // Commits one element span in scan order; true when it was the requested element,
        // so the caller can stop instead of scanning the rest of the token.
        bool Commit(int elementStart, int elementEnd)
        {
            if (elementStart >= 0 && elementEnd > elementStart)
            {
                if (seen == targetIndex)
                {
                    start = elementStart;
                    length = elementEnd - elementStart;
                }
                seen++;
            }
            return targetIndex >= 0 && seen > targetIndex;
        }

        int i = 0;
        int n = text.Length;

        while (i < n && IsTomlWhitespace(text[i]))
        {
            i++;
        }

        if (i >= n || text[i] != (byte)'[')
        {
            // Not an array token: the whole (trimmed) text is one element.
            int s = 0;
            int e = n;
            while (s < e && IsTomlWhitespace(text[s])) s++;
            while (e > s && IsTomlWhitespace(text[e - 1])) e--;
            Commit(s, e);
            targetStart = start;
            targetLength = length;
            return seen;
        }

        i++; // past '['

        int depth = 0;
        int elementStart = -1;
        int elementEnd = -1;
        bool done = false;

        while (i < n)
        {
            byte b = text[i];

            if (b == (byte)']' && depth == 0)
            {
                Commit(elementStart, elementEnd);
                done = true;
                break;
            }

            if (b == (byte)',' && depth == 0)
            {
                if (Commit(elementStart, elementEnd))
                {
                    done = true;
                    break;
                }
                elementStart = -1;
                elementEnd = -1;
                i++;
                continue;
            }

            if (b == (byte)'#')
            {
                while (i < n && text[i] != (byte)'\n' && text[i] != (byte)'\r')
                {
                    i++;
                }
                continue;
            }

            if (b == (byte)'"' || b == (byte)'\'')
            {
                if (elementStart < 0)
                {
                    elementStart = i;
                }
                i = TomlSourceMath.SkipStringLiteral(text, i);
                elementEnd = i;
                continue;
            }

            if (b == (byte)'[' || b == (byte)'{')
            {
                depth++;
                if (elementStart < 0)
                {
                    elementStart = i;
                }
                i++;
                elementEnd = i;
                continue;
            }

            if (b == (byte)']' || b == (byte)'}')
            {
                depth--;
                i++;
                elementEnd = i;
                continue;
            }

            if (!IsTomlWhitespace(b))
            {
                if (elementStart < 0)
                {
                    elementStart = i;
                }
                elementEnd = i + 1;
            }

            i++;
        }

        if (!done)
        {
            Commit(elementStart, elementEnd);
        }

        targetStart = start;
        targetLength = length;
        return seen;
    }

    /// <summary>
    /// Best-effort kind inference for a single array element token. The document has already
    /// been validated by the parser, so this only has to distinguish well-formed lexemes.
    /// </summary>
    internal static TomlKind ClassifyArrayElement(ReadOnlySpan<byte> token)
    {
        if (token.IsEmpty)
        {
            return TomlKind.None;
        }

        byte first = token[0];

        if (first == (byte)'"')
        {
            return TomlKind.String;
        }
        if (first == (byte)'\'')
        {
            return TomlKind.String;
        }
        if (first == (byte)'[')
        {
            return TomlKind.Array;
        }
        if (first == (byte)'{')
        {
            return TomlKind.InlineTable;
        }

        if (token.SequenceEqual("true"u8) || token.SequenceEqual("false"u8))
        {
            return TomlKind.Boolean;
        }

        if (token.SequenceEqual("inf"u8) || token.SequenceEqual("+inf"u8) || token.SequenceEqual("-inf"u8)
            || token.SequenceEqual("nan"u8) || token.SequenceEqual("+nan"u8) || token.SequenceEqual("-nan"u8))
        {
            return TomlKind.Float;
        }

        if (HasDateShape(token))
        {
            return ClassifyDateKind(token);
        }

        if (HasTimeShape(token))
        {
            return TomlKind.LocalTime;
        }

        return ClassifyNumberKind(token);
    }

    private static bool HasDateShape(ReadOnlySpan<byte> token)
        => token.Length >= 10
           && IsAsciiDigit(token[0]) && IsAsciiDigit(token[1]) && IsAsciiDigit(token[2]) && IsAsciiDigit(token[3])
           && token[4] == (byte)'-';

    private static bool HasTimeShape(ReadOnlySpan<byte> token)
        => token.Length >= 5
           && IsAsciiDigit(token[0]) && IsAsciiDigit(token[1])
           && token[2] == (byte)':'
           && IsAsciiDigit(token[3]) && IsAsciiDigit(token[4]);

    private static TomlKind ClassifyDateKind(ReadOnlySpan<byte> token)
    {
        int separator = 10;
        if (token.Length <= separator
            || (token[separator] != (byte)'T' && token[separator] != (byte)'t' && token[separator] != (byte)' '))
        {
            return TomlKind.LocalDate;
        }

        for (int i = separator + 1; i < token.Length; i++)
        {
            byte b = token[i];
            if (b == (byte)'Z' || b == (byte)'z' || b == (byte)'+' || b == (byte)'-')
            {
                return TomlKind.OffsetDateTime;
            }
        }

        return TomlKind.LocalDateTime;
    }

    private static TomlKind ClassifyNumberKind(ReadOnlySpan<byte> token)
    {
        int i = 0;
        if (i < token.Length && (token[i] == (byte)'+' || token[i] == (byte)'-'))
        {
            i++;
        }

        // Radix prefixes contain hex digits that would otherwise look like an exponent marker.
        if (i + 1 < token.Length && token[i] == (byte)'0'
            && (token[i + 1] == (byte)'x' || token[i + 1] == (byte)'o' || token[i + 1] == (byte)'b'))
        {
            return TomlKind.Integer;
        }

        foreach (byte b in token)
        {
            if (b == (byte)'.' || b == (byte)'e' || b == (byte)'E')
            {
                return TomlKind.Float;
            }
        }

        return TomlKind.Integer;
    }

    private static bool IsAsciiDigit(byte b) => b >= (byte)'0' && b <= (byte)'9';
}
