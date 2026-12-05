namespace Tomlite;

// Commit: sorted patch construction and validation.

partial class TomlEdit
{
    // ------------------------------------------------------------------
    // Commit
    // ------------------------------------------------------------------

    /// <summary>Builds the sorted, validated patch list. Called once by TomlDocument.Edit.</summary>
    internal IReadOnlyList<TomlPatch> BuildSortedPatches()
    {
        // Late mixed-transaction re-check (mirrors the AppendInlineInsertPatches re-check):
        // a whole-value replace/remove staged AFTER an inline-member removal overlaps the
        // member's deletion interval; fail with the intent instead of the generic overlap.
        ValidateNoInlineMemberMixing();

        int capacity = (_patchesByTarget?.Count ?? 0)
            + (_rootInsertBuffers?.Count ?? 0)
            + (_insertBuffers?.Count ?? 0);
        var all = new List<TomlPatch>(capacity);
        if (_patchesByTarget is not null)
        {
            all.AddRange(_patchesByTarget.Values);
        }

        // Root-lane lines render first: at a shared offset root keys must precede section
        // headers appended at the document end (TOML: keys before the first header).
        Dictionary<int, TomlPatch>? rootPatchesByOffset = null;
        if (_rootInsertBuffers is { Count: > 0 })
        {
            foreach (var buffer in _rootInsertBuffers)
            {
                if (buffer.TryBuildPatch(out var rootPatch))
                {
                    (rootPatchesByOffset ??= new Dictionary<int, TomlPatch>(_rootInsertBuffers.Count))
                        [rootPatch.Start] = rootPatch;
                }
            }
        }

        if (_insertBuffers is { Count: > 0 })
        {
            foreach (var buffer in _insertBuffers)
            {
                if (!buffer.TryBuildPatch(out var insertPatch))
                {
                    continue;
                }

                // Keys owned by the baseline (root or the final existing table) precede
                // appended headers at a shared EOF offset. The merge renders the keys,
                // one blank separator, then the header block without its leading prefix.
                if (rootPatchesByOffset is not null && rootPatchesByOffset.Remove(insertPatch.Start, out var rootAtSameOffset))
                {
                    insertPatch = MergeRootAndHeaderPatches(rootAtSameOffset, insertPatch);
                }
                all.Add(insertPatch);
            }
        }

        // Root-only patches (no header staged at the same offset) are added after the merge
        // pass so every remaining entry is an independent insert.
        if (rootPatchesByOffset is { Count: > 0 })
        {
            all.AddRange(rootPatchesByOffset.Values);
        }

        // Inline-table member inserts render last (pure insertions inside braces; the sort
        // below orders them deterministically against any other patches).
        AppendInlineInsertPatches(all);

        // Stamp join-order numbers (list position = insertion order), then sort
        // deterministically: by offset, zero-length inserts before replacements at the
        // same offset (validation consumes from the front), then by insertion order.
        // List.Sort is unstable, so the explicit sequence is what makes the outcome
        // of equal-key patches reproducible.
        for (int i = 0; i < all.Count; i++)
        {
            all[i] = all[i].WithSequence(i);
        }
        all.Sort(static (a, b) =>
        {
            int cmp = a.Start.CompareTo(b.Start);
            if (cmp != 0) return cmp;
            cmp = (a.Length == 0 ? 0 : 1).CompareTo(b.Length == 0 ? 0 : 1);
            return cmp != 0 ? cmp : a.Sequence.CompareTo(b.Sequence);
        });
        return all;
    }

    /// <summary>
    /// Commit-time guard for a whole-value patch staged on an inline table AFTER one of
    /// its members was removed in the same transaction. The removal's eager guard only
    /// sees the orders it can (whole-value first); the member deletion interval lies
    /// inside the host's value span, so the two patches would overlap. Inline-member
    /// removals are exactly the Node-keyed deletions whose node's parent is an inline
    /// table, which keeps this scan false-positive-free.
    /// </summary>
    private void ValidateNoInlineMemberMixing()
    {
        if (_patchesByTarget is not { Count: > 0 })
        {
            return;
        }

        foreach (var target in _patchesByTarget)
        {
            if (!target.Key.IsNode)
            {
                continue;
            }
            var patch = target.Value;
            if (patch.Length <= 0 || patch.NewBytes.Length > 0)
            {
                continue;
            }

            int hostId = _doc.GetNode(target.Key.NodeId).ParentId;
            if (hostId > 0 && _doc.GetNode(hostId).Kind == TomlKind.InlineTable
                && _patchesByTarget.ContainsKey(PatchKey.ForNode(hostId)))
            {
                throw ThrowHelper.UnsupportedEdit(
                    $"Cannot remove '{_doc.GetValuePath(target.Key.NodeId)}': the whole inline table is being " +
                    "replaced or removed in the same transaction; combine the operations outside it.");
            }
        }
    }

    internal bool IsEmpty
        => (_patchesByTarget is null || _patchesByTarget.Count == 0)
           && _activeInsertLines == 0
           && (_pendingInlineInserts is null || _pendingInlineInserts.Count == 0);

    /// <summary>Verifies pending EnsureSection paths resolve against the committed baseline.</summary>
    internal void ResolvePendingSections(TomlDocument committedDoc)
    {
        if (_pendingSections is null)
        {
            return;
        }

        foreach (var path in _pendingSections)
        {
            var status = TomlPathWalker.ResolveTable(committedDoc, path, out _, out _, out _);
            if (status != TomlResolveStatus.Found)
            {
                throw ThrowHelper.UnsupportedEdit(
                    $"Internal error: section '{BuildPath(path)}' missing after commit.");
            }
        }
    }
}
