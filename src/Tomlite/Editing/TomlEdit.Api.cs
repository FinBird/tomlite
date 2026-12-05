namespace Tomlite;

// Public staging API of the edit transaction (Set/Add/Upsert/Remove/EnsureSection/AppendTable).

partial class TomlEdit
{
    // ------------------------------------------------------------------
    // Public API
    // ------------------------------------------------------------------

    /// <summary>Stages a value replacement for an existing key path.</summary>
    public void Set(ReadOnlySpan<string> path, TomlNode value)
    {
        var pendingValue = value.TakeWriteValue();
        var pathArr = CopyPath(path);
        ValidateNonEmpty(pathArr);

        int nodeId = TomlPathWalker.ResolveValue(_doc, pathArr);
        if (nodeId < 0)
        {
            throw ThrowHelper.KeyNotFound(BuildPath(pathArr));
        }

        var node = _doc.GetNode(nodeId);
        if (node.ValueLength <= 0)
        {
            throw ThrowHelper.UnsupportedEdit(
                $"Cannot replace '{BuildPath(pathArr)}': it is a table header, not a value. " +
                "Remove the header explicitly instead.");
        }

        var patch = TomlPatchBuilder.ScalarReplace(node, pendingValue);
        PatchesByTarget[PatchKey.ForNode(nodeId)] = patch;
    }

    /// <summary>Stages an insertion that must not already exist.</summary>
    public void Add(ReadOnlySpan<string> path, TomlNode value)
    {
        var pendingValue = value.TakeWriteValue();
        var pathArr = CopyPath(path);
        ValidateNonEmpty(pathArr);

        if (TomlPathWalker.ResolveValue(_doc, pathArr) >= 0
            || (_stagedInserts is not null && _stagedInserts.ContainsKey(PatchKey.ForPath(pathArr)))
            || InlineStagedContains(pathArr))
        {
            // Staged keys count as existing for Add: a second Add of the same new key would
            // otherwise emit two lines for one key and fail the commit-time reparse.
            // Inline members staged in this transaction count as existing too (Upsert keeps
            // last-write-wins instead of throwing).
            throw new TomlException($"Key already exists: {BuildPath(pathArr)}");
        }

        StageInsert(pathArr, pendingValue);
    }

    /// <summary>True when <paramref name="pathArr"/>'s leaf is already staged as an inline
    /// member insert in this transaction (the parent path resolves to an inline table with
    /// a pending entry of the same key).</summary>
    private bool InlineStagedContains(string[] pathArr)
    {
        if (_pendingInlineInserts is null || pathArr.Length < 2)
        {
            return false;
        }

        int parentLength = pathArr.Length - 1;
        if (TomlPathWalker.ResolveTable(_doc, pathArr.AsSpan(0, parentLength), out int hostId, out _, out _)
                == TomlResolveStatus.Found
            && _pendingInlineInserts.TryGetValue(hostId, out var entries))
        {
            foreach (var entry in entries)
            {
                if (string.Equals(entry.Key, pathArr[^1], StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>Stages set-or-insert.</summary>
    public void Upsert(ReadOnlySpan<string> path, TomlNode value)
    {
        var pendingValue = value.TakeWriteValue();
        var pathArr = CopyPath(path);
        ValidateNonEmpty(pathArr);

        int nodeId = TomlPathWalker.ResolveValue(_doc, pathArr);
        if (nodeId >= 0)
        {
            var node = _doc.GetNode(nodeId);
            if (node.ValueLength <= 0)
            {
                throw ThrowHelper.UnsupportedEdit(
                    $"Cannot replace '{BuildPath(pathArr)}': it is a table header, not a value.");
            }
            PatchesByTarget[PatchKey.ForNode(nodeId)] = TomlPatchBuilder.ScalarReplace(node, pendingValue);
        }
        else
        {
            // Repeated Upsert of the same new key: last value wins, one line.
            StageInsert(pathArr, pendingValue);
        }
    }

    /// <summary>
    /// Stages set-or-insert with auto-creation of missing plain-table ancestors
    /// (auto-vivification for the TomlNode indexer). Missing ancestors are ensured via
    /// <see cref="EnsureSection"/> staging; existing inline-table ancestors keep their
    /// extension rules (unsupported edits throw).
    /// </summary>
    internal void UpsertAutoCreate(ReadOnlySpan<string> path, TomlValue value)
    {
        var pathArr = CopyPath(path);
        ValidateNonEmpty(pathArr);

        int nodeId = TomlPathWalker.ResolveValue(_doc, pathArr);
        if (nodeId >= 0)
        {
            var node = _doc.GetNode(nodeId);
            if (node.ValueLength > 0)
            {
                PatchesByTarget[PatchKey.ForNode(nodeId)] = TomlPatchBuilder.ScalarReplace(node, value);
                return;
            }

            // The final segment is an existing table: overwriting a whole table with a
            // scalar/array is a semantic change the patch engine does not perform.
            throw ThrowHelper.UnsupportedEdit(
                $"'{BuildPath(pathArr)}' is an existing table; assign to one of its keys instead " +
                "(overwriting a table with a scalar is not supported).");
        }

        // Anchor: the deepest table that exists in the current baseline (root when none).
        // ONE walk from the root replaces the previous longest-prefix rescan loop (which
        // re-resolved every prefix from scratch, O(D²) child lookups): ResolveTable already
        // returns the deepest table reached on failure, and because every longer prefix fails
        // at the same segment, that node is exactly the anchor the shrinking loop selected —
        // the first (longest) prefix that resolves to an existing table.
        // The value line uses a fully dotted key ("a.b.c = v"), which expresses the missing
        // middle levels in one statement — no pending-header coordination needed and the
        // logical tree is identical to header-style tables.
        int probeDepth = pathArr.Length - 1;   // the leaf is known missing (ResolveValue above)
        var anchorStatus = TomlPathWalker.ResolveTable(
            _doc, pathArr.AsSpan(0, probeDepth), out int anchorId, out int failedIndex, out _);
        if (anchorStatus == TomlResolveStatus.NotATable)
        {
            // A scalar anywhere before the leaf fails the longest prefix first, so the
            // shrinking loop always threw at its first probe: full (minus-leaf) path, and
            // the offending kind is not reported.
            throw ThrowHelper.TypeMismatch(BuildPath(pathArr, probeDepth), TomlKind.Table, TomlKind.None);
        }

        int anchorDepth = anchorStatus == TomlResolveStatus.Found ? probeDepth : failedIndex;
        int anchorParentId = 0;
        if (anchorDepth > 0)
        {
            var found = _doc.GetNode(anchorId);
            if (found.Kind == TomlKind.Table)
            {
                // Plain tables and [[element]] tables both host bare-key inserts.
                anchorParentId = anchorId;
            }
            else if (found.Kind == TomlKind.ArrayOfTables)
            {
                // Key addressing on an array-of-tables container targets its last
                // element (the same rule the read path uses).
                anchorParentId = TomlPathWalker.LastArrayElement(_doc, anchorId);
            }
            else if (found.Kind == TomlKind.InlineTable && anchorStatus == TomlResolveStatus.Found)
            {
                // The anchor IS the missing leaf's inline host (only the leaf is missing):
                // the new entry is appended inside the braces.
                InsertInlineEntry(anchorId, pathArr[^1], value);
                return;
            }
            else
            {
                // Inline ancestors cannot host deeper dotted-key creation (a missing level
                // inside an inline table would need a nested structure), and other kinds
                // cannot host inserts at all.
                throw ThrowHelper.UnsupportedEdit(
                    $"Cannot create '{BuildPath(pathArr)}' inside an inline table.");
            }
        }

        // Anchor: the last statement of the deepest existing table (root when none).
        // Root anchor: the full dotted path ("log.at = ..."). Header-table anchor: the
        // missing segments relative to the anchor followed by the leaf, re-emitted as a
        // dotted key so no intermediate level is lost ("tls.enabled = v" inside [[t]]).
        string[] dottedKey;
        if (anchorParentId == 0)
        {
            dottedKey = pathArr;   // owned by this call and stored read-only below
        }
        else
        {
            // Segments the anchor already covers come from the cached dotted-key prefix
            // (RelativeKeyPrefix re-emits the dotted-key-table prefix); the remaining
            // missing middle segments and the leaf (pathArr[anchorDepth..]) are preserved.
            string[] prefix = GetKeyPrefix(anchorParentId);
            dottedKey = new string[prefix.Length + pathArr.Length - anchorDepth];
            Array.Copy(prefix, dottedKey, prefix.Length);
            Array.Copy(pathArr, anchorDepth, dottedKey, prefix.Length, pathArr.Length - anchorDepth);
        }

        var (at, newline) = GetInsertPoint(anchorParentId);

        var stagedKey = PatchKey.ForPath(pathArr);
        var line = TomlPatchBuilder.EncodeKeyValueLine(dottedKey, value);
        if (_stagedInserts is not null && _stagedInserts.TryGetValue(stagedKey, out var staged) && staged.Active)
        {
            staged.Buffer.UpdateLine(staged.LineIndex, line);
            return;
        }

        var buffer = GetBufferAt(at, newline, rootLane: anchorParentId == 0);
        int lineIndex = AppendInsertLine(buffer, line, blankLineBefore: false);
        StagedInserts.Add(stagedKey, new StagedInsert(buffer, lineIndex, dottedKey));
    }

    /// <summary>
    /// Stages removal of an exact node's statement line (anchored element writes, where
    /// logical paths would address the container's last element instead of this element).
    /// A direct member of an inline-table value removes through the brace-interior
    /// interval builder instead (the same rule <see cref="Remove"/> applies).
    /// </summary>
    internal void RemoveNode(int nodeId)
    {
        var node = _doc.GetNode(nodeId);

        // Keys inside an inline-table value: a DIRECT member (its parent is the inline
        // table itself and the parser recorded a member entry span) removes through the
        // brace-interior interval builder; dotted-key intermediates and dotted-key leaves
        // own no removable span of their own and stay rejected. The whole inline-table
        // value line ("point = { ... }") has a non-inline parent, so it never reaches
        // this branch.
        if (TomlPathWalker.HasInlineAncestor(_doc, node.ParentId))
        {
            if (TryStageInlineMemberRemoval(nodeId, node))
            {
                return;
            }

            throw ThrowHelper.UnsupportedEdit(
                $"Cannot remove '{_doc.GetValuePath(nodeId)}': removing keys inside an inline table is not supported; " +
                "replace the whole inline-table value instead.");
        }

        if (node.StatementLength <= 0 || node.Kind is TomlKind.Table or TomlKind.ArrayOfTables)
        {
            throw ThrowHelper.UnsupportedEdit(
                $"Cannot remove '{_doc.GetValuePath(nodeId)}': removing table headers is not supported.");
        }

        PatchesByTarget[PatchKey.ForNode(nodeId)] = TomlPatchBuilder.RemoveStatement(_doc.SourceArray, node);
    }

    /// <summary>
    /// Stages removal of an existing key's statement line — or, for a direct member of an
    /// inline-table value, the member's brace-interior interval (entry span + separators).
    /// </summary>
    public void Remove(ReadOnlySpan<string> path)
    {
        var pathArr = CopyPath(path);
        ValidateNonEmpty(pathArr);

        // A key inserted earlier in THIS transaction has no baseline node: cancel its
        // buffered line instead (Add followed by Remove is a no-op for the document).
        var stagedKey = PatchKey.ForPath(pathArr);
        if (_stagedInserts is not null && _stagedInserts.TryGetValue(stagedKey, out var staged) && staged.Active)
        {
            staged.Buffer.DeactivateLine(staged.LineIndex);
            _activeInsertLines--;
            staged.Active = false;
            _stagedInserts.Remove(stagedKey);
            return;
        }

        // Same cancellation for an inline-table member staged earlier in THIS transaction
        // (the staged entry lives in _pendingInlineInserts, not in the line lanes).
        int parentLength = pathArr.Length - 1;
        if (_pendingInlineInserts is not null && parentLength > 0
            && TomlPathWalker.ResolveTable(_doc, pathArr.AsSpan(0, parentLength), out int inlineHostId, out _, out _)
                == TomlResolveStatus.Found
            && _pendingInlineInserts.TryGetValue(inlineHostId, out var inlineEntries))
        {
            for (int i = 0; i < inlineEntries.Count; i++)
            {
                if (string.Equals(inlineEntries[i].Key, pathArr[^1], StringComparison.Ordinal))
                {
                    inlineEntries.RemoveAt(i);
                    if (inlineEntries.Count == 0)
                    {
                        _pendingInlineInserts.Remove(inlineHostId);
                    }
                    return;
                }
            }
        }

        int nodeId = TomlPathWalker.ResolveValue(_doc, pathArr);
        if (nodeId < 0)
        {
            throw ThrowHelper.KeyNotFound(BuildPath(pathArr));
        }

        var node = _doc.GetNode(nodeId);

        // Keys inside an inline-table value: a DIRECT member (its parent is the inline
        // table itself, the parser recorded a member entry span, and the node is a value
        // kind) removes through the brace-interior interval builder, which claims the
        // member's separators with it so no comma dangles. Dotted-key intermediates
        // ("a = { b.c = 1 }" removing b) and dotted-key leaves keep the rejection below.
        // The whole inline-table VALUE line ("point = { ... }") is a standalone statement
        // whose own parent is not inline, so it removes cleanly and stays allowed.
        // Checked BEFORE the header rejection below: a dotted-key intermediate inside an
        // inline table is Kind=Table, and the inline reason is the accurate one for it —
        // the same rule RemoveNode applies, so both paths behave and report identically.
        if (TomlPathWalker.HasInlineAncestor(_doc, node.ParentId))
        {
            if (TryStageInlineMemberRemoval(nodeId, node))
            {
                return;
            }

            throw ThrowHelper.UnsupportedEdit(
                $"Cannot remove '{BuildPath(pathArr)}': removing keys inside an inline table is not supported; " +
                "replace the whole inline-table value instead.");
        }

        if (node.StatementLength <= 0)
        {
            throw ThrowHelper.UnsupportedEdit(
                $"Cannot remove '{BuildPath(pathArr)}': removing table headers is not supported.");
        }

        // A table node (header, dotted-key intermediate, array-of-tables container) can own a
        // statement span even though the statement belongs to a deeper key/value line. Removing
        // it would delete that line and orphan the table's remaining keys, so headers are
        // rejected explicitly instead of relying on the statement span.
        if (node.Kind is TomlKind.Table or TomlKind.ArrayOfTables)
        {
            throw ThrowHelper.UnsupportedEdit(
                $"Cannot remove '{BuildPath(pathArr)}': removing table headers is not supported.");
        }

        // Keyed by the baseline node: a later Set/Upsert of the same key replaces this
        // delete (last operation on an existing key wins), and two removals coalesce.
        PatchesByTarget[PatchKey.ForNode(nodeId)] = TomlPatchBuilder.RemoveStatement(_doc.SourceArray, node);
    }
}
