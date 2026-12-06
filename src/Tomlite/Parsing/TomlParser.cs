using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Tomlite;

/// <summary>
/// The TOML 1.1 parser. Consumes UTF-8 bytes and produces a <see cref="TomlParseResult"/>
/// with a flat node index preserving statement/value/trivia spans for lossless editing.
/// </summary>
/// <remarks>
/// The lexer (<see cref="TomlLexer"/>) owns character-level validation (UTF-8, strings,
/// escapes, numbers, date-times). This class is the statement/table state machine: it splits
/// the input into statements, parses values into nodes and delegates all table/key semantics
/// to <see cref="TomlSemanticBuilder"/>.
/// </remarks>
internal static class TomlParser
{
    /// <summary>Parses the full input. Throws <see cref="TomlSyntaxException"/> / <see cref="TomlResourceLimitException"/> on failure.</summary>
    public static TomlParseResult Parse(byte[] source, TomlParseOptions options)
        => ParseCore(source, options);

    /// <summary>Attempt-style parse.</summary>
    public static bool TryParse(byte[] source, TomlParseOptions options, out TomlParseResult result, out TomlSyntaxException? error)
    {
        try
        {
            result = ParseCore(source, options);
            error = null;
            return true;
        }
        catch (TomlSyntaxException ex)
        {
            result = null!;
            error = ex;
            return false;
        }
        catch (TomlResourceLimitException ex)
        {
            result = null!;
            error = new TomlSyntaxException(TomlErrorCode.ResourceLimitExceeded, 0, 0, 0, 0, ex.Message);
            return false;
        }
        catch (Exception ex)
        {
            // Defense in depth: no input may escape TryParse with an unexpected exception
            // type (a hostile document must surface as a TomlException, never an
            // ArgumentOutOfRangeException or similar BCL type).
            result = null!;
            error = new TomlSyntaxException(TomlErrorCode.InvalidToken, 0, 0, 0, 0,
                $"The parser encountered an unexpected error: {ex.GetType().Name}. The input is not a valid TOML document.");
            return false;
        }
    }

    private static TomlParseResult ParseCore(byte[] source, TomlParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        options ??= TomlParseOptions.Default;

        // MaxDepth guards against uncatchable stack overflow in the recursive-descent
        // value parser: a caller setting it beyond what the thread stack can absorb would
        // turn a "resource limit" into a process crash. Clamp to a safe hard maximum,
        // shared with the writer-side encode limit via TomlDepthLimits (see its remarks
        // for the relationship between the two values).
        const int MaxDepthHardLimit = TomlDepthLimits.MaxParseDepthHardLimit;
        if (options.MaxDepth < 1 || options.MaxDepth > MaxDepthHardLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"MaxDepth must be between 1 and {MaxDepthHardLimit} (the recursive-descent parser cannot safely recurse deeper).");
        }

        if (options.MaxFileSize >= 0 && source.Length > options.MaxFileSize)
        {
            throw ThrowHelper.ResourceLimit(
                $"The document is {source.Length} bytes, which exceeds the maximum file size of {options.MaxFileSize} bytes.");
        }

        // Reject malformed UTF-8 before any byte-level scanning (CONTRACTS §3.6).
        TomlLexer.ValidateUtf8Whole(source);

        var builder = new TomlSemanticBuilder(source, options);
        var parser = new StatementParser(source, TomlSourceMath.SkipBom(source), options, builder);
        parser.Run();

        return builder.Build();
    }

    /// <summary>
    /// The statement-level state machine. Kept as a ref struct so the <see cref="TomlLexer"/>
    /// (itself a ref struct over the source span) can be embedded without boxing or allocation.
    /// </summary>
    private ref struct StatementParser
    {
        private TomlLexer _lexer;
        private readonly byte[] _source;
        private readonly TomlParseOptions _options;
        private readonly TomlSemanticBuilder _builder;
        private readonly List<TomlLexer.KeySegment> _segments;
        private readonly List<KeyInfo> _keyInfos;
        // Shared scratch for inline-table dotted-key intermediate node ids. Each entry frame
        // records the list length before appending (mark) and truncates afterwards, so nested
        // inline tables never touch an enclosing frame's ids (Yuku-style checkpoint/rewind).
        private readonly List<int> _entryNodeScratch = new();

        public StatementParser(byte[] source, int start, TomlParseOptions options, TomlSemanticBuilder builder)
        {
            _lexer = new TomlLexer(source, options.Version) { Position = start };
            _source = source;
            _options = options;
            _builder = builder;
            _segments = new List<TomlLexer.KeySegment>(8);
            _keyInfos = new List<KeyInfo>(8);
        }

        public void Run()
        {
            // Leading trivia of the first statement starts at byte 0 so that a UTF-8 BOM is
            // included (CONTRACTS §1).
            int triviaStart = 0;

            while (true)
            {
                int lineStart = SkipTrivia();
                if (lineStart < 0)
                {
                    break;
                }

                _lexer.Position = lineStart;
                _lexer.SkipSpacesTabs();

                StatementSpans spans = !_lexer.IsEof && _lexer.Current == (byte)'['
                    ? ParseTableHeader(lineStart, triviaStart)
                    : ParseKeyValueLine(lineStart, triviaStart);

                triviaStart = spans.NewlineStart + spans.NewlineLength;
            }
        }

        // ------------------------------------------------------------------
        // Trivia / statement boundaries
        // ------------------------------------------------------------------

        /// <summary>
        /// Consumes blank lines and whole-line comments. Returns the offset of the first byte of
        /// the next statement line (the line indentation belongs to the statement), or -1 at EOF.
        /// </summary>
        private int SkipTrivia()
        {
            while (!_lexer.IsEof)
            {
                int lineStart = _lexer.Position;
                _lexer.SkipSpacesTabs();

                if (_lexer.IsEof)
                {
                    return -1;
                }

                byte b = _lexer.Current;
                if (b == (byte)'#')
                {
                    _lexer.SkipComment(out _, out _);
                    SkipTerminatorIfAny();
                    continue;
                }

                if (b == (byte)'\n' || b == (byte)'\r')
                {
                    SkipTerminatorIfAny();
                    continue;
                }

                // A real statement; rewind to the start of the line so the statement span
                // covers the indentation.
                _lexer.Position = lineStart;
                return lineStart;
            }

            return -1;
        }

        private void SkipTerminatorIfAny()
        {
            if (_lexer.IsEof)
            {
                return;
            }

            if (_lexer.Current == (byte)'\n' || _lexer.Current == (byte)'\r')
            {
                _lexer.SkipNewline();
            }
        }

        /// <summary>
        /// Consumes trailing whitespace and an optional trailing comment, validates the line
        /// terminator and returns the statement spans.
        /// </summary>
        private StatementSpans FinishLine(int lineStart, int triviaStart)
        {
            _lexer.SkipSpacesTabs();
            if (!_lexer.IsEof && _lexer.Current == (byte)'#')
            {
                _lexer.SkipComment(out _, out _);
            }

            if (!_lexer.IsEof && _lexer.Current != (byte)'\n' && _lexer.Current != (byte)'\r')
            {
                throw Error(
                    TomlErrorCode.UnexpectedToken,
                    _lexer.Position,
                    1,
                    "Expected the end of the line.");
            }

            int statementEnd = _lexer.Position;
            int newlineStart = statementEnd;
            int newlineLength = _lexer.SkipNewline();

            return new StatementSpans(
                statementStart: lineStart,
                statementLength: statementEnd - lineStart,
                newlineStart: newlineStart,
                newlineLength: newlineLength,
                leadingTriviaStart: triviaStart,
                leadingTriviaLength: lineStart - triviaStart);
        }

        // ------------------------------------------------------------------
        // Statements
        // ------------------------------------------------------------------

        private StatementSpans ParseKeyValueLine(int lineStart, int triviaStart)
        {
            _lexer.Position = lineStart;
            _lexer.SkipSpacesTabs();

            int keyExprStart = _lexer.Position;
            int segments = _lexer.ScanDottedKey(_segments);
            if (segments == 0)
            {
                throw Error(TomlErrorCode.InvalidToken, keyExprStart, 0, "Expected a key.");
            }

            BuildKeyInfos();
            int keyEnd = _keyInfos[^1].Start + _keyInfos[^1].Length;
            CheckTokenLength(keyEnd - keyExprStart);

            if (!_lexer.TryConsume((byte)'='))
            {
                throw Error(
                    TomlErrorCode.UnexpectedToken,
                    _lexer.Position,
                    _lexer.IsEof ? 0 : 1,
                    "Expected '=' after the key.");
            }

            _lexer.SkipSpacesTabs();
            if (_lexer.IsEof || _lexer.Current == (byte)'\n' || _lexer.Current == (byte)'\r')
            {
                throw Error(TomlErrorCode.UnexpectedToken, _lexer.Position, 0, "Expected a value after '=' on the same line.");
            }

            _builder.BeginStatement();
            int parent = _builder.ResolveDottedPrefix(
                _keyInfos,
                _keyInfos.Count - 1,
                _builder.CurrentTableId,
                StatementSpans.Empty,
                deferStatementSpans: true);

            KeyInfo leafKey = _keyInfos[^1];
            int leaf = ParseValue(
                parent,
                leafKey,
                isElement: false,
                deferStatement: true,
                entrySpans: StatementSpans.Empty);

            StatementSpans spans = FinishLine(lineStart, triviaStart);
            _builder.EndStatement(spans, leaf);
            return spans;
        }

        private StatementSpans ParseTableHeader(int lineStart, int triviaStart)
        {
            _lexer.Position = lineStart;
            _lexer.SkipSpacesTabs();

            _lexer.Advance(); // '['
            bool isArray = _lexer.TryConsume((byte)'[');
            _lexer.SkipSpacesTabs();

            int keyStart = _lexer.Position;
            int segments = _lexer.ScanDottedKey(_segments);
            if (segments == 0)
            {
                throw Error(TomlErrorCode.InvalidToken, keyStart, 0, "Expected a table name.");
            }

            BuildKeyInfos();
            int keyEnd = _keyInfos[^1].Start + _keyInfos[^1].Length;
            int keyLength = keyEnd - keyStart;
            CheckTokenLength(keyLength);

            if (!_lexer.TryConsume((byte)']'))
            {
                throw Error(
                    TomlErrorCode.UnexpectedToken,
                    _lexer.Position,
                    _lexer.IsEof ? 0 : 1,
                    "Expected ']' after the table name.");
            }

            if (isArray && !_lexer.TryConsume((byte)']'))
            {
                throw Error(
                    TomlErrorCode.UnexpectedToken,
                    _lexer.Position,
                    _lexer.IsEof ? 0 : 1,
                    "Expected ']]' to close an array-of-tables header.");
            }

            StatementSpans spans = FinishLine(lineStart, triviaStart);

            if (isArray)
            {
                _builder.DefineArrayTable(_keyInfos, keyStart, keyLength, spans);
            }
            else
            {
                _builder.DefineTable(_keyInfos, keyStart, keyLength, spans);
            }

            return spans;
        }

        // ------------------------------------------------------------------
        // Values
        // ------------------------------------------------------------------

        /// <summary>Parses one value (scalar, array or inline table) and returns its node id.</summary>
        private int ParseValue(int parentId, in KeyInfo key, bool isElement, bool deferStatement, in StatementSpans entrySpans)
        {
            int start = _lexer.Position;
            if (_lexer.IsEof)
            {
                throw Error(TomlErrorCode.UnexpectedEof, start, 0, "Expected a value.");
            }

            byte b = _lexer.Current;

            if (b == (byte)'[')
            {
                int arrayNode = _builder.AddValueNode(
                    parentId, key, isElement, entrySpans, deferStatement, TomlKind.Array, start, 0);
                ParseArrayBody(arrayNode);
                _builder.CompleteValue(arrayNode, _lexer.Position, isElement, extendStatement: !deferStatement);
                return arrayNode;
            }

            if (b == (byte)'{')
            {
                int inlineNode = _builder.AddValueNode(
                    parentId, key, isElement, entrySpans, deferStatement, TomlKind.InlineTable, start, 0);
                ParseInlineTableBody(inlineNode);
                _builder.CompleteValue(inlineNode, _lexer.Position, isElement, extendStatement: !deferStatement);
                return inlineNode;
            }

            ScalarValue scalar = ScanScalarValue();
            if (isElement) return _builder.AddScalarElement(parentId, start, scalar.Length, scalar.Kind, scalar.IsEscapeFree);
            int scalarNode = _builder.AddValueNode(
                parentId,
                key,
                isElement,
                entrySpans,
                deferStatement,
                scalar.Kind,
                start,
                scalar.Length,
                scalar.IsEscapeFree ? TomlNodeFlags.EscapeFree : TomlNodeFlags.None);

            _builder.CompleteValue(scalarNode, start + scalar.Length, isElement, extendStatement: !deferStatement);
            return scalarNode;
        }

        private readonly struct ScalarValue
        {
            public ScalarValue(TomlKind kind, int length, bool isEscapeFree = false)
            {
                Kind = kind;
                Length = length;
                IsEscapeFree = isEscapeFree;
            }

            public TomlKind Kind { get; }
            public int Length { get; }
            public bool IsEscapeFree { get; }
        }

        /// <summary>
        /// Scans and validates a non-container value. Date-times are delegated to
        /// <see cref="TomlLexer.ScanDateTime"/> (it understands the optional seconds of TOML 1.1
        /// and the space date/time separator); everything else is a plain scalar token whose
        /// semantic kind is decided here and validated by <see cref="TomlValueDecoder"/>.
        /// </summary>
        private ScalarValue ScanScalarValue()
        {
            int start = _lexer.Position;

            if (_lexer.Current == (byte)'"' || _lexer.Current == (byte)'\'')
            {
                int rawStart = start;
                TomlLexer.StringBody body;
                if (_lexer.Current == (byte)'"')
                {
                    body = _lexer.ScanBasicString(allowMultiline: true);
                }
                else
                {
                    body = _lexer.ScanLiteralString(allowMultiline: true);
                }

                int rawLength = _lexer.Position - rawStart;
                CheckTokenLength(rawLength);

                // A1 lockstep contract (see StringBody.BodyValidated): every value-string
                // scan path either throws or returns BodyValidated == true, so the fallback
                // re-validation walk is unreachable for string tokens. The assert pins the
                // contract in Debug builds; Release uniformly treats the token as validated.
                // (TomlValueDecoder.TryValidateScalar(String) stays public for API
                // compatibility and external validation; ValidateStringNoAlloc keeps its
                // direct-decoder lockstep role.)
                Debug.Assert(body.BodyValidated,
                    "Lexer returned an unvalidated body for a value string token (lockstep contract violation).");

                return new ScalarValue(TomlKind.String, rawLength, body.IsEscapeFree);
            }

            if (LooksLikeDateAt(start) || LooksLikeTimeAt(start))
            {
                TomlLexer.DateTimeToken token = _lexer.ScanDateTime();
                ReadOnlySpan<byte> raw = _source.AsSpan(token.Start, token.Length);
                if (!TomlValueDecoder.TryValidateScalar(token.Kind, raw, _source, _options.Version))
                {
                    throw Error(TomlErrorCode.InvalidDateTime, token.Start, token.Length, "Invalid date-time value.");
                }

                CheckTokenLength(token.Length);
                return new ScalarValue(token.Kind, token.Length);
            }

            TomlLexer.ScalarToken scalar = _lexer.ScanScalarToken();
            ReadOnlySpan<byte> tokenSpan = _source.AsSpan(scalar.Start, scalar.Length);
            CheckTokenLength(scalar.Length);

            TomlKind kind;
            TomlErrorCode errorCode;

            if (tokenSpan.SequenceEqual("true"u8) || tokenSpan.SequenceEqual("false"u8))
            {
                kind = TomlKind.Boolean;
                errorCode = TomlErrorCode.InvalidToken;
            }
            else if (IsRadixInteger(tokenSpan))
            {
                // 0x/0o/0b literals may contain 'e' ('0xdead'), so they must not be
                // classified by LooksLikeFloat.
                kind = TomlKind.Integer;
                errorCode = TomlErrorCode.InvalidNumber;
            }
            else if (TomlLexer.LooksLikeFloat(tokenSpan))
            {
                kind = TomlKind.Float;
                errorCode = TomlErrorCode.InvalidNumber;
            }
            else
            {
                kind = TomlKind.Integer;
                errorCode = TomlErrorCode.InvalidNumber;
            }

            // Batch-4 integer fast path: array/table elements are dominated by integers.
            // The exception-free acceptance mirror skips TryValidateScalar's double switch
            // and try/catch on every accepted element (the dominant TieredCompilation=0
            // deopt source). Any rejection falls through to the authoritative validating
            // path below, so the thrown error keeps its exact code, message and offset.
            if (kind == TomlKind.Integer && TomlValueDecoder.ValidateIntegerNoAlloc(tokenSpan))
            {
                return new ScalarValue(kind, scalar.Length);
            }

            if (!TomlValueDecoder.TryValidateScalar(kind, tokenSpan, _source, out var scalarError, _options.Version, scalar.Start))
            {
                if (scalarError is { } d)
                {
                    // Preserve the decoder's authoritative code (e.g. NumericOverflow)
                    // and location instead of downgrading to a generic invalid-value error.
                    throw new TomlSyntaxException(
                        d.Code, scalar.Start, scalar.Length, d.Line, d.Column, d.Message);
                }
                throw Error(errorCode, scalar.Start, scalar.Length, $"Invalid {KindName(kind)} value.");
            }

            return new ScalarValue(kind, scalar.Length);
        }

        private static string KindName(TomlKind kind) => kind switch
        {
            TomlKind.Integer => "integer",
            TomlKind.Float => "float",
            TomlKind.Boolean => "boolean",
            _ => "TOML",
        };

        private void ParseArrayBody(int arrayNodeId)
        {
            _lexer.Advance(); // '['
            int count = 0;
            int previous = -1;
            bool contiguous = true;

            while (true)
            {
                SkipValueTrivia();
                if (_lexer.IsEof)
                {
                    throw Error(TomlErrorCode.UnexpectedEof, _lexer.Position, 0, "Unterminated array.");
                }

                if (_lexer.Current == (byte)']')
                {
                    _lexer.Advance();
                    _builder.CompleteArray(arrayNodeId, count, contiguous);
                    return;
                }

                int elementId = ParseValue(
                    arrayNodeId,
                    KeyInfo.None,
                    isElement: true,
                    deferStatement: false,
                    entrySpans: StatementSpans.Empty);
                if (count > 0 && elementId != previous + 1) contiguous = false;
                previous = elementId;
                count++;

                // Fast path: value immediately followed by ',' — no trivia between
                // them, so skip the full SkipValueTrivia scan for dense arrays.
                if (_lexer.Current == (byte)',')
                {
                    _lexer.Advance();
                    continue;
                }

                SkipValueTrivia();
                if (_lexer.IsEof)
                {
                    throw Error(TomlErrorCode.UnexpectedEof, _lexer.Position, 0, "Unterminated array.");
                }

                byte b = _lexer.Current;
                if (b == (byte)',')
                {
                    _lexer.Advance();
                    continue;
                }

                if (b == (byte)']')
                {
                    _lexer.Advance();
                    _builder.CompleteArray(arrayNodeId, count, contiguous);
                    return;
                }

                throw Error(TomlErrorCode.UnexpectedToken, _lexer.Position, 1, "Expected ',' or ']' in an array.");
            }
        }

        private void ParseInlineTableBody(int inlineTableNodeId)
        {
            _lexer.Advance(); // '{'

            while (true)
            {
                if (_options.Version < TomlVersion.V1_1)
                {
                    _lexer.SkipSpacesTabs();
                    if (_lexer.IsEof)
                    {
                        throw Error(TomlErrorCode.UnexpectedEof, _lexer.Position, 0, "Unterminated inline table.");
                    }
                    if (_lexer.Current == (byte)'\n' || _lexer.Current == (byte)'\r' || _lexer.Current == (byte)'#')
                    {
                        throw Error(TomlErrorCode.UnexpectedToken, _lexer.Position, 1, "Newlines and comments are not allowed inside inline tables in TOML 1.0.");
                    }
                }
                else
                {
                    SkipValueTrivia();
                }

                if (_lexer.IsEof)
                {
                    throw Error(TomlErrorCode.UnexpectedEof, _lexer.Position, 0, "Unterminated inline table.");
                }

                if (_lexer.Current == (byte)'}')
                {
                    _lexer.Advance();
                    return;
                }

                int entryStart = _lexer.Position;
                int segments = _lexer.ScanDottedKey(_segments);
                if (segments == 0)
                {
                    throw Error(TomlErrorCode.InvalidToken, entryStart, 0, "Expected a key inside the inline table.");
                }

                BuildKeyInfos();
                int keyEnd = _keyInfos[^1].Start + _keyInfos[^1].Length;
                CheckTokenLength(keyEnd - entryStart);

                if (!_lexer.TryConsume((byte)'='))
                {
                    throw Error(
                        TomlErrorCode.UnexpectedToken,
                        _lexer.Position,
                        _lexer.IsEof ? 0 : 1,
                        "Expected '=' after the key.");
                }

                _lexer.SkipSpacesTabs();
                if (_lexer.IsEof || _lexer.Current == (byte)'\n' || _lexer.Current == (byte)'\r')
                {
                    throw Error(TomlErrorCode.UnexpectedToken, _lexer.Position, 0, "Expected a value after '=' on the same line.");
                }

                var entrySpans = new StatementSpans(
                    statementStart: entryStart,
                    statementLength: 0,
                    newlineStart: 0,
                    newlineLength: 0,
                    leadingTriviaStart: 0,
                    leadingTriviaLength: 0);

                // Frame checkpoint into the shared scratch: ids appended by this entry start at
                // the mark; a nested inline table's frame records its own mark on top of them.
                int entryNodeMark = _entryNodeScratch.Count;
                List<int>? entryNodes = _keyInfos.Count > 1 ? _entryNodeScratch : null;
                int parent = _builder.ResolveDottedPrefix(
                    _keyInfos,
                    _keyInfos.Count - 1,
                    inlineTableNodeId,
                    entrySpans,
                    deferStatementSpans: false,
                    createdSink: entryNodes);

                KeyInfo leafKey = _keyInfos[^1];
                int leaf = ParseValue(parent, leafKey, isElement: false, deferStatement: false, entrySpans);

                // Inline entries have no line of their own; their statement is key..value-end.
                _builder.ExtendEntryStatements(entryNodes, entryNodeMark, leaf, entryStart, _lexer.Position);
                if (entryNodes is not null && _entryNodeScratch.Count > entryNodeMark)
                {
                    _entryNodeScratch.RemoveRange(entryNodeMark, _entryNodeScratch.Count - entryNodeMark);
                }

                if (_options.Version < TomlVersion.V1_1)
                {
                    _lexer.SkipSpacesTabs();
                    if (_lexer.IsEof)
                    {
                        throw Error(TomlErrorCode.UnexpectedEof, _lexer.Position, 0, "Unterminated inline table.");
                    }
                    if (_lexer.Current == (byte)'\n' || _lexer.Current == (byte)'\r' || _lexer.Current == (byte)'#')
                    {
                        throw Error(TomlErrorCode.UnexpectedToken, _lexer.Position, 1, "Newlines and comments are not allowed inside inline tables in TOML 1.0.");
                    }
                }
                else
                {
                    SkipValueTrivia();
                }

                if (_lexer.IsEof)
                {
                    throw Error(TomlErrorCode.UnexpectedEof, _lexer.Position, 0, "Unterminated inline table.");
                }

                byte b = _lexer.Current;
                if (b == (byte)',')
                {
                    _lexer.Advance();
                    if (_options.Version < TomlVersion.V1_1)
                    {
                        _lexer.SkipSpacesTabs();
                        if (_lexer.Current == (byte)'}')
                        {
                            throw Error(TomlErrorCode.UnexpectedToken, _lexer.Position, 1, "Trailing commas are not allowed in inline tables in TOML 1.0.");
                        }
                    }
                    continue;
                }

                if (b == (byte)'}')
                {
                    _lexer.Advance();
                    return;
                }

                throw Error(TomlErrorCode.UnexpectedToken, _lexer.Position, 1, "Expected ',' or '}' in an inline table.");
            }
        }

        /// <summary>Skips whitespace, line terminators and comments inside arrays/inline tables.</summary>
        private void SkipValueTrivia()
        {
            while (!_lexer.IsEof)
            {
                byte b = _lexer.Current;
                if (b == (byte)' ' || b == (byte)'\t')
                {
                    _lexer.Advance();
                    continue;
                }

                if (b == (byte)'\n' || b == (byte)'\r')
                {
                    _lexer.SkipNewline();
                    continue;
                }

                if (b == (byte)'#')
                {
                    _lexer.SkipComment(out _, out _);
                    continue;
                }

                break;
            }
        }

        // ------------------------------------------------------------------
        // Keys
        // ------------------------------------------------------------------

        /// <summary>Converts the lexed key segments into interned <see cref="KeyInfo"/> values.</summary>
        private void BuildKeyInfos()
        {
            _keyInfos.Clear();

            foreach (TomlLexer.KeySegment segment in _segments)
            {
                int nameId;
                if (segment.Body.IsEscapeFree)
                {
                    nameId = _builder.Keys.InternSourceSlice(segment.Body.Start, segment.Body.Length);
                }
                else
                {
                    ReadOnlySpan<byte> body = _source.AsSpan(segment.Body.Start, segment.Body.Length);
                    if (body.IndexOf((byte)'\\') < 0)
                    {
                        nameId = _builder.Keys.InternSourceSlice(segment.Body.Start, segment.Body.Length);
                    }
                    else
                    {
                        byte[] decoded = TomlStringEscapes.DecodeBasicStringEscapes(body, _options.Version);
                        nameId = _builder.Keys.Intern(decoded);
                    }
                }

                _keyInfos.Add(new KeyInfo(segment.Start, segment.Length, nameId, segment.WasQuoted));
            }
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        private void CheckTokenLength(int length)
        {
            if (length > _options.MaxTokenLength)
            {
                throw ThrowHelper.ResourceLimit(
                    $"A token of {length} bytes exceeds the maximum token length of {_options.MaxTokenLength} bytes.");
            }
        }

        private static bool IsRadixInteger(ReadOnlySpan<byte> token)
        {
            int i = 0;
            if (i < token.Length && (token[i] == (byte)'-' || token[i] == (byte)'+')) i++;
            return token.Length - i >= 2
                && token[i] == (byte)'0'
                && (token[i + 1] == (byte)'x' || token[i + 1] == (byte)'o' || token[i + 1] == (byte)'b');
        }

        // Separator-first: most candidate tokens are plain integers, so rejecting on the
        // '-'/':' delimiter byte (one load + compare) is far cheaper than running the
        // digit loops before discovering the token is not a date/time. Pure predicate,
        // so the reordered AND chain returns exactly the same result.
        private bool LooksLikeDateAt(int index)
            => index + 10 <= _source.Length
            && _source[index + 4] == (byte)'-'
            && _source[index + 7] == (byte)'-'
            && IsDigitAt(index) && IsDigitAt(index + 1) && IsDigitAt(index + 2) && IsDigitAt(index + 3)
            && IsDigitAt(index + 5) && IsDigitAt(index + 6)
            && IsDigitAt(index + 8) && IsDigitAt(index + 9);

        private bool LooksLikeTimeAt(int index)
            => index + 5 <= _source.Length
            && _source[index + 2] == (byte)':'
            && IsDigitAt(index) && IsDigitAt(index + 1)
            && IsDigitAt(index + 3) && IsDigitAt(index + 4);

        private bool IsDigitAt(int index)
            => (uint)index < (uint)_source.Length && _source[index] >= (byte)'0' && _source[index] <= (byte)'9';

        private TomlSyntaxException Error(TomlErrorCode code, int offset, int length, string message)
            => ThrowHelper.Syntax(code, offset, length, _source, message);
    }
}
