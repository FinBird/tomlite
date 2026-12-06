using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Tomlite;

/// <summary>
/// One decoded segment of a key expression: the raw source span (quotes included) plus the
/// interned id of the decoded key (quotes removed, escapes resolved).
/// </summary>
internal readonly struct KeyInfo
{
    public KeyInfo(int start, int length, int nameId, bool quoted)
    {
        Start = start;
        Length = length;
        NameId = nameId;
        Quoted = quoted;
    }

    /// <summary>Absolute offset of the raw segment (including quotes).</summary>
    public int Start { get; }

    /// <summary>Raw byte length of the segment (including quotes).</summary>
    public int Length { get; }

    /// <summary>Interned id of the decoded key in the shared <see cref="TomlKeyTable"/>.</summary>
    public int NameId { get; }

    /// <summary>True when the segment was written as a quoted string.</summary>
    public bool Quoted { get; }

    public static KeyInfo None => new(-1, -1, -1, false);
}

/// <summary>
/// Statement-level spans attached to a node (see <see cref="NodeEntry"/>). For synthetic nodes
/// (implicit tables, dotted-key intermediates) some fields are intentionally left at zero.
/// </summary>
internal readonly struct StatementSpans
{
    public StatementSpans(
        int statementStart,
        int statementLength,
        int newlineStart,
        int newlineLength,
        int leadingTriviaStart,
        int leadingTriviaLength)
    {
        StatementStart = statementStart;
        StatementLength = statementLength;
        NewlineStart = newlineStart;
        NewlineLength = newlineLength;
        LeadingTriviaStart = leadingTriviaStart;
        LeadingTriviaLength = leadingTriviaLength;
    }

    public int StatementStart { get; }
    public int StatementLength { get; }
    public int NewlineStart { get; }
    public int NewlineLength { get; }
    public int LeadingTriviaStart { get; }
    public int LeadingTriviaLength { get; }

    public static StatementSpans Empty => default;
}

/// <summary>
/// Builds the flat <see cref="NodeEntry"/> tree while enforcing TOML table/key semantics
/// (duplicate keys, table redefinition, dotted-key/dotted-table rules, inline-table closure,
/// array-of-tables typing) and the parser's resource limits.
/// </summary>
/// <remarks>
/// The node list is append-only and every node records its parent, so the child index
/// (<c>(parentId, nameId) -&gt; nodeId</c>) can be maintained incrementally: it is used both for
/// duplicate detection during parsing and, after <see cref="Build"/>, for queries.
/// </remarks>
internal sealed class TomlSemanticBuilder
{
    private const int SparseMarkerLimit = 128;
    private static readonly SearchValues<byte> StructureMarkers = SearchValues.Create("=[{."u8);

    private readonly byte[] _source;
    private readonly TomlParseOptions _options;
    private readonly TomlKeyTable _keys;
    private readonly SegmentedBuffer<NodeEntry> _nodes;
    private readonly SegmentedBuffer<int> _depths;
    private readonly int _scalarCapacity;
    private readonly int _arrayCapacity;
    private SegmentedBuffer<ScalarArrayEntry>? _scalarElements;
    private List<PureScalarRun>? _scalarRuns;
    private Dictionary<int, int>? _scalarOverrides;
    private ScalarKindTable? _scalarKinds;
    private Dictionary<int, TomlArrayIndex>? _arrays;
    private Dictionary<int, (int Count, int LastElementId, bool Contiguous)>? _arrayTables;
    private int _logicalNodeCount = 1;
    private readonly TomlChildIndex _byName;
    private readonly List<int> _syntheticStatementNodes = new();

    public TomlSemanticBuilder(byte[] source, TomlParseOptions options)
    {
        _source = source;
        _options = options;

        // Capacity hints sized per container from the input length:
        //  - a node per ~32 bytes of source (statements/keys/values), clamped to a sane
        //    upper bound so huge inputs do not over-allocate up front. No lower floor:
        //    tiny inputs allocate just the root instead of pre-sized containers;
        //  - one depth entry per node;
        //  - the child-index dictionary is pre-sized only when the node estimate is large
        //    enough for the pre-allocation to pay off; tiny inputs keep it empty (its
        //    minimum-capacity backing store would dominate the parse allocation).
        int nodeCapacity = Math.Clamp(source.Length / 32, 1, 4096);
        // Scalar array elements start from the same per-32-bytes heuristic; the sparse
        // branch below caps it alongside the node estimate (consumed in AddScalarElement).
        int scalarCapacity = nodeCapacity;
        // _byName scales by input tier so small/medium configs do not over-allocate buckets
        // while large dense tables still avoid mid-parse dictionary growth:
        //  - < 512 B : unpresized (backing array would dominate tiny inputs);
        //  - < 2 KB  : match nodeCapacity (Length/32, ~32 entries/KB fits normal configs);
        //  - < 64 KB : Length/16 (avoids rehash on denser configs without 4x over-sizing);
        //  - >= 64 KB: Length/16 clamped to 65536 (keeps mid/large lockfile hash tables
        //              inside L2 cache while bounding multi-MiB tables at one backing store).
        int byNameCapacity = source.Length switch
        {
            < 512 => 0,
            < 2048 => nodeCapacity,
            < 65536 => source.Length / 16,
            _ => Math.Clamp(source.Length / 16, 16, 65536),
        };
        int keyCapacity = source.Length switch
        {
            < 512 => 0,
            < 4096 => 32,
            _ => Math.Clamp(source.Length / 1024, 32, 128),
        };
        int arrayCapacity = source.Length < 4096
            ? 0
            : Math.Clamp(source.Length / 1024, 16, 2048);
        if (source.Length >= 32 * 1024 && TryCountSparseMarkers(source, out int markers))
        {
            // Source length overestimates node count for long comments, strings, and scalar arrays.
            nodeCapacity = Math.Min(nodeCapacity, markers + 1); // includes the root
            byNameCapacity = Math.Min(byNameCapacity, markers);
            keyCapacity = Math.Min(keyCapacity, markers);
            arrayCapacity = Math.Min(arrayCapacity, markers);
            // The marker count is a hint for scalar elements, not a bound: one '[' can
            // front thousands of them. SegmentedBuffer growth is amortized (the first
            // segment doubles, later segments are fixed-size appends), so an undersized
            // hint only costs a few doublings on a genuinely dense scalar array, while
            // a sparse large source stops pre-allocating thousands of element slots.
            scalarCapacity = Math.Min(scalarCapacity, markers + 1);
        }

        _keys = new TomlKeyTable(source, keyCapacity);
        _scalarCapacity = scalarCapacity;
        _arrayCapacity = arrayCapacity;
        _nodes = new SegmentedBuffer<NodeEntry>(nodeCapacity);
        _depths = new SegmentedBuffer<int>(nodeCapacity);
        _byName = new TomlChildIndex(byNameCapacity);

        // Root pseudo-node: id 0, Kind = Table, no parent, no name, no spans.
        _nodes.Add(NewNode(-1, -1, TomlKind.Table, TomlNodeFlags.None));
        _depths.Add(0);
    }

    private static bool TryCountSparseMarkers(ReadOnlySpan<byte> source, out int count)
    {
        // '=' accounts for a named value, '[' for a header or array, '{' for an inline
        // table, and '.' for an intermediate key segment. For [[...]], the two brackets
        // cover the table container and its element. Counting inside comments and strings
        // can overestimate, never affect parsing. Stop early on dense input: a source
        // with at most SparseMarkerLimit markers is still sparse (the cap applies at
        // exactly the limit); discovering marker Limit + 1 is what abandons the count.
        for (count = 0; ; count++)
        {
            int marker = source.IndexOfAny(StructureMarkers);
            if (marker < 0) return true;
            if (count == SparseMarkerLimit) return false;
            source = source[(marker + 1)..];
        }
    }

    /// <summary>The root pseudo-node id (always 0).</summary>
    public int RootId => 0;

    /// <summary>The table that subsequent key/value statements belong to.</summary>
    public int CurrentTableId { get; private set; }

    /// <summary>The shared interned key table.</summary>
    public TomlKeyTable Keys => _keys;

    /// <summary>Materializes the parse result and attaches the child index.</summary>
    public TomlParseResult Build()
    {
        // Array-of-tables count/contiguity are maintained incrementally as each
        // element is defined (see DefineArrayTable); Build only finalizes the index.
        if (_arrayTables is not null)
        {
            foreach ((int containerId, (int count, _, bool contiguous)) in _arrayTables)
            {
                CompleteArray(containerId, count, contiguous);
            }
        }
        var result = new TomlParseResult
        {
            Nodes = _nodes,
            ScalarElements = _scalarElements,
            ScalarKinds = _scalarKinds,
            ScalarRuns = _scalarRuns,
            ScalarSiblingOverrides = _scalarOverrides,
            Arrays = _arrays,
            Keys = _keys,
            ChildIndex = _byName,
        };
        return result;
    }

    // ------------------------------------------------------------------
    // Statement bookkeeping
    // ------------------------------------------------------------------

    /// <summary>
    /// Extends the statement spans of an inline-table entry (its dotted-key intermediate tables
    /// and the leaf inside it) once the entry's value end is known. Inline entries have no line
    /// of their own, so their "statement" is the entry text from key start to value end.
    /// <paramref name="sinkStart"/> is the index in <paramref name="entryNodes"/> where this
    /// entry's ids begin (the sink may be a shared scratch list holding outer entries' ids).
    /// </summary>
    public void ExtendEntryStatements(List<int>? entryNodes, int sinkStart, int leafNodeId, int entryStart, int valueEnd)
    {
        if (entryNodes is not null)
        {
            for (int i = sinkStart; i < entryNodes.Count; i++)
            {
                int id = entryNodes[i];
                ref var node = ref NodeRef(id);
                node.StatementStart = entryStart;
                node.StatementLength = valueEnd - entryStart;
            }
        }

        ref var leaf = ref NodeRef(leafNodeId);
        leaf.StatementStart = entryStart;
        leaf.StatementLength = valueEnd - entryStart;
    }

    /// <summary>Starts a key/value statement whose final source spans are not known yet.</summary>
    public void BeginStatement() => _syntheticStatementNodes.Clear();

    /// <summary>
    /// Completes a key/value statement. Dotted-key intermediate tables inherit the leaf
    /// statement's statement/leading-trivia spans (their own Newline stays empty because they
    /// own no line terminator); the leaf node receives the full spans.
    /// </summary>
    public void EndStatement(in StatementSpans spans, int leafNodeId)
    {
        foreach (int id in _syntheticStatementNodes)
        {
            ref var node = ref NodeRef(id);
            node.StatementStart = spans.StatementStart;
            node.StatementLength = spans.StatementLength;
            node.LeadingTriviaStart = spans.LeadingTriviaStart;
            node.LeadingTriviaLength = spans.LeadingTriviaLength;
            node.NewlineStart = 0;
            node.NewlineLength = 0;
        }

        _syntheticStatementNodes.Clear();

        ref var leaf = ref NodeRef(leafNodeId);
        leaf.StatementStart = spans.StatementStart;
        leaf.StatementLength = spans.StatementLength;
        leaf.NewlineStart = spans.NewlineStart;
        leaf.NewlineLength = spans.NewlineLength;
        leaf.LeadingTriviaStart = spans.LeadingTriviaStart;
        leaf.LeadingTriviaLength = spans.LeadingTriviaLength;
    }

    // ------------------------------------------------------------------
    // Table headers
    // ------------------------------------------------------------------

    /// <summary>Parses the semantics of a <c>[a.b]</c> header and makes the table current.</summary>
    public void DefineTable(
        IReadOnlyList<KeyInfo> segments,
        int keyStart,
        int keyLength,
        in StatementSpans spans)
    {
        int parent = ResolveHeaderParent(segments, segments.Count - 1, spans);
        KeyInfo last = segments[segments.Count - 1];
        int existing = FindChild(parent, last.NameId);

        if (existing < 0)
        {
            CurrentTableId = AppendTable(
                parent, last, spans, TomlNodeFlags.DefinedByHeader, keyStart, keyLength);
            return;
        }

        ref var node = ref NodeRef(existing);
        switch (node.Kind)
        {
            case TomlKind.Table:
                if ((node.Flags & (TomlNodeFlags.DefinedByHeader | TomlNodeFlags.DottedKeyTable)) != 0)
                {
                    throw Error(
                        TomlErrorCode.InvalidTableRedefinition,
                        last.Start,
                        last.Length,
                        "This table was already defined and cannot be defined again.");
                }

                // The table was only implied by a deeper header; this header defines it.
                node.Flags = (node.Flags & ~TomlNodeFlags.ImplicitTable) | TomlNodeFlags.DefinedByHeader;
                if (last.Quoted)
                {
                    node.Flags |= TomlNodeFlags.KeyQuoted;
                }
                else
                {
                    node.Flags &= ~TomlNodeFlags.KeyQuoted;
                }

                node.KeyStart = keyStart;
                node.KeyLength = keyLength;
                ApplySpans(ref node, spans);
                CurrentTableId = existing;
                return;

            case TomlKind.ArrayOfTables:
                throw Error(
                    TomlErrorCode.InvalidTableRedefinition,
                    last.Start,
                    last.Length,
                    "A table cannot be defined where an array of tables already exists.");

            case TomlKind.InlineTable:
                throw Error(
                    TomlErrorCode.InlineTableExtension,
                    last.Start,
                    last.Length,
                    "An inline table cannot be extended by a table header.");

            default:
                throw Error(
                    TomlErrorCode.InvalidTableRedefinition,
                    last.Start,
                    last.Length,
                    "This key is already defined as a value and cannot be redefined as a table.");
        }
    }

    /// <summary>Parses the semantics of an <c>[[a.b]]</c> header and makes the new element current.</summary>
    public void DefineArrayTable(
        IReadOnlyList<KeyInfo> segments,
        int keyStart,
        int keyLength,
        in StatementSpans spans)
    {
        int parent = ResolveHeaderParent(segments, segments.Count - 1, spans);
        KeyInfo last = segments[segments.Count - 1];
        int existing = FindChild(parent, last.NameId);
        int containerId;

        if (existing < 0)
        {
            var container = NewNode(
                parent,
                last.NameId,
                TomlKind.ArrayOfTables,
                TomlNodeFlags.DefinedByHeader | (last.Quoted ? TomlNodeFlags.KeyQuoted : TomlNodeFlags.None));
            container.KeyStart = keyStart;
            container.KeyLength = keyLength;
            ApplySpans(ref container, spans);
            containerId = Append(parent, container);
            (_arrayTables ??= new Dictionary<int, (int Count, int LastElementId, bool Contiguous)>(4))
                .Add(containerId, (0, -1, true));
        }
        else
        {
            var node = NodeRef(existing);
            if (node.Kind != TomlKind.ArrayOfTables)
            {
                TomlErrorCode code = node.Kind == TomlKind.InlineTable
                    ? TomlErrorCode.InlineTableExtension
                    : TomlErrorCode.InvalidArrayTableRedefinition;
                throw Error(
                    code,
                    last.Start,
                    last.Length,
                    "An array of tables cannot be defined here because the key is already defined as a table or value.");
            }

            containerId = existing;
            if (_arrayTables is null || !_arrayTables.ContainsKey(containerId))
            {
                // Defensive: a container unknown to the incremental state (AoT containers
                // are only created above, so this should not happen). Seed the state from
                // a one-off sibling-chain walk instead of counting from zero.
                int count = 0;
                int previous = -1;
                bool contiguous = true;
                for (int child = node.FirstChildId; child >= 0; child = NextSibling(child))
                {
                    if (count > 0 && child != previous + 1) contiguous = false;
                    previous = child;
                    count++;
                }
                (_arrayTables ??= new Dictionary<int, (int Count, int LastElementId, bool Contiguous)>(4))
                    [containerId] = (count, previous, contiguous);
            }
        }

        var element = NewNode(
            containerId,
            last.NameId,
            TomlKind.Table,
            TomlNodeFlags.ArrayElement
            | TomlNodeFlags.DefinedByHeader
            | (last.Quoted ? TomlNodeFlags.KeyQuoted : TomlNodeFlags.None));
        element.KeyStart = keyStart;
        element.KeyLength = keyLength;
        ApplySpans(ref element, spans);

        // LastChildId of the container is therefore the newest element (CONTRACTS §1/§2).
        CurrentTableId = Append(containerId, element);

        // Incremental AoT bookkeeping: elements are appended at the tail of the container's
        // child chain, so the element count and the id-consecutive contiguity flag (the same
        // criterion Build() used to recompute by walking the chain) are maintained as each
        // element is defined — no second sibling-chain traversal at Build time.
        var state = _arrayTables![containerId];
        bool elementContiguous = state.Count == 0 || CurrentTableId == state.LastElementId + 1;
        _arrayTables[containerId] = (state.Count + 1, CurrentTableId, state.Contiguous && elementContiguous);
    }

    // ------------------------------------------------------------------
    // Key/value statements and inline-table entries
    // ------------------------------------------------------------------

    /// <summary>
    /// Resolves (creating as necessary) the intermediate tables of a dotted key expression and
    /// returns the table that owns the final segment.
    /// </summary>
    /// <param name="segments">The full dotted key segment list.</param>
    /// <param name="count">Number of leading segments to resolve (excluding the leaf).</param>
    /// <param name="startParentId">Node id to resolve from (root or current table).</param>
    /// <param name="spans">Statement spans for the current statement.</param>
    /// <param name="deferStatementSpans">
    /// True for statements: the created tables inherit the leaf statement spans later via
    /// <see cref="EndStatement"/>. False for inline-table entries whose spans are already known.
    /// </param>
    /// <param name="createdSink">Receives ids of intermediate tables created by this call.</param>
    public int ResolveDottedPrefix(
        IReadOnlyList<KeyInfo> segments,
        int count,
        int startParentId,
        in StatementSpans spans,
        bool deferStatementSpans,
        List<int>? createdSink = null)
    {
        int parent = startParentId;

        for (int i = 0; i < count; i++)
        {
            KeyInfo segment = segments[i];
            int existing = FindChild(parent, segment.NameId);

            if (existing < 0)
            {
                var node = NewNode(
                    parent,
                    segment.NameId,
                    TomlKind.Table,
                    TomlNodeFlags.DottedKeyTable | (segment.Quoted ? TomlNodeFlags.KeyQuoted : TomlNodeFlags.None));
                node.KeyStart = segment.Start;
                node.KeyLength = segment.Length;
                if (!deferStatementSpans)
                {
                    ApplySpans(ref node, spans);
                }

                int created = Append(parent, node);
                if (deferStatementSpans)
                {
                    _syntheticStatementNodes.Add(created);
                }

                createdSink?.Add(created);
                parent = created;
                continue;
            }

            ref var current = ref NodeRef(existing);
            switch (current.Kind)
            {
                case TomlKind.Table:
                    // A table explicitly defined by a header cannot be extended with dotted keys.
                    if ((current.Flags & TomlNodeFlags.DefinedByHeader) != 0)
                    {
                        throw Error(
                            TomlErrorCode.InvalidTableRedefinition,
                            segment.Start,
                            segment.Length,
                            "Dotted keys cannot extend a table that was defined by a table header.");
                    }

                    current.Flags |= TomlNodeFlags.DottedKeyTable;
                    parent = existing;
                    break;

                case TomlKind.ArrayOfTables:
                    throw Error(
                        TomlErrorCode.DuplicateKey,
                        segment.Start,
                        segment.Length,
                        "Dotted keys cannot extend an array of tables.");

                case TomlKind.InlineTable:
                    throw Error(
                        TomlErrorCode.InlineTableExtension,
                        segment.Start,
                        segment.Length,
                        "An inline table is self-contained and cannot be extended.");

                default:
                    throw Error(
                        TomlErrorCode.DuplicateKey,
                        segment.Start,
                        segment.Length,
                        "This key is already defined as a value and cannot be extended.");
            }
        }

        return parent;
    }

    /// <summary>
    /// Adds a value node (and checks for a duplicate key when it is named). Container values
    /// receive their final length later through <see cref="CompleteValue"/>.
    /// </summary>
    public int AddValueNode(
        int parentId,
        in KeyInfo key,
        bool isElement,
        in StatementSpans spans,
        bool deferStatementSpans,
        TomlKind kind,
        int valueStart,
        int valueLength,
        TomlNodeFlags extraFlags = TomlNodeFlags.None)
    {
        if (!isElement && FindChild(parentId, key.NameId) >= 0)
        {
            throw Error(TomlErrorCode.DuplicateKey, key.Start, key.Length, "Duplicate key.");
        }

        TomlNodeFlags flags = extraFlags;
        if (!isElement && key.Quoted)
        {
            flags |= TomlNodeFlags.KeyQuoted;
        }
        if (kind == TomlKind.InlineTable)
        {
            flags |= TomlNodeFlags.Inline;
        }

        var node = NewNode(parentId, isElement ? -1 : key.NameId, kind, flags);
        if (!isElement)
        {
            node.KeyStart = key.Start;
            node.KeyLength = key.Length;
        }

        node.ValueStart = valueStart;
        node.ValueLength = valueLength;

        if (isElement)
        {
            // An array element owns no line of its own: its statement is the element value.
            node.StatementStart = valueStart;
            node.StatementLength = valueLength;
            node.NewlineStart = 0;
            node.NewlineLength = 0;
            node.LeadingTriviaStart = 0;
            node.LeadingTriviaLength = 0;
        }
        else if (!deferStatementSpans)
        {
            ApplySpans(ref node, spans);
        }

        return Append(parentId, node);
    }

    /// <summary>Fixes up the end of a container value once its closing delimiter was scanned.</summary>
    public void CompleteValue(int nodeId, int valueEnd, bool isElement, bool extendStatement)
    {
        ref var node = ref NodeRef(nodeId);
        node.ValueLength = valueEnd - node.ValueStart;

        if (isElement)
        {
            node.StatementLength = node.ValueLength;
        }
        else if (extendStatement)
        {
            node.StatementLength = valueEnd - node.StatementStart;
        }
    }

    /// <summary>
    /// Appends a validated scalar without the metadata only named/structural nodes need.
    /// The parser-supplied <paramref name="kind"/> is recorded in the byte side table so
    /// node materialization never re-classifies the raw token. Parent/sibling links are
    /// not stored here: <see cref="TrackScalarRun"/> records ownership runs and
    /// <see cref="LinkChild"/> records only the sparse boundary overrides, so pure-scalar
    /// chains (the bulk case) cost 8 bytes of span + 1 byte of kind per element.
    /// </summary>
    public int AddScalarElement(int parentId, int start, int length, TomlKind kind, bool isEscapeFree = false)
    {
        CheckNodeLimit();
        _scalarElements ??= new SegmentedBuffer<ScalarArrayEntry>(_scalarCapacity);
        if (_scalarElements.Count >= ScalarArrayEntry.HandleFlag)
            throw ThrowHelper.ResourceLimit("The document exceeds the scalar array storage capacity.");
        int index = _scalarElements.Count;
        int id = ScalarArrayEntry.HandleFlag + index;
        _scalarElements.Add(new ScalarArrayEntry
        {
            ValueStart = start,
            ValueLength = length,
        });
        byte storedKind = isEscapeFree ? (byte)((byte)kind | ScalarKindTable.EscapeFreeFlag) : (byte)kind;
        (_scalarKinds ??= new ScalarKindTable()).Add(storedKind);
        _logicalNodeCount++;
        TrackScalarRun(parentId, index);
        LinkChild(parentId, id);
        return id;
    }

    /// <summary>
    /// Records scalar element <paramref name="index"/> in the ownership runs. Runs are
    /// extended while the appends stay consecutive under the same parent (the pure-scalar
    /// chain case); an interleaved nested structure splits the parent into a new run.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void TrackScalarRun(int parentId, int index)
    {
        if (_scalarRuns is { Count: > 0 } && _scalarRuns[^1].ParentId == parentId
            && _scalarRuns[^1].FirstIndex + _scalarRuns[^1].Count == index)
        {
            var last = _scalarRuns[^1];
            _scalarRuns[^1] = new PureScalarRun(last.FirstIndex, last.Count + 1, parentId);
        }
        else
        {
            (_scalarRuns ??= new List<PureScalarRun>(Math.Clamp(_scalarCapacity / 8, 8, 256)))
                .Add(new PureScalarRun(index, 1, parentId));
        }
    }

    /// <summary>
    /// Derives a scalar element's next-sibling handle. Precedence: an explicit
    /// <c>_scalarOverrides</c> entry (written by <see cref="LinkChild"/> exactly at chain
    /// boundaries) wins over the implicit run rule; the implicit rule only applies inside
    /// a run stretch that no override marks as a boundary. Checking the run rule first
    /// would let an over-merged run (scalar indexes consecutive across an interleaved
    /// structural element whose value nodes consume no scalar index) shadow the boundary
    /// override and skip the structural element in the chain.
    /// </summary>
    private int ScalarNextSiblingId(int index)
    {
        if (_scalarOverrides is not null
            && _scalarOverrides.TryGetValue(ScalarArrayEntry.HandleFlag + index, out int overrideNext))
        {
            return overrideNext;
        }
        var run = TomlParseResult.FindScalarRun(_scalarRuns, index);
        if (run.Count > 0 && index + 1 < run.FirstIndex + run.Count)
        {
            return ScalarArrayEntry.HandleFlag + index + 1;
        }
        return -1;
    }

    public void CompleteArray(int nodeId, int count, bool contiguous)
    {
        int firstId = NodeRef(nodeId).FirstChildId;
        int[]? checkpoints = null;
        if (!contiguous && count > TomlArrayIndex.CheckpointStride)
        {
            checkpoints = new int[(count - 1) / TomlArrayIndex.CheckpointStride + 1];
            int child = firstId;
            for (int i = 0; i < count; i++)
            {
                if (i % TomlArrayIndex.CheckpointStride == 0)
                    checkpoints[i / TomlArrayIndex.CheckpointStride] = child;
                child = NextSibling(child);
            }
            // A3 invariant: the walked chain must be exactly `count` long. Ending early
            // (child == -1 before count elements) would mean the builder's links and the
            // declared element count disagree — enumerators and ElementAt would then read
            // past the chain or misresolve checkpoints.
            Debug.Assert(child == -1,
                $"Array at node {nodeId} declared {count} elements but its sibling chain ended early.");
        }
        (_arrays ??= _arrayCapacity > 0
            ? new Dictionary<int, TomlArrayIndex>(_arrayCapacity)
            : new Dictionary<int, TomlArrayIndex>())[nodeId] =
            new TomlArrayIndex(count, firstId, contiguous, checkpoints);
    }

    // ------------------------------------------------------------------
    // Internals
    // ------------------------------------------------------------------

    private int ResolveHeaderParent(
        IReadOnlyList<KeyInfo> segments,
        int count,
        in StatementSpans spans)
    {
        int parent = RootId;

        for (int i = 0; i < count; i++)
        {
            KeyInfo segment = segments[i];
            int existing = FindChild(parent, segment.NameId);

            if (existing < 0)
            {
                parent = AppendTable(
                    parent, segment, spans, TomlNodeFlags.ImplicitTable, segment.Start, segment.Length);
                continue;
            }

            ref var node = ref NodeRef(existing);
            switch (node.Kind)
            {
                case TomlKind.ArrayOfTables:
                    parent = node.LastChildId >= 0 ? node.LastChildId : existing;
                    break;

                case TomlKind.Table:
                    parent = existing;
                    break;

                case TomlKind.InlineTable:
                    throw Error(
                        TomlErrorCode.InlineTableExtension,
                        segment.Start,
                        segment.Length,
                        "An inline table is self-contained and cannot be extended.");

                default:
                    throw Error(
                        TomlErrorCode.InvalidTableRedefinition,
                        segment.Start,
                        segment.Length,
                        "This key is already defined as a value and cannot be used as a table.");
            }
        }

        return parent;
    }

    private int AppendTable(
        int parentId,
        in KeyInfo segment,
        in StatementSpans spans,
        TomlNodeFlags flags,
        int keyStart,
        int keyLength)
    {
        var node = NewNode(
            parentId,
            segment.NameId,
            TomlKind.Table,
            flags | (segment.Quoted ? TomlNodeFlags.KeyQuoted : TomlNodeFlags.None));
        node.KeyStart = keyStart;
        node.KeyLength = keyLength;

        if ((flags & TomlNodeFlags.ImplicitTable) != 0)
        {
            // An implicit table has no statement of its own; anchor it at the header that implied it.
            node.StatementStart = spans.StatementStart;
            node.StatementLength = 0;
            node.NewlineStart = 0;
            node.NewlineLength = 0;
            node.LeadingTriviaStart = 0;
            node.LeadingTriviaLength = 0;
        }
        else
        {
            ApplySpans(ref node, spans);
        }

        return Append(parentId, node);
    }

    private static void ApplySpans(ref NodeEntry node, in StatementSpans spans)
    {
        node.StatementStart = spans.StatementStart;
        node.StatementLength = spans.StatementLength;
        node.NewlineStart = spans.NewlineStart;
        node.NewlineLength = spans.NewlineLength;
        node.LeadingTriviaStart = spans.LeadingTriviaStart;
        node.LeadingTriviaLength = spans.LeadingTriviaLength;
    }

    private int FindChild(int parentId, int nameId)
        => _byName.TryGetValue(parentId, nameId, out int id) ? id : -1;

    private static NodeEntry NewNode(int parentId, int nameId, TomlKind kind, TomlNodeFlags flags)
        => new()
        {
            ParentId = parentId,
            NameId = nameId,
            Kind = kind,
            Flags = flags,
            KeyStart = 0,
            KeyLength = 0,
            ValueStart = 0,
            ValueLength = 0,
            StatementStart = 0,
            StatementLength = 0,
            NewlineStart = 0,
            NewlineLength = 0,
            LeadingTriviaStart = 0,
            LeadingTriviaLength = 0,
            FirstChildId = -1,
            NextSiblingId = -1,
            LastChildId = -1,
        };

    private int Append(int parentId, NodeEntry node)
    {
        CheckNodeLimit();
        if (_nodes.Count >= ScalarArrayEntry.HandleFlag)
            throw ThrowHelper.ResourceLimit("The document exceeds the structural node storage capacity.");

        int parentDepth = parentId >= 0 ? _depths[parentId] : 0;
        int depth = parentDepth + (parentId >= 0 && IncrementsDepth(node.Kind) ? 1 : 0);
        if (depth > _options.MaxDepth)
        {
            throw ThrowHelper.ResourceLimit(
                $"The document nesting exceeds the maximum depth of {_options.MaxDepth}.");
        }

        int id = _nodes.Count;
        _nodes.Add(node);
        _depths.Add(depth);
        _logicalNodeCount++;

        if (parentId >= 0)
        {
            LinkChild(parentId, id);
            if (node.NameId >= 0)
            {
                // Later siblings with the same name (array-of-tables elements) overwrite the entry,
                // which conveniently makes the index resolve to the last element.
                _byName.Set(parentId, node.NameId, id);
            }
        }

        return id;
    }

    private static bool IncrementsDepth(TomlKind kind)
        => kind is TomlKind.Table or TomlKind.Array or TomlKind.InlineTable;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CheckNodeLimit()
    {
        if (_logicalNodeCount >= _options.MaxNodeCount)
            ThrowNodeLimit();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowNodeLimit()
        => throw ThrowHelper.ResourceLimit(
            $"The document exceeds the maximum node count of {_options.MaxNodeCount}.");

    private void LinkChild(int parentId, int id)
    {
        ref var parent = ref NodeRef(parentId);
        if (parent.FirstChildId < 0) parent.FirstChildId = id;
        else if (parent.LastChildId >= ScalarArrayEntry.HandleFlag)
        {
            // Scalar last child: the next sibling is implicit (handle+1) while the chain
            // stays on consecutive scalar handles of the same run; boundary links (scalar
            // -> structural node, or a scalar after an interleaved nested structure) are
            // recorded in the sparse override table instead of per-element storage.
            if (parent.LastChildId + 1 != id)
            {
                // A3 invariant: overrides are only written on the scalar-boundary branch —
                // the last child is a scalar handle and the new child is not its implicit
                // consecutive handle (scalar -> structural node, or a non-consecutive
                // scalar after an interleaved nested structure). Node ids below the handle
                // flag are structural nodes; comparing them against handles is meaningless.
                Debug.Assert(parent.LastChildId >= ScalarArrayEntry.HandleFlag && parent.LastChildId + 1 != id,
                    $"Sibling override written from a non-scalar last child (parent {parentId}, last {parent.LastChildId}, id {id}).");
                var overrides = _scalarOverrides ??= new Dictionary<int, int>();
                overrides[parent.LastChildId] = id;
                // Invariant guard, not a new input limit: every entry's key is a scalar
                // handle whose element was recorded in _scalarElements before this write,
                // and dictionary keys are distinct, so the table can never hold more
                // entries than recorded scalar elements. Legal input cannot reach this
                // throw; it fires only when a key escapes the scalar-handle domain (a
                // non-scalar boundary, an unrecorded handle, a write before the buffer
                // exists). A per-element write regression stays inside the handle domain
                // and remains bounded by the element count — this guard does not cover
                // that case.
                if (overrides.Count > (_scalarElements?.Count ?? 0))
                    throw ThrowHelper.ResourceLimit(
                        "The document exceeds the scalar sibling override capacity.");
            }
        }
        else NodeRef(parent.LastChildId).NextSiblingId = id;
        parent.LastChildId = id;
    }

    private int NextSibling(int id) => id >= ScalarArrayEntry.HandleFlag
        ? ScalarNextSiblingId(id - ScalarArrayEntry.HandleFlag)
        : NodeRef(id).NextSiblingId;

    private ref NodeEntry NodeRef(int id) => ref _nodes[id];

    private TomlSyntaxException Error(TomlErrorCode code, int offset, int length, string message)
        => ThrowHelper.Syntax(code, offset, length, _source, message);
}
