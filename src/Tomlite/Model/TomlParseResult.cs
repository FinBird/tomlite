using System.Diagnostics;

namespace Tomlite;

/// <summary>Successful parse result passed from the parser to the document.</summary>
internal sealed class TomlParseResult
{
    /// <summary>Owned node segments; index 0 is the root pseudo-node.</summary>
    public SegmentedBuffer<NodeEntry> Nodes { get; init; } = new(0);

    public SegmentedBuffer<ScalarArrayEntry>? ScalarElements { get; init; }

    /// <summary>
    /// Parser-recorded kind per scalar element (parallel to <see cref="ScalarElements"/>,
    /// one byte per element). When present, node materialization skips re-classifying the
    /// raw token; null or out-of-range entries fall back to token classification.
    /// </summary>
    public ScalarKindTable? ScalarKinds { get; init; }

    /// <summary>
    /// Parent ownership runs over the scalar element buffer (A3): disjoint, ascending
    /// ranges of element indexes, each owned by one parent array. Parent and next-sibling
    /// of a scalar element are derived from these runs, not stored per element.
    /// </summary>
    public List<PureScalarRun>? ScalarRuns { get; init; }

    /// <summary>
    /// Sparse sibling overrides for scalar handles whose next sibling is not the implicit
    /// consecutive handle (chain boundaries: scalar → structural node, or a scalar after
    /// an interleaved nested structure). Populated by the builder's LinkChild; empty for
    /// pure-scalar-chain documents.
    /// </summary>
    public Dictionary<int, int>? ScalarSiblingOverrides { get; init; }

    public Dictionary<int, TomlArrayIndex>? Arrays { get; init; }

    /// <summary>Includes compact scalar elements for resource accounting.</summary>
    public int LogicalNodeCount => NodeCount + (ScalarElements?.Count ?? 0);

    public bool IsValidNodeId(int id) => id >= ScalarArrayEntry.HandleFlag
        ? (uint)(id - ScalarArrayEntry.HandleFlag) < (uint)(ScalarElements?.Count ?? 0)
        : (uint)id < (uint)NodeCount;

    /// <summary>Child lookup: (parentId, nameId) -> nodeId. Built by the parser; may be null before build.</summary>
    public Dictionary<long, int>? ChildIndex { get; set; }

    /// <summary>The interned key table shared by all NameId references.</summary>
    public TomlKeyTable Keys { get; init; } = new();

    /// <summary>Number of full structural/named nodes (not spare buffer capacity).</summary>
    public int NodeCount => Nodes.Count;

    /// <summary>Builds the (parentId, nameId) -> childId index. Called once after parsing.</summary>
    public void BuildChildIndex()
    {
        var index = new Dictionary<long, int>(NodeCount);
        for (int id = 0; id < NodeCount; id++)
        {
            ref readonly var node = ref Nodes[id];
            int child = node.FirstChildId;
            while (child >= 0)
            {
                if (child >= ScalarArrayEntry.HandleFlag)
                {
                    child = ScalarNextSiblingId(child - ScalarArrayEntry.HandleFlag);
                    continue;
                }
                ref readonly var childNode = ref Nodes[child];
                if (childNode.NameId >= 0) index[MakeKey(id, childNode.NameId)] = child;
                child = childNode.NextSiblingId;
            }
        }
        ChildIndex = index;
    }

    /// <summary>
    /// Finds the run containing scalar element <paramref name="index"/> (binary search over
    /// the ascending, disjoint runs). Returns default (empty run, ParentId 0) when no run
    /// contains the index — callers treat that as an unowned/invalid element.
    /// </summary>
    public static PureScalarRun FindScalarRun(List<PureScalarRun>? runs, int index)
    {
        if (runs is null || runs.Count == 0) return default;
        int lo = 0, hi = runs.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            var run = runs[mid];
            if (index < run.FirstIndex) hi = mid - 1;
            else if (index >= run.FirstIndex + run.Count) lo = mid + 1;
            else return run;
        }
        return default;
    }

    /// <summary>
    /// Parent array id of scalar element <paramref name="index"/>; -1 when unowned.
    /// </summary>
    public int ScalarParentId(int index)
        => FindScalarRun(ScalarRuns, index) is { Count: > 0 } run ? run.ParentId : -1;

    /// <summary>
    /// Next-sibling handle of scalar element <paramref name="index"/>. Precedence mirrors
    /// the builder exactly: an explicit <see cref="ScalarSiblingOverrides"/> entry (the
    /// chain boundary recorded by LinkChild) wins over the implicit "consecutive handle
    /// inside a run" rule; -1 ends the chain.
    /// </summary>
    public int ScalarNextSiblingId(int index)
    {
        int next;
        if (ScalarSiblingOverrides is not null
            && ScalarSiblingOverrides.TryGetValue(ScalarArrayEntry.HandleFlag + index, out int overrideNext))
        {
            next = overrideNext;
        }
        else
        {
            var run = FindScalarRun(ScalarRuns, index);
            next = run.Count > 0 && index + 1 < run.FirstIndex + run.Count
                ? ScalarArrayEntry.HandleFlag + index + 1
                : -1;
        }
        // A3 invariant: the next link either terminates the chain (-1), leaves the scalar
        // handle space for a structural node id (below HandleFlag — scalar -> structural
        // boundary overrides are not comparable against handles), or is a scalar handle
        // strictly forward of this element's own handle (never backwards, never onto
        // itself — a backwards scalar link would send child-chain walks like
        // BuildChildIndex and the enumerators into an infinite loop).
        Debug.Assert(next == -1 || next < ScalarArrayEntry.HandleFlag || next > ScalarArrayEntry.HandleFlag + index,
            $"Scalar sibling chain not monotonic at element {index}: next={next}.");
        return next;
    }

    public static long MakeKey(int parentId, int nameId) => ((long)parentId << 32) | (uint)nameId;
}
