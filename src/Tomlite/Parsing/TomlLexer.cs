using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace Tomlite;

/// <summary>
/// Zero-allocation lexical scanner over a UTF-8 TOML document. The scanner owns a position
/// into the source; all scan methods leave the position immediately after the scanned token
/// and return offsets/lengths (never strings) so callers can preserve exact source spans.
/// Validation is strict: malformed input throws <see cref="TomlSyntaxException"/> with a
/// precise error built by <see cref="ThrowHelper.Syntax(TomlErrorCode, int, int, ReadOnlySpan{byte}, string, string?)"/>.
/// </summary>
internal ref struct TomlLexer
{
    private readonly ReadOnlySpan<byte> _source;
    private int _pos;
    private readonly TomlVersion _version;

    public TomlLexer(ReadOnlySpan<byte> source, TomlVersion version = TomlVersion.Latest)
    {
        _source = source;
        _pos = 0;
        _version = version;
    }

    // ---------------------------------------------------------------- position

    public ReadOnlySpan<byte> Source => _source;

    public int Position
    {
        get => _pos;
        set => _pos = value;
    }

    public int Length => _source.Length;

    public int Remaining => _source.Length - _pos;

    public bool IsEof => _pos >= _source.Length;

    public byte Current => _pos < _source.Length ? _source[_pos] : (byte)0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte Peek(int offset = 0)
    {
        int index = _pos + offset;
        return (uint)index < (uint)_source.Length ? _source[index] : (byte)0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte Advance()
        => _pos < _source.Length ? _source[_pos++] : (byte)0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Advance(int count)
    {
        _pos = count >= _source.Length - _pos ? _source.Length : _pos + count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryConsume(byte b)
    {
        if (_pos < _source.Length && _source[_pos] == b)
        {
            _pos++;
            return true;
        }
        return false;
    }

    public ReadOnlySpan<byte> SliceFrom(int start) => _source[start.._pos];

    public ReadOnlySpan<byte> Slice(int start, int length) => _source.Slice(start, length);

    private static readonly System.Buffers.SearchValues<byte> s_spacesTabs = System.Buffers.SearchValues.Create(" \t"u8);
    private static readonly System.Buffers.SearchValues<byte> s_bareKeyChars = System.Buffers.SearchValues.Create("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ_abcdefghijklmnopqrstuvwxyz-"u8);

    // A2: single-line string scans use one SearchValues hit-test per body stretch instead
    // of a per-byte state machine. The set is every byte the scan must act on: all control
    // bytes 0x00-0x1F except tab (legal content), the terminator, the backslash (basic
    // strings only) and DEL. Bytes >= 0x80 are transparent — whole-document UTF-8 validity
    // is established once up front (ValidateUtf8Whole), so they need no per-byte checks.
    private static readonly System.Buffers.SearchValues<byte> s_basicStringSpecials = CreateStringSpecials((byte)'"', hasEscape: true);
    private static readonly System.Buffers.SearchValues<byte> s_literalStringSpecials = CreateStringSpecials((byte)'\'', hasEscape: false);

    /// <summary>
    /// Builds the special-byte set for one single-line string kind on a fixed 34-byte stack
    /// buffer (31 controls minus tab, plus quote, optional backslash, DEL); only the two
    /// SearchValues instances ever allocate, keeping static initialization cold-start friendly.
    /// </summary>
    private static System.Buffers.SearchValues<byte> CreateStringSpecials(byte quote, bool hasEscape)
    {
        Span<byte> bytes = stackalloc byte[34];
        int count = 0;
        for (int b = 0x00; b <= 0x1F; b++)
        {
            if (b == (byte)'\t') continue;
            bytes[count++] = (byte)b;
        }
        bytes[count++] = quote;
        if (hasEscape)
        {
            bytes[count++] = (byte)'\\';
        }
        bytes[count++] = 0x7F;
        return System.Buffers.SearchValues.Create(bytes[..count]);
    }

    /// <summary>Skips spaces and tabs (TOML significant whitespace); returns the count skipped.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int SkipSpacesTabs()
    {
        var remaining = _source.Slice(_pos);
        // Most token boundaries have no whitespace or a single separator. Avoid
        // setting up a vector scan there; keep it for longer indentation runs.
        if (remaining.IsEmpty || (remaining[0] != (byte)' ' && remaining[0] != (byte)'\t')) return 0;
        if (remaining.Length == 1 || (remaining[1] != (byte)' ' && remaining[1] != (byte)'\t'))
        {
            _pos++;
            return 1;
        }

        int skipped = remaining.IndexOfAnyExcept(s_spacesTabs);
        if (skipped < 0)
        {
            int advanced = _source.Length - _pos;
            _pos = _source.Length;
            return advanced;
        }
        _pos += skipped;
        return skipped;
    }

    /// <summary>True when the scanner is at a line terminator (LF or CRLF) or EOF.</summary>
    public bool AtLineEnd => IsEof || Current == (byte)'\n' || Current == (byte)'\r';

    /// <summary>
    /// Scans a comment starting at '#'. Returns false when the current byte is not '#'
    /// (position unchanged). On success advances past the comment text (not the newline)
    /// and yields the comment body span (without '#').
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool SkipComment(out int start, out int length)
    {
        start = _pos;
        length = 0;
        if (IsEof || _source[_pos] != (byte)'#') return false;

        _pos++;
        start = _pos;
        while (_pos < _source.Length)
        {
            byte b = _source[_pos];
            if (b == (byte)'\n' || b == (byte)'\r') break;
            if (b != (byte)'\t' && (b < 0x20 || b == 0x7F))
                throw Error(TomlErrorCode.InvalidToken, _pos, 1, "Control character in comment.");
            _pos++;
        }
        length = _pos - start;
        return true;
    }

    /// <summary>
    /// Skips one line terminator. Returns its byte width (1 for LF, 2 for CRLF, 0 at EOF or
    /// when the current byte is not a terminator). A lone CR is rejected.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int SkipNewline()
    {
        if (IsEof) return 0;
        if (_source[_pos] == (byte)'\n')
        {
            _pos++;
            return 1;
        }
        if (_source[_pos] == (byte)'\r')
        {
            if (_pos + 1 < _source.Length && _source[_pos + 1] == (byte)'\n')
            {
                _pos += 2;
                return 2;
            }
            throw Error(TomlErrorCode.InvalidToken, _pos, 1, "A carriage return must be followed by a line feed.");
        }
        return 0;
    }

    // ---------------------------------------------------------------- keys

    /// <summary>True if the byte can appear in a bare key: A-Z a-z 0-9 _ -</summary>
    public static bool IsBareKeyChar(byte b)
        => (b >= (byte)'A' && b <= (byte)'Z')
        || (b >= (byte)'a' && b <= (byte)'z')
        || (b >= (byte)'0' && b <= (byte)'9')
        || b == (byte)'_' || b == (byte)'-';

    /// <summary>
    /// Scans one key segment at the current position: either a bare key or a quoted
    /// basic/literal string. Returns the raw segment span (quotes included) and whether
    /// it was quoted. Throws on an empty or malformed segment.
    /// </summary>
    public KeySegment ScanKeySegment()
    {
        if (IsEof)
            throw Error(TomlErrorCode.UnexpectedEof, _pos, 0, "Expected a key, found end of input.");

        int start = _pos;
        byte b = Current;

        if (b == (byte)'"')
        {
            var body = ScanBasicString(allowMultiline: false);
            return new KeySegment(start, _pos - start, wasQuoted: true, body);
        }
        if (b == (byte)'\'')
        {
            var body = ScanLiteralString(allowMultiline: false);
            return new KeySegment(start, _pos - start, wasQuoted: true, body);
        }
        if (!IsBareKeyChar(b))
            throw Error(TomlErrorCode.InvalidToken, _pos, 1, "Invalid character in key.");

        int skipped = _source.Slice(_pos).IndexOfAnyExcept(s_bareKeyChars);
        if (skipped < 0)
        {
            _pos = _source.Length;
        }
        else
        {
            _pos += skipped;
        }
        int length = _pos - start;
        return new KeySegment(start, length, wasQuoted: false, new StringBody(start, length, isMultiline: false, isLiteral: true, isEscapeFree: true));
    }

    /// <summary>
    /// Scans a dotted key expression (<c>a.b."c.d"</c>) starting at the current position.
    /// Whitespace around dots is allowed. Appends each segment's raw span to <paramref name="segments"/>
    /// (cleared first) and returns the number of segments; the position ends right after the last segment.
    /// </summary>
    public int ScanDottedKey(List<KeySegment> segments)
    {
        segments.Clear();
        while (true)
        {
            SkipSpacesTabs();
            segments.Add(ScanKeySegment());
            SkipSpacesTabs();
            if (!TryConsume((byte)'.')) break;
        }
        return segments.Count;
    }

    /// <summary>A scanned key segment: raw source span plus the content span (quotes stripped).</summary>
    public readonly struct KeySegment
    {
        public KeySegment(int start, int length, bool wasQuoted, StringBody body)
        {
            Start = start;
            Length = length;
            WasQuoted = wasQuoted;
            Body = body;
        }

        /// <summary>Absolute offset of the raw segment (including quotes).</summary>
        public int Start { get; }
        /// <summary>Raw byte length (including quotes).</summary>
        public int Length { get; }
        /// <summary>True when the segment was written as a quoted string.</summary>
        public bool WasQuoted { get; }
        /// <summary>Content span between the quotes (still escaped for basic strings).</summary>
        public StringBody Body { get; }
    }

    // ---------------------------------------------------------------- strings

    /// <summary>
    /// Scans a basic string at the current position, including its quotes. When
    /// <paramref name="allowMultiline"/> is true a <c>"""</c> opener selects the multiline form.
    /// Returns the content span (between delimiters, still containing escapes; the opening
    /// newline of multiline strings is already trimmed). Throws on invalid content.
    /// </summary>
    public StringBody ScanBasicString(bool allowMultiline = true)
    {
        if (IsEof || Current != (byte)'"')
            throw Error(TomlErrorCode.InvalidString, _pos, 0, "Expected a basic string.");

        if (Peek(1) == (byte)'"' && Peek(2) == (byte)'"')
        {
            if (!allowMultiline)
                throw Error(TomlErrorCode.InvalidString, _pos, 3, "Multi-line strings are not allowed here.");
            return ScanMultilineBasic();
        }

        _pos++;
        int contentStart = _pos;
        bool hasEscape = false;
        const int EscapeScalarWindow = 16;
        while (true)
        {
            int hit = _source.Slice(_pos).IndexOfAny(s_basicStringSpecials);
            if (hit < 0)
                throw Error(TomlErrorCode.UnexpectedEof, _source.Length, 0, "Unterminated basic string.");

            _pos += hit;
            byte b = Current;
            if (b == (byte)'"')
            {
                int end = _pos;
                _pos++;
                return new StringBody(contentStart, end - contentStart, isMultiline: false, isLiteral: false, bodyValidated: true, isEscapeFree: !hasEscape);
            }
            if (b == (byte)'\\')
            {
                hasEscape = true;
                _pos++;
                ScanBasicEscape();

                // Absorb dense escapes with a 16-byte scalar window instead of re-entering
                // vectorized IndexOfAny on every short inter-escape run (avoids repeated ARM64
                // NEON mask-extract / x64 vzeroupper overhead).
                int ordinary = 0;
                while ((uint)_pos < (uint)_source.Length && ordinary < EscapeScalarWindow)
                {
                    byte nb = _source[_pos];
                    if (nb == (byte)'"')
                    {
                        int end = _pos;
                        _pos++;
                        return new StringBody(contentStart, end - contentStart, isMultiline: false, isLiteral: false, bodyValidated: true);
                    }
                    if (nb == (byte)'\\')
                    {
                        _pos++;
                        ScanBasicEscape();
                        ordinary = 0;
                        continue;
                    }
                    if (nb <= 0x1F)
                    {
                        if (nb == (byte)'\t')
                        {
                            _pos++;
                            ordinary++;
                            continue;
                        }
                        if (nb == (byte)'\n' || nb == (byte)'\r')
                            throw Error(TomlErrorCode.InvalidString, _pos, 1, "A single-line string cannot contain a newline.");
                        throw Error(TomlErrorCode.InvalidString, _pos, 1, "Control character in string.");
                    }
                    if (nb == 0x7F)
                        throw Error(TomlErrorCode.InvalidString, _pos, 1, "Control character in string.");

                    _pos++;
                    ordinary++;
                }

                if ((uint)_pos >= (uint)_source.Length)
                    throw Error(TomlErrorCode.UnexpectedEof, _source.Length, 0, "Unterminated basic string.");

                continue;
            }
            if (b == (byte)'\n' || b == (byte)'\r')
                throw Error(TomlErrorCode.InvalidString, _pos, 1, "A single-line string cannot contain a newline.");
            // Any other special hit is a control byte or DEL; tab is not in the set.
            throw Error(TomlErrorCode.InvalidString, _pos, 1, "Control character in string.");
        }
    }

    /// <summary>Scans a literal string at the current position (no escape processing).</summary>
    public StringBody ScanLiteralString(bool allowMultiline = true)
    {
        if (IsEof || Current != (byte)'\'')
            throw Error(TomlErrorCode.InvalidString, _pos, 0, "Expected a literal string.");

        if (Peek(1) == (byte)'\'' && Peek(2) == (byte)'\'')
        {
            if (!allowMultiline)
                throw Error(TomlErrorCode.InvalidString, _pos, 3, "Multi-line strings are not allowed here.");
            return ScanMultilineLiteral();
        }

        _pos++;
        int contentStart = _pos;
        while (true)
        {
            int hit = _source.Slice(_pos).IndexOfAny(s_literalStringSpecials);
            if (hit < 0)
                throw Error(TomlErrorCode.UnexpectedEof, _source.Length, 0, "Unterminated literal string.");

            _pos += hit;
            byte b = Current;
            if (b == (byte)'\'')
            {
                int end = _pos;
                _pos++;
                return new StringBody(contentStart, end - contentStart, isMultiline: false, isLiteral: true, bodyValidated: true, isEscapeFree: true);
            }
            if (b == (byte)'\n' || b == (byte)'\r')
                throw Error(TomlErrorCode.InvalidString, _pos, 1, "A single-line string cannot contain a newline.");
            // Any other special hit is a control byte or DEL; tab is not in the set.
            throw Error(TomlErrorCode.InvalidString, _pos, 1, "Control character in string.");
        }
    }

    /// <summary>Scans a multi-line basic string at <c>"""</c>; trims the newline directly after the opener.</summary>
    public StringBody ScanMultilineBasic()
    {
        if (IsEof || Current != (byte)'"' || Peek(1) != (byte)'"' || Peek(2) != (byte)'"')
            throw Error(TomlErrorCode.InvalidString, _pos, 0, "Expected a multi-line basic string.");

        _pos += 3;
        TrimOpeningNewline();
        int contentStart = _pos;
        bool hasEscape = false;

        while (true)
        {
            if (IsEof)
                throw Error(TomlErrorCode.UnexpectedEof, _pos, 0, "Unterminated multi-line basic string.");

            byte b = Current;
            if (b == (byte)'"')
            {
                int runStart = _pos;
                int run = 0;
                while (!IsEof && Current == (byte)'"') { _pos++; run++; }
                if (run >= 3)
                {
                    if (run > 5)
                        throw Error(TomlErrorCode.InvalidString, runStart, run, "Too many consecutive quotes in multi-line basic string.");
                    int contentEnd = runStart + (run - 3);
                    return new StringBody(contentStart, contentEnd - contentStart, isMultiline: true, isLiteral: false, bodyValidated: true, isEscapeFree: !hasEscape);
                }
                continue;
            }

            if (b == (byte)'\\')
            {
                hasEscape = true;
                _pos++;
                if (IsEof)
                    throw Error(TomlErrorCode.UnexpectedEof, _pos, 0, "Unterminated multi-line basic string.");
                b = Current;
                if (b == (byte)'\n' || b == (byte)'\r')
                {
                    SkipContinuationWhitespace();
                    continue;
                }
                if (b == (byte)' ' || b == (byte)'\t')
                {
                    int wsStart = _pos;
                    while (!IsEof && (Current == (byte)' ' || Current == (byte)'\t')) _pos++;
                    if (IsEof || (Current != (byte)'\n' && Current != (byte)'\r'))
                        throw Error(TomlErrorCode.InvalidEscape, wsStart, 1, "A backslash followed by whitespace must end the line.");
                    SkipContinuationWhitespace();
                    continue;
                }
                ScanBasicEscape();
                continue;
            }

            if (b == (byte)'\r')
            {
                if (Peek(1) != (byte)'\n')
                    throw Error(TomlErrorCode.InvalidString, _pos, 1, "A carriage return must be followed by a line feed.");
                _pos += 2;
                continue;
            }
            if (b == (byte)'\n') { _pos++; continue; }
            if (b != (byte)'\t' && (b < 0x20 || b == 0x7F))
                throw Error(TomlErrorCode.InvalidString, _pos, 1, "Control character in string.");
            _pos++;
        }
    }

    /// <summary>Scans a multi-line literal string at <c>'''</c>; trims the newline directly after the opener.</summary>
    public StringBody ScanMultilineLiteral()
    {
        if (IsEof || Current != (byte)'\'' || Peek(1) != (byte)'\'' || Peek(2) != (byte)'\'')
            throw Error(TomlErrorCode.InvalidString, _pos, 0, "Expected a multi-line literal string.");

        _pos += 3;
        TrimOpeningNewline();
        int contentStart = _pos;

        while (true)
        {
            if (IsEof)
                throw Error(TomlErrorCode.UnexpectedEof, _pos, 0, "Unterminated multi-line literal string.");

            byte b = Current;
            if (b == (byte)'\'')
            {
                int runStart = _pos;
                int run = 0;
                while (!IsEof && Current == (byte)'\'') { _pos++; run++; }
                if (run >= 3)
                {
                    if (run > 5)
                        throw Error(TomlErrorCode.InvalidString, runStart, run, "Too many consecutive quotes in multi-line literal string.");
                    int contentEnd = runStart + (run - 3);
                    return new StringBody(contentStart, contentEnd - contentStart, isMultiline: true, isLiteral: true, bodyValidated: true, isEscapeFree: true);
                }
                continue;
            }

            if (b == (byte)'\r')
            {
                if (Peek(1) != (byte)'\n')
                    throw Error(TomlErrorCode.InvalidString, _pos, 1, "A carriage return must be followed by a line feed.");
                _pos += 2;
                continue;
            }
            if (b == (byte)'\n') { _pos++; continue; }
            if (b != (byte)'\t' && (b < 0x20 || b == 0x7F))
                throw Error(TomlErrorCode.InvalidString, _pos, 1, "Control character in string.");
            _pos++;
        }
    }

    private void TrimOpeningNewline()
    {
        if (IsEof) return;
        if (Current == (byte)'\n') { _pos++; return; }
        if (Current == (byte)'\r')
        {
            if (Peek(1) != (byte)'\n')
                throw Error(TomlErrorCode.InvalidString, _pos, 1, "A carriage return must be followed by a line feed.");
            _pos += 2;
        }
    }

    private void SkipContinuationWhitespace()
    {
        while (!IsEof)
        {
            byte b = Current;
            if (b == (byte)' ' || b == (byte)'\t' || b == (byte)'\n') { _pos++; continue; }
            if (b == (byte)'\r')
            {
                if (Peek(1) != (byte)'\n')
                    throw Error(TomlErrorCode.InvalidString, _pos, 1, "A carriage return must be followed by a line feed.");
                _pos += 2;
                continue;
            }
            break;
        }
    }

    /// <summary>Validates one escape sequence; the position must be just after the backslash.</summary>
    private int ScanBasicEscape()
    {
        if (IsEof)
            throw Error(TomlErrorCode.UnexpectedEof, _pos, 0, "Unterminated escape sequence.");

        int start = _pos;
        byte b = Current;
        switch (b)
        {
            case (byte)'b':
            case (byte)'t':
            case (byte)'n':
            case (byte)'f':
            case (byte)'r':
            case (byte)'"':
            case (byte)'\\':
                _pos++;
                return 1;

            case (byte)'e':
                if (_version < TomlVersion.V1_1)
                    throw Error(TomlErrorCode.InvalidEscape, start - 1, 2, "Escape sequence '\\e' is only permitted in TOML 1.1 or later.");
                _pos++;
                return 1;

            case (byte)'x':
                if (_version < TomlVersion.V1_1)
                    throw Error(TomlErrorCode.InvalidEscape, start - 1, 2, "Escape sequence '\\x' is only permitted in TOML 1.1 or later.");
                _pos++;
                ReadHexDigits(2, start);
                return 3;

            case (byte)'u':
                _pos++;
                int u = ReadHexDigits(4, start);
                if (u is >= 0xD800 and <= 0xDFFF)
                    throw Error(TomlErrorCode.InvalidEscape, start, 2, "Escape sequence encodes a surrogate code point.");
                return 5;

            case (byte)'U':
                _pos++;
                int big = ReadHexDigits(8, start);
                if ((uint)big > 0x10FFFF || (big is >= 0xD800 and <= 0xDFFF))
                    throw Error(TomlErrorCode.InvalidEscape, start, 2, "Escape sequence is not a valid Unicode scalar value.");
                return 9;

            default:
                throw Error(TomlErrorCode.InvalidEscape, start, 1, "Invalid escape sequence.");
        }
    }

    private int ReadHexDigits(int count, int escapeStart)
    {
        int value = 0;
        for (int i = 0; i < count; i++)
        {
            if (IsEof)
                throw Error(TomlErrorCode.UnexpectedEof, _pos, 0, "Unterminated escape sequence.");
            int digit = TomlStringEscapes.HexValue(Current);
            if (digit < 0)
                throw Error(TomlErrorCode.InvalidEscape, escapeStart, _pos - escapeStart + 1, "Escape sequence contains a non-hexadecimal digit.");
            value = (value << 4) | digit;
            _pos++;
        }
        return value;
    }

    /// <summary>
    /// A scanned string: absolute content span (between delimiters) plus shape information.
    /// For basic strings the span still contains escapes; use <see cref="TomlStringEscapes.DecodeBasicStringEscapes"/>.
    /// </summary>
    public readonly struct StringBody
    {
        public StringBody(int start, int length, bool isMultiline, bool isLiteral, bool bodyValidated = false, bool isEscapeFree = false)
        {
            Start = start;
            Length = length;
            IsMultiline = isMultiline;
            IsLiteral = isLiteral;
            BodyValidated = bodyValidated;
            IsEscapeFree = isEscapeFree;
        }

        public int Start { get; }
        public int Length { get; }
        public bool IsMultiline { get; }
        public bool IsLiteral { get; }
        public bool IsEscapeFree { get; }

        /// <summary>
        /// A1: true when the lexer scan itself enforced every rule parse-time string
        /// validation would enforce (delimiters, control bytes, escapes incl. version
        /// gates, multiline continuations). The parser uses this to skip the second
        /// ValidateScalar walk over the same span.
        /// </summary>
        /// <remarks>
        /// Lockstep contract: every one of the four value-string scan paths
        /// (single-line basic, single-line literal, multi-line basic, multi-line literal)
        /// either throws <c>TomlSyntaxException</c> or returns <c>BodyValidated == true</c>.
        /// There is no third outcome for a string token. <c>BodyValidated == false</c> is
        /// reserved for non-string bodies — bare keys and other tokens that reuse this
        /// struct as a span carrier without string semantics. Consumers may therefore
        /// treat an accepted value string as validated without a fallback re-validation
        /// walk (guarded by an assert in the parser).
        /// </remarks>
        public bool BodyValidated { get; }

        public ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> source) => source.Slice(Start, Length);
    }

    // ---------------------------------------------------------------- numbers & booleans

    /// <summary>
    /// Scans a scalar token (number, <c>true</c>/<c>false</c>, <c>inf</c>/<c>nan</c>) from the
    /// current position to its end. Token boundaries follow the TOML grammar; the caller decides
    /// the semantic kind. Returns the token span and advances past it.
    /// </summary>
    public ScalarToken ScanScalarToken()
    {
        int start = _pos;
        if (!IsValueStart(Current))
            throw Error(TomlErrorCode.InvalidToken, _pos, 1, "Expected a scalar value.");
        while (!IsEof && IsValueChar(Current)) _pos++;
        int length = _pos - start;
        if (length == 0)
            throw Error(TomlErrorCode.InvalidToken, _pos, 1, "Expected a scalar value.");

        // A date-time may use a space as the date/time separator ("1979-05-27 07:32:00Z").
        // Only bridge the space when the prefix is exactly a local date and a time follows.
        if (length == 10 && LooksLikeDateAt(start) && !IsEof && Current == (byte)' ' && LooksLikeTimeAt(_pos + 1))
        {
            _pos++;
            while (!IsEof && (IsValueChar(Current) || Current == (byte)':')) _pos++;
            length = _pos - start;
        }
        return new ScalarToken(start, length);
    }

    private static bool IsValueStart(byte b)
        => (b >= (byte)'0' && b <= (byte)'9') || b == (byte)'-' || b == (byte)'+' || b == (byte)'i'
        || b == (byte)'n' || b == (byte)'t' || b == (byte)'f' || b == (byte)'a' || b == (byte)'e';

    private static bool IsValueChar(byte b)
        => (b >= (byte)'0' && b <= (byte)'9')
        || (b >= (byte)'a' && b <= (byte)'z')
        || (b >= (byte)'A' && b <= (byte)'Z')
        || b == (byte)'_' || b == (byte)'+' || b == (byte)'-' || b == (byte)'.' || b == (byte)':';

    /// <summary>A raw scalar token span (decimal/hex/oct/bin number, float, boolean or date-time).</summary>
    public readonly struct ScalarToken
    {
        public ScalarToken(int start, int length)
        {
            Start = start;
            Length = length;
        }

        public int Start { get; }
        public int Length { get; }

        public ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> source) => source.Slice(Start, Length);
    }

    /// <summary>True when a validated numeric token uses float syntax (fraction or exponent) or is inf/nan.</summary>
    public static bool LooksLikeFloat(ReadOnlySpan<byte> token)
    {
        int i = 0;
        if (i < token.Length && (token[i] == (byte)'-' || token[i] == (byte)'+')) i++;
        var body = token[i..];
        if (body.SequenceEqual("inf"u8) || body.SequenceEqual("nan"u8)) return true;
        foreach (var b in body)
        {
            if (b == (byte)'.' || b == (byte)'e' || b == (byte)'E') return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- date-time

    /// <summary>
    /// Scans a date-time value at the current position. Recognizes local date (<c>yyyy-mm-dd</c>),
    /// local time (<c>hh:mm[:ss[.f]]</c>), local date-time (<c>date[T ]time</c>) and offset
    /// date-time (with <c>Z</c> or <c>±hh:mm</c>). Returns the token span and the discriminating
    /// <see cref="TomlKind"/>; throws <see cref="TomlErrorCode.InvalidDateTime"/> on malformed input.
    /// </summary>
    public DateTimeToken ScanDateTime()
    {
        int start = _pos;

        if (LooksLikeDateAt(_pos))
        {
            ValidateDateAt(_pos, start);
            int after = start + 10;
            if (after < _source.Length && (_source[after] == (byte)'T' || _source[after] == (byte)'t'))
            {
                _pos = after + 1;
                if (!LooksLikeTimeAt(_pos))
                    throw Error(TomlErrorCode.InvalidDateTime, _pos, 0, "Expected a time after the date separator.");
                int timeStart = _pos;
                ValidateTimeAt(_pos, start);
                _pos = timeStart + ScannedTimeLength;
                bool hasOffset = TryScanOffset();
                int length = _pos - start;
                return new DateTimeToken(start, length, hasOffset ? TomlKind.OffsetDateTime : TomlKind.LocalDateTime);
            }

            // A space separator only applies when a time actually follows; otherwise this is a local date.
            if (after < _source.Length && _source[after] == (byte)' ' && LooksLikeTimeAt(after + 1))
            {
                _pos = after + 1;
                int timeStart = _pos;
                ValidateTimeAt(_pos, start);
                _pos = timeStart + ScannedTimeLength;
                bool hasOffset = TryScanOffset();
                int length = _pos - start;
                return new DateTimeToken(start, length, hasOffset ? TomlKind.OffsetDateTime : TomlKind.LocalDateTime);
            }

            _pos = after;
            return new DateTimeToken(start, 10, TomlKind.LocalDate);
        }

        if (LooksLikeTimeAt(start))
        {
            ValidateTimeAt(start, start);
            _pos = start + ScannedTimeLength;
            return new DateTimeToken(start, _pos - start, TomlKind.LocalTime);
        }

        throw Error(TomlErrorCode.InvalidDateTime, start, 1, "Invalid date-time value.");
    }

    /// <summary>A scanned date-time token span plus its kind.</summary>
    public readonly struct DateTimeToken
    {
        public DateTimeToken(int start, int length, TomlKind kind)
        {
            Start = start;
            Length = length;
            Kind = kind;
        }

        public int Start { get; }
        public int Length { get; }
        public TomlKind Kind { get; }

        public ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> source) => source.Slice(Start, Length);
    }

    // The time validation writes its consumed length here so ScanDateTime can advance without
    // a second pass; kept as an instance field because ref structs cannot return tuples cheaply
    // from a private helper without allocating.
    private int ScannedTimeLength;

    // Separator-first (mirrors TomlParser.LooksLikeDateAt): reject on the '-'/':'
    // delimiter byte before running the digit loops; identical result, cheaper for
    // the common non-date/time token.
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

    private bool IsDigitAt(int index) => (uint)index < (uint)_source.Length && _source[index] >= (byte)'0' && _source[index] <= (byte)'9';

    private int DigitAt(int index) => _source[index] - (byte)'0';

    private void ValidateDateAt(int index, int tokenStart)
    {
        int year = ReadDigitsAt(index, 4);
        int month = ReadDigitsAt(index + 5, 2);
        int day = ReadDigitsAt(index + 8, 2);
        if (!TomlLocalDate.IsValidDate(year, month, day))
            throw Error(TomlErrorCode.InvalidDateTime, tokenStart, 10, "Date is out of range.");
    }

    private int ReadDigitsAt(int index, int count)
    {
        int value = 0;
        for (int i = 0; i < count; i++) value = value * 10 + DigitAt(index + i);
        return value;
    }

    private void ValidateTimeAt(int index, int tokenStart)
    {
        int hour = ReadDigitsAt(index, 2);
        int minute = ReadDigitsAt(index + 3, 2);
        int pos = index + 5;
        int second = 0;

        if (hour > 23 || minute > 59)
            throw Error(TomlErrorCode.InvalidDateTime, tokenStart, pos - tokenStart, "Time is out of range.");

        if (pos < _source.Length && _source[pos] == (byte)':')
        {
            pos++;
            if (pos + 2 > _source.Length || !IsDigitAt(pos) || !IsDigitAt(pos + 1))
                throw Error(TomlErrorCode.InvalidDateTime, pos, 0, "Expected two second digits.");
            second = ReadDigitsAt(pos, 2);
            pos += 2;
            if (second > 60)
                throw Error(TomlErrorCode.InvalidDateTime, tokenStart, pos - tokenStart, "Time is out of range.");

            if (pos < _source.Length && _source[pos] == (byte)'.')
            {
                pos++;
                int fracStart = pos;
                while (pos < _source.Length && _source[pos] >= (byte)'0' && _source[pos] <= (byte)'9') pos++;
                if (pos == fracStart)
                    throw Error(TomlErrorCode.InvalidDateTime, fracStart, 0, "Expected fractional second digits.");
            }
        }
        else if (_version < TomlVersion.V1_1)
        {
            throw Error(TomlErrorCode.InvalidDateTime, tokenStart, pos - tokenStart, "Seconds must not be omitted in TOML 1.0.");
        }

        ScannedTimeLength = pos - index;
    }

    private bool TryScanOffset()
    {
        if (IsEof) return false;

        byte b = Current;
        if (b == (byte)'Z' || b == (byte)'z')
        {
            _pos++;
            return true;
        }
        if (b != (byte)'+' && b != (byte)'-') return false;

        int signPos = _pos;
        if (_pos + 6 > _source.Length
            || !IsDigitAt(_pos + 1) || !IsDigitAt(_pos + 2)
            || _source[_pos + 3] != (byte)':'
            || !IsDigitAt(_pos + 4) || !IsDigitAt(_pos + 5))
            throw Error(TomlErrorCode.InvalidDateTime, signPos, 1, "Invalid time offset.");

        int hours = ReadDigitsAt(_pos + 1, 2);
        int minutes = ReadDigitsAt(_pos + 4, 2);
        if (hours > 23 || minutes > 59)
            throw Error(TomlErrorCode.InvalidDateTime, signPos, 6, "Time offset is out of range.");

        _pos += 6;
        return true;
    }

    // ---------------------------------------------------------------- errors

    [MethodImpl(MethodImplOptions.NoInlining)]
    private TomlSyntaxException Error(TomlErrorCode code, int offset, int length, string message)
        => ThrowHelper.Syntax(code, offset, length, _source, message);

    // ---------------------------------------------------------------- UTF-8

    /// <summary>Validates that the whole buffer is well-formed UTF-8. Throws <see cref="TomlErrorCode.InvalidUtf8"/> at the first bad byte.</summary>
    public static void ValidateUtf8Whole(ReadOnlySpan<byte> source)
    {
        if (System.Text.Unicode.Utf8.IsValid(source))
        {
            return;
        }

        int index = 0;
        while (index < source.Length)
        {
            if (source[index] < 0x80)
            {
                index++;
                continue;
            }
            var status = Rune.DecodeFromUtf8(source[index..], out _, out int consumed);
            if (status != OperationStatus.Done)
                throw ThrowHelper.Syntax(TomlErrorCode.InvalidUtf8, index, 1, source, "The document is not valid UTF-8.");
            index += consumed;
        }
    }
}
