namespace Tomlite;

// Inline-table member staging (insert / removal) shared by path and cursor paths.

partial class TomlEdit
{
    // ------------------------------------------------------------------
    // Inline-table member removal
    // ------------------------------------------------------------------

    /// <summary>
    /// Stages removal of a DIRECT member of an inline-table value: the member's whole
    /// entry span (<c>k = v</c>, key start through value end) plus the separator bytes
    /// around it that would otherwise dangle. Returns false when the node is not a
    /// removable direct member — a dotted-key intermediate table or a node without the
    /// parser's member entry span — so the caller rejects with the standard inline
    /// message. Both removal paths (<see cref="Remove"/> and <see cref="RemoveNode"/>)
    /// route here, so their behavior is identical by construction.
    /// </summary>
    private bool TryStageInlineMemberRemoval(int nodeId, in NodeEntry node)
    {
        var host = _doc.GetNode(node.ParentId);
        if (host.Kind != TomlKind.InlineTable
            || node.StatementLength <= 0
            || node.Kind is TomlKind.Table or TomlKind.ArrayOfTables)
        {
            return false;
        }

        // Mixed-transaction guards (mirroring InsertInlineEntry's whole-replace guard).
        // A staged member insert shares the brace interior with this deletion and had its
        // comma placement planned against the baseline, so either staging order is
        // rejected eagerly; a whole-value patch on the host overlaps the member interval
        // and is likewise rejected.
        if (_pendingInlineInserts is not null && _pendingInlineInserts.ContainsKey(node.ParentId))
        {
            throw ThrowHelper.UnsupportedEdit(
                $"Cannot remove '{_doc.GetValuePath(nodeId)}': another member of the same inline table is " +
                "being appended in the same transaction; combine the operations outside it.");
        }
        if (PatchesByTarget.ContainsKey(PatchKey.ForNode(node.ParentId)))
        {
            throw ThrowHelper.UnsupportedEdit(
                $"Cannot remove '{_doc.GetValuePath(nodeId)}': the whole inline table is being replaced or " +
                "removed in the same transaction; combine the operations outside it.");
        }

        PatchesByTarget[PatchKey.ForNode(nodeId)] = BuildInlineMemberRemoval(node.ParentId, host, nodeId, node);
        return true;
    }

    /// <summary>
    /// Computes the byte-exact deletion interval for one direct member of an inline
    /// table, against the immutable baseline. Separator rules:
    /// <list type="bullet">
    /// <item>member followed by a comma with a successor member: the member span, its
    /// comma and the gap up to the successor's key start go together (first/middle
    /// members);</item>
    /// <item>member followed by a TOML 1.1 trailing comma: the member span, the trailing
    /// comma and the gap up to the closing brace go together;</item>
    /// <item>last member: the PREVIOUS comma, the gap after it and the member span —
    /// deleting forward would leave that comma dangling before <c>}</c>, which TOML 1.0
    /// rejects;</item>
    /// <item>only member: just the member span; the brace-interior whitespace bytes stay
    /// untouched (lossless philosophy).</item>
    /// </list>
    /// <para>
    /// Gap scans are forward-only and skip whitespace plus whole comments, so a
    /// <c>,</c>, <c>}</c> or <c>#</c> inside a member's string literal is never seen
    /// (the member span already ends past the literal). Comment ownership follows the
    /// gap the comment lives in: a comment between the member and its comma is deleted
    /// with the member, a comment between the last member and <c>}</c> stays as residual
    /// brace-interior trivia.
    /// </para>
    /// </summary>
    private TomlPatch BuildInlineMemberRemoval(int hostNodeId, in NodeEntry host, int memberId, in NodeEntry member)
    {
        var source = _doc.SourceArray;
        int braceEnd = host.ValueStart + host.ValueLength - 1;
        if (host.ValueLength < 2 || braceEnd >= source.Length
            || source[host.ValueStart] != (byte)'{' || source[braceEnd] != (byte)'}')
        {
            throw ThrowHelper.UnsupportedEdit(
                $"Internal error: inline table '{_doc.GetValuePath(hostNodeId)}' does not end with '}}'.");
        }

        int start = member.StatementStart;
        int end = start + member.StatementLength;
        if (start <= host.ValueStart || end > braceEnd)
        {
            throw ThrowHelper.UnsupportedEdit(
                $"Internal error: member '{_doc.GetValuePath(memberId)}' spans outside its inline table.");
        }

        // The member's trailing separator: gap trivia, then ',' (a successor exists) or
        // '}' (this is the last member).
        int comma = SkipInlineGap(source, end, braceEnd);
        if (comma < braceEnd && source[comma] == (byte)',')
        {
            int successor = SkipInlineGap(source, comma + 1, braceEnd);
            if (successor < braceEnd && source[successor] != (byte)'}')
            {
                // Mid-table separator: delete through the successor's key start.
                return TomlPatch.Delete(start, successor - start);
            }

            // TOML 1.1 trailing comma: delete through the byte before the closing brace.
            return TomlPatch.Delete(start, braceEnd - start);
        }

        // Last (or only) member. The true predecessor's end comes from the entry spans
        // of the host's descendants: a dotted-key intermediate reused by later entries
        // keeps its FIRST entry's span on itself, so the walk must descend into the
        // intermediate tables to find the immediately preceding entry.
        int previousEnd = FindPreviousEntryEnd(hostNodeId, start);
        if (previousEnd < 0)
        {
            // Only member: delete the span alone, keeping the brace-interior bytes.
            return TomlPatch.Delete(start, end - start);
        }

        comma = SkipInlineGap(source, previousEnd, braceEnd);
        if (comma >= braceEnd || source[comma] != (byte)',')
        {
            throw ThrowHelper.UnsupportedEdit(
                "Internal error: inline table members must be separated by commas.");
        }

        return TomlPatch.Delete(comma, end - comma);
    }

    /// <summary>
    /// Skips separator trivia inside an inline-table brace interior (spaces, tabs, line
    /// terminators and whole comments) and returns the offset of the next structural
    /// byte, or <paramref name="limit"/> when none follows. Strings never occur in these
    /// gaps: they are separator regions only.
    /// </summary>
    private static int SkipInlineGap(ReadOnlySpan<byte> source, int from, int limit)
    {
        int i = from;
        while (i < limit)
        {
            byte b = source[i];
            if (b == (byte)' ' || b == (byte)'\t' || b == (byte)'\n' || b == (byte)'\r')
            {
                i++;
            }
            else if (b == (byte)'#')
            {
                while (i < limit && source[i] != (byte)'\n')
                {
                    i++;
                }
            }
            else
            {
                break;
            }
        }
        return i;
    }

    /// <summary>
    /// The end offset of the inline-table entry immediately before <paramref name="before"/>
    /// — the largest descendant entry-span end below it — or -1 when the target is the
    /// first entry. Span ends nest (an array/inline-table value's internal spans lie
    /// strictly inside their entry), so the maximum always belongs to a sibling entry;
    /// only dotted-key intermediate tables need descending into, because a reused
    /// intermediate keeps its first entry's span while later leaves carry their own.
    /// </summary>
    private int FindPreviousEntryEnd(int hostNodeId, int before)
    {
        int best = -1;
        int budget = _doc.ParseResult.NodeCount + 1;
        WalkEntryEnds(hostNodeId, before, ref best, ref budget, depth: 0);
        return best;
    }

    private void WalkEntryEnds(int parentId, int before, ref int best, ref int budget, int depth)
    {
        // The cap matches the parser's hard depth limit: every node of a document that
        // parsed legally is shallower than this, so reaching it means a corrupted node
        // index. Fail loudly instead of returning: a truncated walk picks the wrong
        // predecessor span and the commit would silently delete a healthy entry.
        if (depth > TomlDepthLimits.MaxParseDepthHardLimit)
        {
            throw ThrowHelper.UnsupportedEdit(
                $"Internal error: entry-end walk exceeded the parse depth limit of " +
                $"{TomlDepthLimits.MaxParseDepthHardLimit}; the node index is corrupted.");
        }

        if (--budget < 0)
        {
            return;
        }

        int count = _doc.ParseResult.NodeCount;
        int child = _doc.GetNode(parentId).FirstChildId;
        int guard = 0;
        while (child >= 0 && guard++ <= count)
        {
            var node = _doc.GetNode(child);
            if (node.StatementLength > 0)
            {
                int end = node.StatementStart + node.StatementLength;
                if (end < before && end > best)
                {
                    best = end;
                }
            }

            if (node.Kind == TomlKind.Table)
            {
                WalkEntryEnds(child, before, ref best, ref budget, depth + 1);
            }

            child = node.NextSiblingId;
        }
    }

    /// <summary>
    /// True when a direct member of <paramref name="inlineNodeId"/> has a staged removal
    /// patch in this transaction. The patch table is the source of truth (a later Set on
    /// the same member replaces the deletion), so this cannot go stale without side
    /// state. Inline-member removals are exactly the Node-keyed deletion patches whose
    /// node's parent is this inline table: whole-line removals never have an inline-table
    /// parent, and member value replacements are not deletions.
    /// </summary>
    private bool HasStagedMemberRemoval(int inlineNodeId)
    {
        if (_patchesByTarget is not { Count: > 0 })
        {
            return false;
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
            if (_doc.GetNode(target.Key.NodeId).ParentId == inlineNodeId)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Stages a raw span replacement (absolute offsets into the source).</summary>
    internal void ReplaceValueSpan(int start, int length, TomlValue value)
    {
        PatchesByTarget[PatchKey.ForSpan(start, length)] =
            TomlPatch.Replace(start, length, TomlValueEncoder.EncodeValue(value));
    }

    /// <summary>
    /// Stages a direct value-token replacement of an exact node (anchored write).
    /// Keyed by the baseline node id, so repeated writes to the same node coalesce even when
    /// the caller's path text differs (or contains separator characters).
    /// </summary>
    internal void ReplaceNodeValue(int nodeId, byte[] encoded)
    {
        var node = _doc.GetNode(nodeId);
        if (node.ValueLength <= 0)
        {
            throw ThrowHelper.UnsupportedEdit(
                $"Cannot replace '{_doc.GetValuePath(nodeId)}': it is a table header, not a value.");
        }

        PatchesByTarget[PatchKey.ForNode(nodeId)] = TomlPatch.Replace(node.ValueStart, node.ValueLength, encoded);
    }

    /// <summary>Upserts a single value token directly in the specified table node.</summary>
    internal void UpsertNode(int tableNodeId, string key, byte[] encoded)
    {
        if (_doc.TryFindDirectChild(tableNodeId, key, out int childId))
        {
            ReplaceNodeValue(childId, encoded);
        }
        else if (_doc.GetNode(tableNodeId).Kind == TomlKind.InlineTable)
        {
            InsertInlineEntry(tableNodeId, key, encoded);
        }
        else
        {
            InsertNode(tableNodeId, key, encoded);
        }
    }

    /// <summary>
    /// Stages a <c>key = value</c> line inserted at the tail of an EXACT table node —
    /// an array-of-tables element or a header-defined plain table. Unlike path staging
    /// (which resolves an array-of-tables container to its LAST element), the anchor is
    /// the node id itself, so the line lands in THIS element even when a logical path
    /// would have addressed a different one. Existing dotted-key parents re-emit their
    /// dotted prefix, mirroring <see cref="StageInsert"/>.
    /// </summary>
    /// <exception cref="TomlUnsupportedEditException">The anchor is not an insertable table.</exception>
    internal void InsertNode(int tableNodeId, string key, ReadOnlySpan<byte> encoded)
    {
        if (tableNodeId < 0)
        {
            throw ThrowHelper.UnsupportedEdit("An anchored key insert requires an existing table node.");
        }

        var node = _doc.GetNode(tableNodeId);
        if (node.Kind == TomlKind.ArrayOfTables)
        {
            // Container addressing follows the read path: the last element hosts the key.
            tableNodeId = TomlPathWalker.LastArrayElement(_doc, tableNodeId);
            node = _doc.GetNode(tableNodeId);
        }

        if (node.Kind != TomlKind.Table)
        {
            throw ThrowHelper.UnsupportedEdit(
                $"Cannot insert a key into '{_doc.GetValuePath(tableNodeId)}': it is a {node.Kind}, not a table. " +
                "Inline tables support single-level member inserts via the inline path instead.");
        }

        // The key expression: dotted prefix for dotted-key parents, bare key for tables
        // that own a header/element section (same rule as StageInsert's GetKeySegments).
        string[] segments = GetKeySegments(tableNodeId, key);
        var (at, newline) = GetInsertPoint(tableNodeId);
        byte[] line = TomlPatchBuilder.EncodeKeyValueLine(segments, encoded);

        var nodeKey = (tableNodeId, key);
        if (_stagedNodeInserts is not null
            && _stagedNodeInserts.TryGetValue(nodeKey, out var staged)
            && staged.Active)
        {
            // Same key inserted twice into the same element in one transaction: last wins.
            staged.Buffer.UpdateLine(staged.LineIndex, line);
            return;
        }

        var buffer = GetBufferAt(at, newline, rootLane: tableNodeId == 0);
        int lineIndex = AppendInsertLine(buffer, line, blankLineBefore: false);
        (_stagedNodeInserts ??= new())[nodeKey] = new StagedInsert(buffer, lineIndex, segments);
    }

    /// <summary>
    /// Stages a new member entry appended inside an existing inline table's braces
    /// (TOML 1.1 self-contained syntax). Existing members are replaced in place
    /// (upsert semantics); the insertion itself is merged into ONE patch per inline
    /// table at commit, which also places the comma against the baseline content.
    /// </summary>
    /// <exception cref="TomlUnsupportedEditException">Mixed with a whole-value replacement of the same inline table in one transaction.</exception>
    internal void InsertInlineEntry(int inlineNodeId, string key, TomlValue value)
        => InsertInlineEntry(inlineNodeId, key, TomlValueEncoder.EncodeValue(value));

    private void InsertInlineEntry(int inlineNodeId, string key, ReadOnlySpan<byte> encoded)
    {
        var node = _doc.GetNode(inlineNodeId);
        if (node.Kind != TomlKind.InlineTable || node.ValueLength <= 0)
        {
            throw ThrowHelper.UnsupportedEdit(
                $"'{_doc.GetValuePath(inlineNodeId)}' is not an inline table value.");
        }

        if (PatchesByTarget.ContainsKey(PatchKey.ForNode(inlineNodeId)))
        {
            throw ThrowHelper.UnsupportedEdit(
                $"Cannot append '{key}' to '{_doc.GetValuePath(inlineNodeId)}': the whole inline table is " +
                "being replaced in the same transaction; combine the operations outside it.");
        }

        // A member removal staged earlier in this transaction shares the brace interior
        // with the new entry, and this insert's comma placement is planned against the
        // baseline that still contains the removed member.
        if (HasStagedMemberRemoval(inlineNodeId))
        {
            throw ThrowHelper.UnsupportedEdit(
                $"Cannot append '{key}' to '{_doc.GetValuePath(inlineNodeId)}': a member of the same inline " +
                "table is being removed in the same transaction; combine the operations outside it.");
        }

        byte[] line = TomlPatchBuilder.EncodeKeyValueLine([key], encoded);
        var entries = (_pendingInlineInserts ??= new()).TryGetValue(inlineNodeId, out var list)
            ? list
            : (_pendingInlineInserts[inlineNodeId] = new List<(string, byte[])>());
        for (int i = 0; i < entries.Count; i++)
        {
            if (string.Equals(entries[i].Key, key, StringComparison.Ordinal))
            {
                entries[i] = (key, line); // last write wins, one entry
                return;
            }
        }
        entries.Add((key, line));
    }

    /// <summary>
    /// Renders the staged inline-table member inserts into one insertion patch per inline
    /// table, placed right after the last non-whitespace byte before the closing brace.
    /// Comma handling against the (immutable) baseline content: empty braces get the bare
    /// entry text, a trailing comma gets a space, otherwise <c>", "</c> joins.
    /// </summary>
    private void AppendInlineInsertPatches(List<TomlPatch> all)
    {
        if (_pendingInlineInserts is null)
        {
            return;
        }

        var source = _doc.SourceArray;
        foreach (var (inlineNodeId, entries) in _pendingInlineInserts)
        {
            if (entries.Count == 0)
            {
                continue;
            }

            // Mixed whole-replace + member-insert on the same node would produce overlapping
            // patches; the entry-staging path guards this eagerly, and the commit re-checks
            // so a late replace (staged after the insert) fails loudly too.
            if (PatchesByTarget.ContainsKey(PatchKey.ForNode(inlineNodeId)))
            {
                throw ThrowHelper.UnsupportedEdit(
                    $"Cannot append members to '{_doc.GetValuePath(inlineNodeId)}': the whole inline table is " +
                    "being replaced in the same transaction; combine the operations outside it.");
            }

            var node = _doc.GetNode(inlineNodeId);
            int braceEnd = node.ValueStart + node.ValueLength - 1;
            if (braceEnd < node.ValueStart || source[braceEnd] != (byte)'}')
            {
                throw ThrowHelper.UnsupportedEdit(
                    $"Internal error: inline table '{_doc.GetValuePath(inlineNodeId)}' does not end with '}}'.");
            }

            // Forward scan to the last NON-COMMENT, non-whitespace byte before the closing
            // brace: a backward whitespace scan would land inside a trailing comment line
            // ("{ b = 1 # note\n}") and append the new member INTO the comment text, where
            // the re-parse would silently drop it. Strings are skipped whole so a ',' or
            // '}' inside a literal never masquerades as structure.
            int lastContentEnd = -1;   // offset AFTER the last content byte
            byte lastContent = 0;
            int i = node.ValueStart;
            while (i < braceEnd)
            {
                byte b = source[i];
                if (b == (byte)' ' || b == (byte)'\t' || b == (byte)'\n' || b == (byte)'\r')
                {
                    i++;
                }
                else if (b == (byte)'#')
                {
                    while (i < braceEnd && source[i] != (byte)'\n')
                    {
                        i++;
                    }
                }
                else if (b == (byte)'"' || b == (byte)'\'')
                {
                    i = TomlSourceMath.SkipStringLiteral(source, i);
                    lastContentEnd = i;
                    lastContent = source[i - 1];
                }
                else
                {
                    i++;
                    lastContentEnd = i;
                    lastContent = b;
                }
            }

            // Empty braces ("{}" / "{ }"): the only content byte IS the opening brace —
            // insert the entries with no comma. A ',' means a 1.1 trailing comma;
            // anything else is the last member, which needs a ", " separator.
            bool emptyBraces = lastContentEnd < 0 || lastContent == (byte)'{';

            int joinedLength = 0;
            for (int e = 0; e < entries.Count; e++)
            {
                joinedLength += entries[e].Line.Length + (e > 0 ? 2 : 0);
            }

            byte[] content;
            int at;
            if (emptyBraces)
            {
                // Empty braces: right after the opening brace — "{}" -> "{k1 = v1}",
                // "{ }" -> "{ k1 = v1 }". Whitespace already inside the braces earns the
                // entries one leading space; the gap bytes stay in the source as
                // trailing whitespace, so a multi-space gap keeps its original bytes
                // (nothing is normalized or duplicated). "{}" and gaps holding a
                // comment keep the bare insert.
                at = lastContentEnd;
                bool gapHasSpace = false;
                for (int g = Math.Max(lastContentEnd, node.ValueStart); g < braceEnd; g++)
                {
                    byte b = source[g];
                    if (b == (byte)'#')
                    {
                        gapHasSpace = false;
                        break;
                    }

                    if (b == (byte)' ' || b == (byte)'\t')
                    {
                        gapHasSpace = true;
                    }
                }

                content = new byte[(gapHasSpace ? 1 : 0) + joinedLength];
                int w = 0;
                if (gapHasSpace)
                {
                    content[w++] = (byte)' ';
                }

                for (int e = 0; e < entries.Count; e++)
                {
                    if (e > 0)
                    {
                        content[w++] = (byte)',';
                        content[w++] = (byte)' ';
                    }
                    entries[e].Line.CopyTo(content, w);
                    w += entries[e].Line.Length;
                }
            }
            else if (lastContent == (byte)',')
            {
                // TOML 1.1 trailing comma: "{ a = 1, }" -> "{ a = 1, k = v }".
                at = lastContentEnd;
                content = new byte[1 + joinedLength];
                content[0] = (byte)' ';
                int w = 1;
                for (int e = 0; e < entries.Count; e++)
                {
                    if (e > 0)
                    {
                        content[w++] = (byte)',';
                        content[w++] = (byte)' ';
                    }
                    entries[e].Line.CopyTo(content, w);
                    w += entries[e].Line.Length;
                }
            }
            else
            {
                // Non-empty, comma-terminated last member: "{ a = 1 }" -> "{ a = 1, k = v }".
                at = lastContentEnd;
                content = new byte[2 + joinedLength];
                content[0] = (byte)',';
                content[1] = (byte)' ';
                int w = 2;
                for (int e = 0; e < entries.Count; e++)
                {
                    if (e > 0)
                    {
                        content[w++] = (byte)',';
                        content[w++] = (byte)' ';
                    }
                    entries[e].Line.CopyTo(content, w);
                    w += entries[e].Line.Length;
                }
            }

            all.Add(TomlPatch.Insert(at, content));
        }
    }

    /// <summary>
    /// Stages a key = value line appended directly after the LAST statement in the
    /// document (used right after AppendArrayTableHeader to fill the new [[element]]).
    /// The key segments are relative to the element's header; multiple segments emit a
    /// dotted key (<c>tls.enabled = true</c>).
    /// </summary>
    internal void AppendLastHeaderKeyValue(ReadOnlySpan<string> keySegments, TomlValue value)
    {
        // Shares the EOF buffer so the header and its key lines form ONE ordered insert.
        if (keySegments.IsEmpty)
        {
            throw ThrowHelper.UnsupportedEdit("Cannot append a key-value line without a key.");
        }
        var line = TomlPatchBuilder.EncodeKeyValueLine(keySegments, value);
        AppendInsertLine(GetEofBuffer(), line, blankLineBefore: false);
    }

    /// <summary>
    /// Stages an "array of tables" header line ([[a.b]]) appended at the document end.
    /// Used by <see cref="TomlNode.AppendTable"/> to grow [[containers]] (creating the
    /// container itself when missing).
    /// </summary>
    internal void AppendArrayTableHeader(ReadOnlySpan<string> path)
    {
        var pathArr = CopyPath(path);
        ValidateNonEmpty(pathArr);

        var status = TomlPathWalker.ResolveTable(_doc, pathArr, out int nodeId, out _, out var actualKind);
        switch (status)
        {
            case TomlResolveStatus.Found:
                var node = _doc.GetNode(nodeId);
                if (node.Kind is not (TomlKind.Table or TomlKind.ArrayOfTables))
                {
                    throw ThrowHelper.TypeMismatch(BuildPath(pathArr), TomlKind.Table, actualKind);
                }
                break; // extending an existing table into an array is fine

            case TomlResolveStatus.NotATable:
                throw ThrowHelper.TypeMismatch(BuildPath(pathArr), TomlKind.Table, actualKind);

            case TomlResolveStatus.Missing:
                if (TomlPathWalker.HasInlineAncestor(_doc, nodeId))
                {
                    throw ThrowHelper.UnsupportedEdit("Cannot create an array of tables inside an inline table.");
                }
                break;
        }

        var insertion = TomlPatchBuilder.AppendArrayTableHeader(_doc.SourceArray, pathArr);
        var buffer = GetEofBuffer();
        AppendInsertLine(buffer, insertion.Line, blankLineBefore: _doc.SourceArray.Length > 0);
    }

    /// <summary>The shared EOF insertion buffer (created lazily; flushed at commit).</summary>
    private TomlInsertBuffer GetEofBuffer()
    {
        if (_eofBuffer is null)
        {
            int at = _doc.SourceArray.Length;
            _eofBuffer = new TomlInsertBuffer(_doc.Source, at, TomlPatchBuilder.DetectNewline(_doc.Source, at));
            (_insertBuffers ??= new()).Add(_eofBuffer);
        }
        return _eofBuffer;
    }

    /// <summary>Ensures a plain-table section exists; creates a missing header at the document end.</summary>
    public void EnsureSection(ReadOnlySpan<string> path)
    {
        var pathArr = CopyPath(path);
        ValidateNonEmpty(pathArr);

        var status = TomlPathWalker.ResolveTable(_doc, pathArr, out int nodeId, out _, out var actualKind);
        switch (status)
        {
            case TomlResolveStatus.Found:
                return;

            case TomlResolveStatus.NotATable:
                throw ThrowHelper.TypeMismatch(BuildPath(pathArr), TomlKind.Table, actualKind);

            case TomlResolveStatus.Missing:
                // Repeating EnsureSection for the same path inside one transaction must not
                // stage the header twice (that would emit a duplicate header and fail the
                // commit-time re-parse); return the already-pending handle instead.
                var pendingKey = PatchKey.ForPath(pathArr);
                if (_pendingByPath is not null && _pendingByPath.ContainsKey(pendingKey))
                {
                    return;
                }

                // EnsureSection only creates plain tables. A path that runs through
                // an inline table or an array-of-tables element cannot be expressed as a new
                // header without changing existing semantics, so it is unsupported.
                if (TomlPathWalker.HasInlineAncestor(_doc, nodeId))
                {
                    throw ThrowHelper.UnsupportedEdit(
                        "Cannot create a section inside an inline table.");
                }

                if (TomlPathWalker.HasArrayOfTablesAncestor(_doc, nodeId))
                {
                    throw ThrowHelper.UnsupportedEdit(
                        "Cannot create a section inside an array-of-tables element; add keys to the element instead.");
                }

                var insertion = TomlPatchBuilder.AppendTableHeader(_doc.SourceArray, pathArr);
                var buffer = GetEofBuffer();
                int headerLine = AppendInsertLine(buffer, insertion.Line, blankLineBefore: _doc.SourceArray.Length > 0);

                (_pendingSections ??= new()).Add(pathArr);
                (_pendingByPath ??= new()).Add(pendingKey, (pathArr, headerLine));
                return;

            default:
                throw ThrowHelper.UnsupportedEdit($"Unexpected resolve status: {status}");
        }
    }
}
