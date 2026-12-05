namespace Tomlite;

/// <summary>
/// Format-mode re-emission: normalizes indentation while preserving the document's
/// comments and value lexemes.
/// <para>
/// Output conventions: standalone comments and blank lines are preserved (comment lines
/// re-indented, blank-line count kept); trailing comments survive verbatim; key/value
/// statements keep their original key expression, spacing around <c>=</c>, and value token
/// spelling (multi-line strings and multi-line inline tables are copied as-is); newlines
/// are normalized to LF. Entries under a table are indented one level
/// (<see cref="TomlFormatOptions.IndentEntries"/>); headers sit at column 0 unless
/// <see cref="TomlFormatOptions.IndentTables"/> indents them by their header-path depth.
/// </para>
/// <para>
/// Two opt-in options reflow statements instead of copying them whole:
/// <see cref="TomlFormatOptions.AlignEquals"/> pads the space before <c>=</c> so adjacent
/// assignments line up (padding only, existing whitespace is never removed), and
/// <see cref="TomlFormatOptions.ArrayWrapWidth"/> reflows an over-long single-line array
/// value one element per line. While it is positive, array-value assignments do not join
/// <c>AlignEquals</c> runs: padding would move their line width — and with it the wrap
/// decision — between passes. Both default to off, in which case every statement is
/// copied verbatim exactly as before.
/// </para>
/// <para>
/// Like <see cref="TomlCanonicalEmitter"/>, this emitter walks the existing node tree and
/// copies raw source spans — it never re-decodes or re-encodes scalars, so output stays
/// parseable by construction and the only rewritten bytes are structural (indentation,
/// line terminators, and the two optional reflows above). Conformance to a non-latest
/// target version is verified by the save path (raw lexemes may contain 1.1-only syntax
/// the emitter does not downgrade).
/// </para>
/// </summary>
internal static class TomlFormatEmitter
{
    public static byte[] Emit(TomlDocument doc, TomlFormatOptions? options)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var effective = options ?? TomlFormatOptions.Default;
        effective.Validate();

        byte[] source = doc.SourceArray;
        var writer = new ByteBufferWriter(source.Length + source.Length / 8 + 64);
        int bomLength = TomlSourceMath.SkipBom(source);
        writer.WriteBytes(source.AsSpan(0, bomLength));
        var emitter = new Emitter(doc.ParseResult.Nodes, source, effective, writer);
        emitter.Write();

        return writer.ToArray();
    }

    private sealed class Emitter(
        SegmentedBuffer<NodeEntry> nodes, byte[] source, TomlFormatOptions options, ByteBufferWriter writer)
        : TomlStatementEmitter(nodes, TomlWriteMode.Format)
    {
        private readonly byte[] _indentUnit = BuildIndentUnit(options);
        private readonly List<AlignMember> _alignRun = [];
        private int _alignRunIndent;
        private int _lastStatementEnd;

        /// <summary>One buffered assignment of the current <c>AlignEquals</c> run.</summary>
        private readonly struct AlignMember(in NodeEntry node, int contentStart, int equalsPos)
        {
            public readonly NodeEntry Node = node;
            public readonly int ContentStart = contentStart;
            public readonly int EqualsPos = equalsPos;

            /// <summary>Bytes from the statement's content start up to (not including) its <c>=</c>.</summary>
            public readonly int Width => EqualsPos - ContentStart;
        }

        public void Write()
        {
            if (Nodes.Count > 0)
            {
                EmitDocument();
                FlushAlignRun();
            }
            // Comments and blank lines after the last source statement belong to no node.
            EmitTriviaRegion(_lastStatementEnd, source.Length, indentWidth: 0);
        }

        private static byte[] BuildIndentUnit(TomlFormatOptions options)
        {
            if (options.IndentStyle == TomlIndentStyle.Tab)
            {
                return [(byte)'\t'];
            }
            if (options.IndentSize == 0)
            {
                return Array.Empty<byte>();
            }
            var unit = new byte[options.IndentSize];
            unit.AsSpan().Fill((byte)' ');
            return unit;
        }

        protected override void EmitHeader(in NodeEntry node, int depth)
        {
            // A header always ends any pending alignment run before it is written.
            FlushAlignRun();
            EmitStatement(node, options.IndentTables ? Math.Max(HeaderDepth(node) - 1, 0) : 0,
                alignPad: 0, equalsPos: -1, wrapEligible: false);
        }

        protected override void EmitAssignment(in NodeEntry node, int depth)
            => EmitAssignmentLine(node, options.IndentEntries ? depth : options.IndentTables ? Math.Max(depth - 1, 0) : 0);

        private void EmitAssignmentLine(in NodeEntry node, int indent)
        {
            bool wrapping = options.ArrayWrapWidth > 0;
            bool wrapEligible = wrapping && IsWrapEligible(node, indent);

            if (!options.AlignEquals)
            {
                // Default fast path: no run buffering, wrap decided per statement.
                EmitStatement(node, indent, alignPad: 0, equalsPos: -1, wrapEligible);
                return;
            }

            // While array wrapping is on, an array-value assignment never joins a run —
            // whether or not wrapping reflows it. The wrap decision measures the
            // statement's current line width, and run padding widens a short array line,
            // so a later pass could see the padded line cross the threshold and reflow
            // it, breaking Format(Format(x)) == Format(x). Unpadded, an array line's
            // width is the same on every pass, so the decision cannot change; a
            // statement that does wrap becomes multi-line and is excluded from runs on
            // later passes for that reason instead.
            bool joinsRun = !wrapping || !IsArrayValueAssignment(node);
            int contentStart = -1;
            int equalsPos = -1;
            bool candidate = !wrapEligible && joinsRun
                && TryAlignCandidate(node, out contentStart, out equalsPos);

            if (_alignRun.Count > 0 && (TriviaBreaksRun(node) || indent != _alignRunIndent || !candidate))
            {
                FlushAlignRun();
            }

            if (candidate)
            {
                _alignRun.Add(new AlignMember(node, contentStart, equalsPos));
                _alignRunIndent = indent;
            }
            else
            {
                FlushAlignRun();
                EmitStatement(node, indent, alignPad: 0, equalsPos: -1, wrapEligible);
            }
        }

        /// <summary>
        /// Writes one pending run. Runs of two or more pad every member's <c>=</c> up to the
        /// widest member; a lone member is written unpadded (a single assignment has nothing
        /// to align with). Members were filtered to be non-wrappable, so they always take the
        /// verbatim path.
        /// </summary>
        private void FlushAlignRun()
        {
            if (_alignRun.Count == 0)
            {
                return;
            }

            int maxWidth = 0;
            for (int i = 0; i < _alignRun.Count; i++)
            {
                maxWidth = Math.Max(maxWidth, _alignRun[i].Width);
            }

            bool align = _alignRun.Count >= 2;
            for (int i = 0; i < _alignRun.Count; i++)
            {
                var member = _alignRun[i];
                int pad = align ? maxWidth - member.Width : 0;
                EmitStatement(member.Node, _alignRunIndent, pad, member.EqualsPos, wrapEligible: false);
            }

            _alignRun.Clear();
        }

        /// <summary>
        /// Emits one statement: its leading trivia (comments re-indented, blank lines kept),
        /// then the statement content re-indented. The statement content is copied verbatim
        /// from the source after stripping its original indentation — this preserves the key
        /// expression, the spacing around <c>=</c>, the value lexeme and the trailing comment
        /// exactly, including multi-line strings and multi-line inline tables. The two
        /// optional reflows insert bytes without dropping any: <paramref name="alignPad"/>
        /// adds spaces just before the <c>=</c>, and a wrap-eligible array is re-flowed
        /// element by element.
        /// </summary>
        private void EmitStatement(
            in NodeEntry node, int indent, int alignPad, int equalsPos, bool wrapEligible)
        {
            EmitTriviaRegion(node.LeadingTriviaStart, node.StatementStart, indent);
            WriteIndent(indent);

            int start = node.StatementStart;
            int end = start + node.StatementLength;
            while (start < end && IsSpaceOrTab(source[start]))
            {
                start++; // strip the original indentation; it is re-emitted from the options
            }

            if (wrapEligible)
            {
                EmitWrappedArray(node, start, end, indent);
            }
            else if (alignPad == 0)
            {
                writer.WriteBytes(source.AsSpan(start, end - start));
                writer.WriteByte((byte)'\n');
            }
            else
            {
                writer.WriteBytes(source.AsSpan(start, equalsPos - start));
                WriteSpaces(alignPad);
                writer.WriteBytes(source.AsSpan(equalsPos, end - equalsPos));
                writer.WriteByte((byte)'\n');
            }

            int statementEnd = TomlPatchBuilder.StatementEnd(node);
            _lastStatementEnd = Math.Max(_lastStatementEnd, statementEnd);
        }

        /// <summary>
        /// An assignment joins an alignment run only when it is single-line and its <c>=</c>
        /// can be located: the value token always starts right after it, with only whitespace
        /// between (the key expression itself is never scanned, so quoted keys containing
        /// <c>=</c> are safe).
        /// </summary>
        private bool TryAlignCandidate(in NodeEntry node, out int contentStart, out int equalsPos)
        {
            contentStart = -1;
            equalsPos = -1;

            int end = node.StatementStart + node.StatementLength;
            if (node.ValueStart <= node.StatementStart || node.ValueStart > end)
            {
                return false; // defensive: assignments always have a value after the key
            }

            for (int i = node.StatementStart; i < end; i++)
            {
                byte b = source[i];
                if (b == (byte)'\n' || b == (byte)'\r')
                {
                    return false; // multi-line statements do not participate
                }
            }

            int start = node.StatementStart;
            while (start < end && IsSpaceOrTab(source[start]))
            {
                start++;
            }

            int e = node.ValueStart - 1;
            while (e > start && IsSpaceOrTab(source[e]))
            {
                e--;
            }
            if (e < start || source[e] != (byte)'=')
            {
                return false;
            }

            contentStart = start;
            equalsPos = e;
            return true;
        }

        /// <summary>
        /// A run continues only across statements on adjacent source lines: any leading
        /// trivia (a blank line or a standalone comment) breaks it. The UTF-8 BOM in front
        /// of the first statement is layout, not a gap.
        /// </summary>
        private bool TriviaBreaksRun(in NodeEntry node)
        {
            if (node.LeadingTriviaLength == 0)
            {
                return false;
            }
            return !(node.LeadingTriviaStart == 0
                && node.LeadingTriviaLength == 3
                && source[0] == 0xEF && source[1] == 0xBB && source[2] == 0xBF);
        }

        /// <summary>
        /// An assignment is wrap-eligible when array wrapping is on, its value is a
        /// single-line array token, the rendered line exceeds
        /// <see cref="TomlFormatOptions.ArrayWrapWidth"/>, and the array has at least one
        /// element. While wrapping is on, array-value assignments never receive
        /// <c>AlignEquals</c> padding — they are excluded from runs entirely, not just the
        /// ones this method accepts — so the measured width is the width every format
        /// pass sees and the decision cannot differ between passes.
        /// </summary>
        private bool IsWrapEligible(in NodeEntry node, int indent)
        {
            if (node.ValueStart <= node.StatementStart || node.ValueLength < 2)
            {
                return false; // no value token on the line (defensive; headers, empty spans)
            }
            if (source[node.ValueStart] != (byte)'[')
            {
                return false; // only array values are re-flowed
            }

            int end = node.StatementStart + node.StatementLength;
            if (node.ValueStart + node.ValueLength > end)
            {
                return false; // defensive: spans must be consistent
            }

            // Arrays already spanning lines in the source are left untouched (lossless).
            for (int i = node.StatementStart; i < end; i++)
            {
                byte b = source[i];
                if (b == (byte)'\n' || b == (byte)'\r')
                {
                    return false;
                }
            }

            int contentStart = node.StatementStart;
            while (contentStart < end && IsSpaceOrTab(source[contentStart]))
            {
                contentStart++;
            }

            int renderedWidth = indent * options.IndentWidth + (end - contentStart);
            if (renderedWidth <= options.ArrayWrapWidth)
            {
                return false;
            }

            // Empty arrays are left alone: there are no elements to put on their own lines.
            var walker = new ArrayElementWalker(source.AsSpan(node.ValueStart, node.ValueLength));
            return walker.TryNext(out _);
        }

        /// <summary>
        /// True when the assignment's value token is an array. Only consulted while array
        /// wrapping is on: such statements are then excluded from <c>AlignEquals</c> runs
        /// entirely (see <see cref="EmitAssignmentLine"/>), because run padding would move
        /// their line width — and with it the wrap decision — between format passes.
        /// </summary>
        private bool IsArrayValueAssignment(in NodeEntry node)
        {
            if (node.ValueStart <= node.StatementStart || node.ValueLength < 2)
            {
                return false; // no value token on the line (defensive; headers, empty spans)
            }
            if (node.ValueStart + node.ValueLength > node.StatementStart + node.StatementLength)
            {
                return false; // defensive: spans must be consistent
            }
            return source[node.ValueStart] == (byte)'[';
        }

        /// <summary>
        /// Re-flows one over-long single-line array: the key and original spacing around
        /// <c>=</c> stay on the first line (ending after the opening bracket), every element
        /// gets its own line with a trailing comma (legal in TOML 1.0 and 1.1), and the
        /// closing bracket goes on its own line aligned with the value's start column.
        /// Element lexemes are copied verbatim — nested arrays and inline tables stay on one
        /// line. Whatever followed the value on the source line (spaces and/or a trailing
        /// comment) keeps its place after the closing bracket.
        /// </summary>
        private void EmitWrappedArray(in NodeEntry node, int contentStart, int contentEnd, int indent)
        {
            writer.WriteBytes(source.AsSpan(contentStart, node.ValueStart - contentStart));
            writer.WriteByte((byte)'[');
            writer.WriteByte((byte)'\n');

            int valueColumn = node.ValueStart - contentStart;
            var walker = new ArrayElementWalker(source.AsSpan(node.ValueStart, node.ValueLength));
            while (walker.TryNext(out var element))
            {
                WriteIndent(indent);
                WriteSpaces(valueColumn);
                writer.WriteBytes(element);
                writer.WriteByte((byte)',');
                writer.WriteByte((byte)'\n');
            }

            WriteIndent(indent);
            WriteSpaces(valueColumn);
            writer.WriteByte((byte)']');

            int trailingStart = node.ValueStart + node.ValueLength;
            if (trailingStart < contentEnd)
            {
                writer.WriteBytes(source.AsSpan(trailingStart, contentEnd - trailingStart));
            }
            writer.WriteByte((byte)'\n');
        }

        /// <summary>Header indentation depth: the number of dotted segments in the header path.</summary>
        private int HeaderDepth(in NodeEntry node)
        {
            if (node.KeyLength <= 0 || node.KeyStart < 0)
            {
                return 0;
            }

            var key = source.AsSpan(node.KeyStart, node.KeyLength);
            int depth = 1;
            bool inString = false;
            byte quote = 0;
            for (int i = 0; i < key.Length; i++)
            {
                byte b = key[i];
                if (inString)
                {
                    if (b == (byte)'\\' && quote == (byte)'"')
                    {
                        i++;
                    }
                    else if (b == quote)
                    {
                        inString = false;
                    }
                    continue;
                }
                if (b == (byte)'"' || b == (byte)'\'')
                {
                    inString = true;
                    quote = b;
                }
                else if (b == (byte)'.')
                {
                    depth++;
                }
            }
            return depth;
        }

        /// <summary>
        /// Emits the standalone comments and blank lines of one byte region (a statement's
        /// leading trivia, or the unowned document tail after the last statement). Comment
        /// lines are re-indented, blank lines keep their count, and the final unterminated
        /// whitespace fragment (the statement's original indentation) is skipped because
        /// content is re-indented from the options.
        /// </summary>
        private void EmitTriviaRegion(int triviaStart, int regionEnd, int indentWidth)
        {
            if (triviaStart < 0 || triviaStart >= regionEnd)
            {
                return;
            }

            var trivia = source.AsSpan(triviaStart, regionEnd - triviaStart);
            int lineStart = 0;

            for (int i = 0; i <= trivia.Length; i++)
            {
                bool atEnd = i == trivia.Length;
                if (!atEnd && trivia[i] != (byte)'\n')
                {
                    continue;
                }

                int lineEnd = i; // exclusive; includes '\r' if present (stripped below)
                int contentEnd = lineEnd;
                if (contentEnd > lineStart && trivia[contentEnd - 1] == (byte)'\r')
                {
                    contentEnd--;
                }

                int contentStart = lineStart;
                while (contentStart < contentEnd && IsSpaceOrTab(trivia[contentStart]))
                {
                    contentStart++;
                }

                // The document BOM was emitted explicitly at the start; strip it from the
                // first trivia line so the comment after it is not misclassified.
                if (triviaStart == 0 && contentStart == 0 && contentEnd - contentStart >= 3
                    && trivia[0] == 0xEF && trivia[1] == 0xBB && trivia[2] == 0xBF)
                {
                    contentStart += 3;
                    while (contentStart < contentEnd && IsSpaceOrTab(trivia[contentStart]))
                    {
                        contentStart++;
                    }
                }

                if (contentStart == contentEnd)
                {
                    // Whitespace-only line. A terminator means a real blank line; the final
                    // unterminated fragment is the statement's original indentation.
                    if (!atEnd)
                    {
                        writer.WriteByte((byte)'\n');
                    }
                }
                else if (trivia[contentStart] == (byte)'#')
                {
                    WriteIndent(indentWidth);
                    writer.WriteBytes(trivia.Slice(contentStart, contentEnd - contentStart));
                    writer.WriteByte((byte)'\n');
                }
                // A non-comment, non-blank trivia line cannot occur in validated TOML.

                if (!atEnd)
                {
                    lineStart = i + 1;
                }
            }
        }

        private void WriteIndent(int depth)
        {
            for (int i = 0; i < depth; i++)
            {
                writer.WriteBytes(_indentUnit);
            }
        }

        private void WriteSpaces(int count)
        {
            writer.GetSpan(count).Slice(0, count).Fill((byte)' ');
            writer.Advance(count);
        }

        private static bool IsSpaceOrTab(byte b) => b == (byte)' ' || b == (byte)'\t';
    }

    /// <summary>
    /// Single-pass cursor over one parsed array token's element spans, mirroring the token
    /// rules of <c>TomlNodeArrays.WalkElementSpans</c> (quoted strings skip their delimiters,
    /// nested brackets/braces raise the depth, comments run to the end of line, whitespace-only
    /// elements are skipped) so a re-flowed array keeps exactly the element boundaries the
    /// scanner-based navigation sees. Per-index lookups through <c>TomlNodeArrays</c> rescan
    /// the token once per element — quadratic for the very long arrays wrapping exists for —
    /// so the walk happens once here instead.
    /// </summary>
    private ref struct ArrayElementWalker(ReadOnlySpan<byte> text)
    {
        private readonly ReadOnlySpan<byte> _text = text;
        private int _i = OpenIndex(text);
        private int _depth;
        private int _elementStart = -1;
        private int _elementEnd = -1;
        private bool _done;

        private static int OpenIndex(ReadOnlySpan<byte> text)
        {
            int i = 0;
            while (i < text.Length && IsArrayWhitespace(text[i]))
            {
                i++;
            }
            return i < text.Length && text[i] == (byte)'[' ? i + 1 : text.Length;
        }

        /// <summary>Next non-empty element span, or false when the array is exhausted.</summary>
        public bool TryNext(out ReadOnlySpan<byte> element)
        {
            element = default;
            if (_done)
            {
                return false;
            }

            int n = _text.Length;
            while (_i < n)
            {
                byte b = _text[_i];

                if (b == (byte)']' && _depth == 0)
                {
                    _done = true;
                    return TakeCommitted(out element);
                }
                if (b == (byte)',' && _depth == 0)
                {
                    _i++;
                    if (TakeCommitted(out element))
                    {
                        return true;
                    }
                    continue; // empty element (e.g. after a trailing comma): keep scanning
                }
                if (b == (byte)'#')
                {
                    while (_i < n && _text[_i] != (byte)'\n' && _text[_i] != (byte)'\r')
                    {
                        _i++;
                    }
                    continue;
                }
                if (b == (byte)'"' || b == (byte)'\'')
                {
                    if (_elementStart < 0)
                    {
                        _elementStart = _i;
                    }
                    _i = TomlSourceMath.SkipStringLiteral(_text, _i);
                    _elementEnd = _i;
                    continue;
                }
                if (b == (byte)'[' || b == (byte)'{')
                {
                    _depth++;
                    if (_elementStart < 0)
                    {
                        _elementStart = _i;
                    }
                    _i++;
                    _elementEnd = _i;
                    continue;
                }
                if (b == (byte)']' || b == (byte)'}')
                {
                    _depth--;
                    _i++;
                    _elementEnd = _i;
                    continue;
                }
                if (!IsArrayWhitespace(b))
                {
                    if (_elementStart < 0)
                    {
                        _elementStart = _i;
                    }
                    _elementEnd = _i + 1;
                }

                _i++;
            }

            // A parsed document always closes its arrays; commit defensively anyway.
            _done = true;
            return TakeCommitted(out element);
        }

        private bool TakeCommitted(out ReadOnlySpan<byte> element)
        {
            element = default;
            int start = _elementStart;
            int end = _elementEnd;
            _elementStart = -1;
            _elementEnd = -1;
            if (start < 0 || end <= start)
            {
                return false;
            }
            element = _text.Slice(start, end - start);
            return true;
        }

        private static bool IsArrayWhitespace(byte b)
            => b == (byte)' ' || b == (byte)'\t' || b == (byte)'\n' || b == (byte)'\r';
    }
}
