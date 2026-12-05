namespace Tomlite;

/// <summary>Emits statements in TOML section order without prescribing their byte layout.</summary>
internal abstract class TomlStatementEmitter(SegmentedBuffer<NodeEntry> nodes, TomlWriteMode mode)
{
    private const int MaxDepth = 256;
    protected readonly SegmentedBuffer<NodeEntry> Nodes = nodes;
    // An assignment scan and up to two nested-section scans per sibling chain.
    private long _remainingVisits = 3L * nodes.Count;

    protected void EmitDocument() => EmitSection(0, depth: 0);

    protected abstract void EmitHeader(in NodeEntry node, int depth);
    protected abstract void EmitAssignment(in NodeEntry node, int depth);

    protected virtual int PushDottedKey(in NodeEntry node) => 0;
    protected virtual void PopDottedKey(int mark) { }

    private void EmitSection(int parentId, int depth)
    {
        EmitAssignments(parentId, depth, depth);
        // No header may change the current table until all its assignments are written.
        EmitNestedSections(parentId, depth);
    }

    private void EmitAssignments(int parentId, int depth, int walkDepth)
    {
        CheckDepth(walkDepth);
        for (int child = Nodes[parentId].FirstChildId; child >= 0; child = Nodes[child].NextSiblingId)
        {
            CheckVisit();
            ref readonly var node = ref Nodes[child];
            if (node.IsDottedKeyTable)
            {
                int mark = PushDottedKey(node);
                EmitAssignments(child, depth, walkDepth + 1);
                PopDottedKey(mark);
            }
            else if (node.Kind is not (TomlKind.Table or TomlKind.ArrayOfTables))
            {
                EmitAssignment(node, depth);
            }
        }
    }

    private void EmitNestedSections(int parentId, int depth, bool assignmentsWritten = true)
    {
        CheckDepth(depth);
        if (assignmentsWritten)
        {
            // Assignments create dotted branches before any header-only branches on reparse.
            // Emit their nested sections first so a second render keeps the same order.
            for (int child = Nodes[parentId].FirstChildId; child >= 0; child = Nodes[child].NextSiblingId)
            {
                CheckVisit();
                if (Nodes[child].IsDottedKeyTable)
                {
                    EmitNestedSections(child, depth + 1);
                }
            }
        }

        for (int child = Nodes[parentId].FirstChildId; child >= 0; child = Nodes[child].NextSiblingId)
        {
            CheckVisit();
            ref readonly var node = ref Nodes[child];
            if (!assignmentsWritten || !node.IsDottedKeyTable)
            {
                EmitNestedSection(child, node, depth);
            }
        }
    }

    private void EmitNestedSection(int id, in NodeEntry node, int depth)
    {
        if (node.Kind == TomlKind.ArrayOfTables)
        {
            for (int element = node.FirstChildId; element >= 0; element = Nodes[element].NextSiblingId)
            {
                CheckVisit();
                // Each element's own header makes it current before its children are written.
                EmitHeader(Nodes[element], depth);
                EmitSection(element, depth + 1);
            }
        }
        else if (node.IsHeaderNode)
        {
            EmitHeader(node, depth);
            EmitSection(id, depth + 1);
        }
        else if (node.Kind == TomlKind.Table)
        {
            EmitNestedSections(id, depth + 1, assignmentsWritten: false);
        }
    }

    private void CheckVisit()
    {
        if (--_remainingVisits < 0)
        {
            throw new TomlUnsupportedEditException($"{mode} emission aborted: the node tree is cyclic.");
        }
    }

    private void CheckDepth(int depth)
    {
        if (depth > MaxDepth)
        {
            throw new TomlUnsupportedEditException($"{mode} emission exceeded the maximum table nesting depth ({MaxDepth}).");
        }
    }
}
