namespace Tomlite;

// Staging internals: insertion planning, buffers, pending sections.

partial class TomlEdit
{
    // ------------------------------------------------------------------
    // Staging internals
    // ------------------------------------------------------------------

    /// <summary>
    /// Stages a key line for a path that is missing from the baseline. The full logical
    /// path is recorded as a structured key, which is what makes repeated operations on the
    /// same new key deterministic:
    /// <list type="bullet">
    /// <item>a second <see cref="Upsert"/> rewrites the buffered line (last write wins, one line);</item>
    /// <item>a second <see cref="Add"/> throws (the key already exists in this transaction);</item>
    /// <item><see cref="Remove"/> cancels the buffered line (the transaction is a no-op for it).</item>
    /// </list>
    /// </summary>
    private void StageInsert(string[] pathArr, TomlValue value)
    {
        var stagedKey = PatchKey.ForPath(pathArr);
        if (_stagedInserts is not null && _stagedInserts.TryGetValue(stagedKey, out var staged) && staged.Active)
        {
            // Same new key, same transaction: replace the buffered line instead of emitting
            // a second assignment (which would be a duplicate-key reparse failure).
            staged.Buffer.UpdateLine(staged.LineIndex, TomlPatchBuilder.EncodeKeyValueLine(staged.KeySegments, value));
            return;
        }

        // Split into parent path + last segment (probed as a span; no parent array copy).
        int parentLength = pathArr.Length - 1;
        string lastSegment = pathArr[^1];

        var status = TomlPathWalker.ResolveTable(_doc, pathArr.AsSpan(0, parentLength), out int parentId, out int failedIndex, out var actualKind);
        if (status == TomlResolveStatus.NotATable)
        {
            throw ThrowHelper.TypeMismatch(BuildPath(pathArr, failedIndex + 1), TomlKind.Table, actualKind);
        }
        if (status == TomlResolveStatus.Missing)
        {
            // Pending headers share one EOF buffer, but each owns its key lines even
            // when other headers have been staged since this section was ensured.
            if (FindPendingAncestor(pathArr) is { } pending)
            {
                var rel = pathArr[pending.Path.Length..];
                var pendingLine = TomlPatchBuilder.EncodeKeyValueLine(rel, value);
                var eof = GetEofBuffer();
                int lineIndex = AppendInsertLine(eof, pendingLine, blankLineBefore: false, afterLine: pending.Tail);
                _pendingByPath![PatchKey.ForPath(pending.Path)] = (pending.Path, lineIndex);
                StagedInserts.Add(stagedKey, new StagedInsert(eof, lineIndex, rel));
                return;
            }
            throw ThrowHelper.KeyNotFound(BuildPath(pathArr, parentLength));
        }

        var parentNode = _doc.GetNode(parentId);
        if (parentNode.Kind == TomlKind.InlineTable)
        {
            // Add/missing-key Upsert into an existing inline table: the new entry is
            // appended inside the braces (the line-based lanes below cannot host it).
            InsertInlineEntry(parentId, lastSegment, value);
            return;
        }

        var keySegments = GetKeySegments(parentId, lastSegment);

        // Root special case: before the first header (contract §4). The insertion point
        // (tail statement end, or first header for the root lane) is cached per parent —
        // see _insertPointByParent.
        var (at, newline) = GetInsertPoint(parentId);

        var line = TomlPatchBuilder.EncodeKeyValueLine(keySegments, value);
        var buffer = GetBufferAt(at, newline, rootLane: parentId == 0);
        int index = AppendInsertLine(buffer, line, blankLineBefore: false);
        StagedInserts.Add(stagedKey, new StagedInsert(buffer, index, keySegments));
    }

    /// <summary>
    /// The longest prefix of <paramref name="path"/> staged as a pending section in this
    /// transaction, or null. Pending headers exist only at commit, so inserts targeting
    /// them must merge into the shared EOF buffer. Prefix probes use the same structured
    /// path identity as the staged-insert table (no separator joining, so segments that
    /// contain control characters cannot collide with a different multi-segment path);
    /// each probe borrows <see cref="_pendingProbeScratch"/> with a logical length instead
    /// of allocating a <c>path[..i]</c> slice per prefix.
    /// </summary>
    private (string[] Path, int Tail)? FindPendingAncestor(string[] path)
    {
        if (_pendingByPath is null || _pendingByPath.Count == 0)
        {
            return null;
        }

        // Longest-first: a deeper pending prefix must win, otherwise a key line would be
        // staged between a pending parent header and its pending child header.
        int maxPrefix = path.Length - 1;
        if (_pendingProbeScratch is null || _pendingProbeScratch.Length < maxPrefix)
        {
            _pendingProbeScratch = new string[maxPrefix];
        }
        var scratch = _pendingProbeScratch;

        for (int i = maxPrefix; i >= 1; i--)
        {
            for (int j = 0; j < i; j++)
            {
                scratch[j] = path[j];
            }
            if (_pendingByPath.TryGetValue(PatchKey.ForPathPrefix(scratch, i), out var pending))
            {
                return pending;
            }
        }
        return null;
    }

    /// <summary>
    /// The key expression for a new key in <paramref name="parentId"/>, with the
    /// dotted-key prefix cached per parent for this transaction (see
    /// <see cref="_keyPrefixByParent"/>).
    /// </summary>
    private string[] GetKeySegments(int parentId, string lastSegment)
    {
        if (parentId <= 0)
        {
            return new[] { lastSegment };
        }

        string[] prefix = GetKeyPrefix(parentId);
        var segments = new string[prefix.Length + 1];
        Array.Copy(prefix, segments, prefix.Length);
        segments[^1] = lastSegment;
        return segments;
    }

    private string[] GetKeyPrefix(int parentId)
    {
        if (_keyPrefixByParent is not null && _keyPrefixByParent.TryGetValue(parentId, out var prefix))
        {
            return prefix;
        }

        prefix = TomlPatchBuilder.RelativeKeyPrefix(_doc, parentId);
        (_keyPrefixByParent ??= new())[parentId] = prefix;
        return prefix;
    }

    /// <summary>
    /// The insertion point (absolute offset + newline style) for a new key line in
    /// <paramref name="parentId"/> (0 = the root lane): the end of the table's tail
    /// statement, or the first header's leading trivia for the root lane. Cached per
    /// parent for this transaction — the baseline cannot change while staging, so repeated
    /// inserts into the same table skip the tail-subtree scan (and the whole-document
    /// first-header scan on the root lane).
    /// </summary>
    private (int At, byte[] Newline) GetInsertPoint(int parentId)
    {
        if (_insertPointByParent is not null && _insertPointByParent.TryGetValue(parentId, out var cached))
        {
            return cached;
        }

        int at;
        if (parentId == 0)
        {
            at = TomlPatchBuilder.RootInsertionPoint(_doc, _doc.Source);
        }
        else
        {
            int tailNodeId = TomlPatchBuilder.FindTableTailNode(_doc, parentId);
            at = TomlPatchBuilder.StatementEnd(_doc.GetNode(tailNodeId));
        }

        var point = (At: at, Newline: TomlPatchBuilder.DetectNewline(_doc.Source, at));
        (_insertPointByParent ??= new())[parentId] = point;
        return point;
    }

    /// <summary>
    /// The insertion buffer for an absolute offset (one buffer per offset, so every line
    /// that lands there becomes one ordered insert patch). Root-level keys and existing-table
    /// keys at EOF use a leading lane so they precede newly appended section headers.
    /// </summary>
    private TomlInsertBuffer GetBufferAt(int at, byte[] newline, bool rootLane = false)
    {
        // Existing-table keys at EOF must precede newly appended headers, just as
        // root keys do. Reuse the leading-key lane and its separator-aware merge.
        rootLane |= at == _doc.SourceArray.Length;
        var byOffset = rootLane
            ? (_rootBuffersByOffset ??= new())
            : (_insertBuffersByOffset ??= new());
        if (byOffset.TryGetValue(at, out var buffer))
        {
            return buffer;
        }

        buffer = new TomlInsertBuffer(_doc.Source, at, newline);
        byOffset.Add(at, buffer);
        if (rootLane)
        {
            (_rootInsertBuffers ??= new()).Add(buffer);
            (_rootLaneNewlines ??= new())[at] = newline;
        }
        else
        {
            (_insertBuffers ??= new()).Add(buffer);
        }
        return buffer;
    }

    /// <summary>
    /// Merges the root-key insert and the header insert that share one offset into a single
    /// patch: root bytes, one blank separator line, then the header block without its own
    /// leading terminator/blank-line prefix (that prefix describes the baseline, which the
    /// root lines now precede).
    /// </summary>
    private TomlPatch MergeRootAndHeaderPatches(TomlPatch rootPatch, TomlPatch headerPatch)
    {
        const byte Lf = (byte)10;
        const byte Cr = (byte)13;

        var newline = _rootLaneNewlines is not null && _rootLaneNewlines.TryGetValue(rootPatch.Start, out var style)
            ? style
            : TomlPatchBuilder.LfNewline;

        // Skip the header block's leading terminator / blank-line prefix: it was computed
        // against a baseline that the root key lines now come after.
        var headerBytes = headerPatch.NewBytes.AsSpan();
        int skip = 0;
        while (skip < headerBytes.Length)
        {
            if (headerBytes[skip] == Lf)
            {
                skip++;
                continue;
            }
            if (headerBytes[skip] == Cr && skip + 1 < headerBytes.Length && headerBytes[skip + 1] == Lf)
            {
                skip += 2;
                continue;
            }
            break;
        }

        var rootBytes = rootPatch.NewBytes;
        var merged = new byte[rootBytes.Length + newline.Length + (headerBytes.Length - skip)];
        rootBytes.CopyTo(merged, 0);
        newline.CopyTo(merged, rootBytes.Length);
        headerBytes[skip..].CopyTo(merged.AsSpan(rootBytes.Length + newline.Length));
        return new TomlPatch(rootPatch.Start, 0, merged, rootPatch.Sequence);
    }

    private int AppendInsertLine(TomlInsertBuffer buffer, byte[] line, bool blankLineBefore, int? afterLine = null)
    {
        _activeInsertLines++;
        return afterLine is { } after
            ? buffer.InsertLineAfter(after, line, blankLineBefore)
            : buffer.AppendLine(line, blankLineBefore);
    }
}
