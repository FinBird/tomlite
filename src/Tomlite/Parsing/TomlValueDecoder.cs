using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace Tomlite;

/// <summary>
/// Decodes a raw TOML value (as source bytes) into its semantic representation.
/// One method per scalar kind; arrays/inline tables stay node-backed on the read path.
/// </summary>
internal static class TomlValueDecoder
{
    /// <summary>Decodes a string value (basic, literal, or multi-line). Raw bytes include the quotes.</summary>
    public static string DecodeString(ReadOnlySpan<byte> raw, ReadOnlySpan<byte> source, TomlVersion version = TomlVersion.Latest)
    {
        if (raw.IsEmpty)
        {
            throw ThrowHelper.Syntax(TomlErrorCode.InvalidString, source, "Empty string token.");
        }

        if (raw.Length >= 6 && raw[0] == (byte)'"' && raw[1] == (byte)'"' && raw[2] == (byte)'"')
        {
            if (!(raw[^1] == (byte)'"' && raw[^2] == (byte)'"' && raw[^3] == (byte)'"'))
            {
                throw ThrowHelper.Syntax(TomlErrorCode.InvalidString, source, "Unterminated multi-line basic string.");
            }
            ReadOnlySpan<byte> inner = raw.Slice(3, raw.Length - 6);
            SkipLeadingNewline(ref inner);
            return DecodeBasicBody(
                inner, multiline: true, source, version,
                "Invalid escape or control character in multi-line basic string.");
        }

        if (raw.Length >= 6 && raw[0] == (byte)'\'' && raw[1] == (byte)'\'' && raw[2] == (byte)'\'')
        {
            if (!(raw[^1] == (byte)'\'' && raw[^2] == (byte)'\'' && raw[^3] == (byte)'\''))
            {
                throw ThrowHelper.Syntax(TomlErrorCode.InvalidString, source, "Unterminated multi-line literal string.");
            }
            ReadOnlySpan<byte> inner = raw.Slice(3, raw.Length - 6);
            SkipLeadingNewline(ref inner);
            if (!IsValidLiteralBody(inner, multiline: true))
            {
                throw ThrowHelper.Syntax(TomlErrorCode.InvalidString, source, "Invalid control character in multi-line literal string.");
            }
            return Encoding.UTF8.GetString(inner);
        }

        if (raw[0] == (byte)'"')
        {
            if (raw.Length < 2 || raw[^1] != (byte)'"')
            {
                throw ThrowHelper.Syntax(TomlErrorCode.InvalidString, source, "Unterminated basic string.");
            }
            ReadOnlySpan<byte> inner = raw.Slice(1, raw.Length - 2);
            return DecodeBasicBody(
                inner, multiline: false, source, version,
                "Invalid escape or control character in basic string.");
        }

        if (raw[0] == (byte)'\'')
        {
            if (raw.Length < 2 || raw[^1] != (byte)'\'')
            {
                throw ThrowHelper.Syntax(TomlErrorCode.InvalidString, source, "Unterminated literal string.");
            }
            ReadOnlySpan<byte> inner = raw.Slice(1, raw.Length - 2);
            if (!IsValidLiteralBody(inner, multiline: false))
            {
                throw ThrowHelper.Syntax(TomlErrorCode.InvalidString, source, "Invalid control character in literal string.");
            }
            return Encoding.UTF8.GetString(inner);
        }

        throw ThrowHelper.Syntax(TomlErrorCode.InvalidString, source, "Value is not a TOML string.");
    }

    /// <summary>
    /// Trusted variant of <see cref="DecodeString"/> for tokens the active parse result
    /// already validated (parse-time <see cref="ValidateStringNoAlloc"/>). Skips the
    /// re-validation scan: escape-free bodies decode via one GetString over their own
    /// bytes; escape-bearing bodies go through <see cref="TryDecodeBasic"/> (its acceptance
    /// under <see cref="TomlVersion.Latest"/> is a superset of any parse-time version gate,
    /// so a validated token cannot fail). Any shape that does not match a validated string
    /// token — or a decode that unexpectedly fails — falls back to the fully validating
    /// <see cref="DecodeString"/> so errors stay byte-identical to the untrusted path.
    /// </summary>
    internal static string DecodeStringTrusted(ReadOnlySpan<byte> raw, bool escapeFree = false)
    {
        if (!raw.IsEmpty)
        {
            if (raw.Length >= 6 && raw[0] == (byte)'"' && raw[1] == (byte)'"' && raw[2] == (byte)'"')
            {
                if (raw[^1] == (byte)'"' && raw[^2] == (byte)'"' && raw[^3] == (byte)'"')
                {
                    ReadOnlySpan<byte> inner = raw.Slice(3, raw.Length - 6);
                    SkipLeadingNewline(ref inner);
                    return escapeFree ? Encoding.UTF8.GetString(inner) : DecodeBasicBodyTrusted(inner, multiline: true);
                }
            }
            else if (raw.Length >= 6 && raw[0] == (byte)'\'' && raw[1] == (byte)'\'' && raw[2] == (byte)'\'')
            {
                if (raw[^1] == (byte)'\'' && raw[^2] == (byte)'\'' && raw[^3] == (byte)'\'')
                {
                    ReadOnlySpan<byte> inner = raw.Slice(3, raw.Length - 6);
                    SkipLeadingNewline(ref inner);
                    return Encoding.UTF8.GetString(inner);
                }
            }
            else if (raw[0] == (byte)'"')
            {
                if (raw.Length >= 2 && raw[^1] == (byte)'"')
                {
                    ReadOnlySpan<byte> inner = raw.Slice(1, raw.Length - 2);
                    return escapeFree ? Encoding.UTF8.GetString(inner) : DecodeBasicBodyTrusted(inner, multiline: false);
                }
            }
            else if (raw[0] == (byte)'\'' && raw.Length >= 2 && raw[^1] == (byte)'\'')
            {
                return Encoding.UTF8.GetString(raw.Slice(1, raw.Length - 2));
            }
        }

        return DecodeString(raw, raw, TomlVersion.Latest);
    }

    /// <summary>Escape-aware decode for parse-validated basic-string bodies.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string DecodeBasicBodyTrusted(ReadOnlySpan<byte> inner, bool multiline)
    {
        // IndexOf is vectorized; escape-free validated bodies need no scan at all.
        int firstBackslash = inner.IndexOf((byte)'\\');
        if (firstBackslash < 0)
        {
            return Encoding.UTF8.GetString(inner);
        }

        return DecodeBasicBodyTrustedSlow(inner, firstBackslash, multiline);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string DecodeBasicBodyTrustedSlow(ReadOnlySpan<byte> inner, int firstBackslash, bool multiline)
    {
        if (TryDecodeBasicTrusted(inner, firstBackslash, multiline, out string decoded))
        {
            return decoded;
        }

        // Unreachable for parse-validated tokens; keep the full validating path so any
        // unforeseen divergence still produces the authoritative error.
        return DecodeBasicBody(
            inner, multiline, inner, TomlVersion.Latest,
            multiline
                ? "Invalid escape or control character in multi-line basic string."
                : "Invalid escape or control character in basic string.");
    }

    /// <summary>Decodes an integer value (dec/hex/oct/bin, underscores, signs). Raw bytes are the value token.</summary>
    public static long DecodeInteger(ReadOnlySpan<byte> raw, ReadOnlySpan<byte> source, int tokenOffset = 0)
    {
        bool negative = false;
        int pos = 0;

        if (raw.Length > 0 && (raw[0] == (byte)'+' || raw[0] == (byte)'-'))
        {
            negative = raw[0] == (byte)'-';
            pos = 1;
        }

        if (pos >= raw.Length)
        {
            throw ThrowHelper.Syntax(TomlErrorCode.InvalidNumber, source, "Integer token has no digits.", tokenOffset: tokenOffset);
        }

        int radix = 10;
        if (raw.Length - pos >= 2 && raw[pos] == (byte)'0')
        {
            byte prefix = raw[pos + 1];
            if (prefix == (byte)'x')
            {
                radix = 16;
                pos += 2;
            }
            else if (prefix == (byte)'o')
            {
                radix = 8;
                pos += 2;
            }
            else if (prefix == (byte)'b')
            {
                radix = 2;
                pos += 2;
            }

            if (radix != 10)
            {
                if (negative || (raw.Length > 0 && raw[0] == (byte)'+'))
                {
                    throw ThrowHelper.Syntax(TomlErrorCode.InvalidNumber, source, "Hex, octal and binary integers cannot be signed.", tokenOffset: tokenOffset);
                }
            }
        }

        if (pos >= raw.Length)
        {
            throw ThrowHelper.Syntax(TomlErrorCode.InvalidNumber, source, "Integer token has no digits.", tokenOffset: tokenOffset);
        }

        ulong limit = negative ? 9223372036854775808UL : 9223372036854775807UL;
        ulong accrued = 0;
        int digitCount = 0;
        int firstDigitIndex = -1;
        bool previousWasDigit = false;

        for (; pos < raw.Length; pos++)
        {
            byte b = raw[pos];

            if (b == (byte)'_')
            {
                // Underscores must be surrounded by digits on both sides.
                if (!previousWasDigit) goto BadUnderscore;
                if (pos + 1 >= raw.Length) goto BadUnderscore;
                if (DigitValue(raw[pos + 1]) is < 0 or >= 16) goto BadUnderscore;
                if (DigitValue(raw[pos + 1]) >= radix) goto BadUnderscore;
                previousWasDigit = false;
                continue;

            BadUnderscore:
                throw ThrowHelper.Syntax(TomlErrorCode.InvalidNumber, source, "Underscore must be surrounded by digits.", tokenOffset: tokenOffset);
            }

            int digit = DigitValue(b);
            if (digit < 0 || digit >= radix)
            {
                throw ThrowHelper.Syntax(TomlErrorCode.InvalidNumber, source, $"Invalid digit 0x{b:X2} in {BaseName(radix)} integer.", tokenOffset: tokenOffset);
            }

            if (digitCount == 0)
            {
                firstDigitIndex = pos;
            }

            if (accrued > (ulong.MaxValue - (ulong)digit) / (ulong)radix)
            {
                // Offset within `source` = token offset (raw is a slice of source); the
                // parser re-bases ByteOffset/Length onto the token, so Line/Column must
                // be computed at the token too (not offset 0 of the whole source).
                throw ThrowHelper.Syntax(TomlErrorCode.NumericOverflow, source, "Integer literal is too large for a signed 64-bit value.", tokenOffset: tokenOffset);
            }

            accrued = accrued * (ulong)radix + (ulong)digit;
            digitCount++;
            previousWasDigit = true;
        }

        if (digitCount == 0 || !previousWasDigit)
        {
            throw ThrowHelper.Syntax(TomlErrorCode.InvalidNumber, source, "Integer token has no digits.", tokenOffset: tokenOffset);
        }

        // Decimal integers may not have leading zeros ("0" alone is fine).
        if (radix == 10 && digitCount > 1 && raw[firstDigitIndex] == (byte)'0')
        {
            throw ThrowHelper.Syntax(TomlErrorCode.InvalidNumber, source, "Decimal integers may not have leading zeros.", tokenOffset: tokenOffset);
        }

        if (accrued > limit)
        {
            throw ThrowHelper.Syntax(TomlErrorCode.NumericOverflow, source, "Integer literal is outside the signed 64-bit range.", tokenOffset: tokenOffset);
        }

        return negative ? unchecked((long)(0UL - accrued)) : unchecked((long)accrued);
    }

    /// <summary>
    /// Exception-free acceptance mirror of <see cref="DecodeInteger"/> for the parser's
    /// per-element fast path (array/table values are dominated by integers). Returns true
    /// exactly when <see cref="DecodeInteger"/> would accept the token. Any rejection falls
    /// back to the authoritative validating path, so the thrown error keeps its exact code,
    /// message and offset — this method only decides accept/reject.
    /// </summary>
    /// <remarks>
    /// Lockstep contract: any acceptance rule change in <see cref="DecodeInteger"/> must be
    /// mirrored here (pinned by the number rejection cases in ParseTests /
    /// LexerScanRegressionTests and the official-suite run via ./test-official.sh).
    /// </remarks>
    public static bool ValidateIntegerNoAlloc(ReadOnlySpan<byte> raw)
    {
        int pos = 0;
        bool negative = false;

        if (raw.Length > 0 && (raw[0] == (byte)'+' || raw[0] == (byte)'-'))
        {
            negative = raw[0] == (byte)'-';
            pos = 1;
        }

        int radix = 10;
        if (raw.Length - pos >= 2 && raw[pos] == (byte)'0')
        {
            byte prefix = raw[pos + 1];
            if (prefix == (byte)'x')
            {
                radix = 16;
                pos += 2;
            }
            else if (prefix == (byte)'o')
            {
                radix = 8;
                pos += 2;
            }
            else if (prefix == (byte)'b')
            {
                radix = 2;
                pos += 2;
            }

            // Hex/octal/binary cannot be signed: pos != 2 means a sign was consumed.
            if (radix != 10 && pos != 2)
            {
                return false;
            }
        }

        if (pos >= raw.Length)
        {
            return false;
        }

        ulong limit = negative ? 9223372036854775808UL : 9223372036854775807UL;
        ulong accrued = 0;
        int digitCount = 0;
        int firstDigitIndex = -1;
        bool previousWasDigit = false;

        for (; pos < raw.Length; pos++)
        {
            byte b = raw[pos];

            if (b == (byte)'_')
            {
                // Underscores must be surrounded by digits on both sides.
                if (!previousWasDigit || pos + 1 >= raw.Length)
                {
                    return false;
                }

                int next = DigitValue(raw[pos + 1]);
                if (next < 0 || next >= radix)
                {
                    return false;
                }

                previousWasDigit = false;
                continue;
            }

            int digit = DigitValue(b);
            if (digit < 0 || digit >= radix)
            {
                return false;
            }

            if (digitCount == 0)
            {
                firstDigitIndex = pos;
            }

            if (accrued > (ulong.MaxValue - (ulong)digit) / (ulong)radix)
            {
                // Overflow: the fallback path produces the authoritative NumericOverflow.
                return false;
            }

            accrued = accrued * (ulong)radix + (ulong)digit;
            digitCount++;
            previousWasDigit = true;
        }

        if (digitCount == 0 || !previousWasDigit)
        {
            return false;
        }

        // Decimal integers may not have leading zeros ("0" alone is fine).
        if (radix == 10 && digitCount > 1 && raw[firstDigitIndex] == (byte)'0')
        {
            return false;
        }

        return accrued <= limit;
    }

    /// <summary>Decodes a float value. Rejects NaN/Inf overflow per spec; returns double.NaN/Infinity for inf/nan tokens.</summary>
    public static double DecodeFloat(ReadOnlySpan<byte> raw, ReadOnlySpan<byte> source)
        => DecodeFloatCore(raw, source, tokenOffset: 0);

    private static double DecodeFloatCore(ReadOnlySpan<byte> raw, ReadOnlySpan<byte> source, int tokenOffset)
    {
        if (raw.IsEmpty)
        {
            throw ThrowHelper.Syntax(TomlErrorCode.InvalidNumber, source, "Empty float token.");
        }

        // Special values are exact tokens, lowercase only (TOML 1.1).
        if (raw.SequenceEqual("inf"u8) || raw.SequenceEqual("+inf"u8))
        {
            return double.PositiveInfinity;
        }
        if (raw.SequenceEqual("-inf"u8))
        {
            return double.NegativeInfinity;
        }
        if (raw.SequenceEqual("nan"u8) || raw.SequenceEqual("+nan"u8) || raw.SequenceEqual("-nan"u8))
        {
            return double.NaN;
        }

        if (!TryNormalizeFloat(raw, out string normalized))
        {
            throw ThrowHelper.Syntax(TomlErrorCode.InvalidNumber, source, "Malformed float literal.");
        }

        if (!double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
        {
            throw ThrowHelper.Syntax(TomlErrorCode.InvalidNumber, source, "Malformed float literal.");
        }

        if (double.IsInfinity(value))
        {
            // Token-offset basis so later lines report their real location (parser
            // re-bases byte offsets onto the token span).
            throw ThrowHelper.Syntax(TomlErrorCode.NumericOverflow, source, "Float value overflows a 64-bit floating point number.", tokenOffset);
        }

        return value;
    }

    /// <summary>Decodes a boolean ("true"/"false").</summary>
    public static bool DecodeBoolean(ReadOnlySpan<byte> raw, ReadOnlySpan<byte> source)
    {
        if (raw.SequenceEqual("true"u8))
        {
            return true;
        }
        if (raw.SequenceEqual("false"u8))
        {
            return false;
        }
        throw ThrowHelper.Syntax(TomlErrorCode.InvalidToken, source, "Boolean must be 'true' or 'false'.");
    }

    /// <summary>Decodes any of the four date-time kinds based on the node kind.</summary>
    public static object DecodeDateTime(ReadOnlySpan<byte> raw, ReadOnlySpan<byte> source, TomlKind kind, TomlVersion version = TomlVersion.Latest)
    {
        // Date/time tokens are tiny (<= 35 bytes for the longest valid offset
        // date-time), so decode into a stack char buffer instead of allocating a
        // string per token. Longer (invalid) tokens fall back to a heap buffer.
        char[]? heap = null;
        Span<char> buf = raw.Length <= 32
            ? stackalloc char[32]
            : (heap = new char[Encoding.UTF8.GetCharCount(raw)]);
        int written = Encoding.UTF8.GetChars(raw, buf);
        ReadOnlySpan<char> span = buf.Slice(0, written);
        int pos = 0;

        TomlLocalDate date = default;
        TomlLocalTime time = default;
        bool hasDate = false;

        if (kind is TomlKind.LocalDate or TomlKind.LocalDateTime or TomlKind.OffsetDateTime)
        {
            if (!TomlLocalDate.TryParseCore(span, out date, out int consumed))
            {
                throw ThrowHelper.Syntax(TomlErrorCode.InvalidDateTime, source, "Invalid date.");
            }
            pos = consumed;
            hasDate = true;
        }

        if (kind is TomlKind.LocalTime or TomlKind.LocalDateTime or TomlKind.OffsetDateTime)
        {
            if (hasDate)
            {
                if (pos >= span.Length)
                {
                    throw ThrowHelper.Syntax(TomlErrorCode.InvalidDateTime, source, "Missing time after date.");
                }
                char sep = span[pos];
                if (sep != 'T' && sep != 't' && sep != ' ')
                {
                    throw ThrowHelper.Syntax(TomlErrorCode.InvalidDateTime, source, "Date and time must be separated by 'T', 't' or a space.");
                }
                pos++;
            }

            if (!TomlLocalTime.TryParseCore(span.Slice(pos), out time, out int consumed, version))
            {
                throw ThrowHelper.Syntax(TomlErrorCode.InvalidDateTime, source, "Invalid time.");
            }
            pos += consumed;
        }

        if (kind == TomlKind.OffsetDateTime)
        {
            if (pos >= span.Length)
            {
                throw ThrowHelper.Syntax(TomlErrorCode.InvalidDateTime, source, "Missing offset.");
            }

            char c = span[pos];
            if (c == 'Z' || c == 'z')
            {
                pos++;
                if (pos != span.Length)
                {
                    throw ThrowHelper.Syntax(TomlErrorCode.InvalidDateTime, source, "Unexpected trailing characters after 'Z'.");
                }
                return new TomlOffsetDateTime(date, time, 0, isUtc: true);
            }

            if (c != '+' && c != '-')
            {
                throw ThrowHelper.Syntax(TomlErrorCode.InvalidDateTime, source, "Invalid offset.");
            }
            pos++;
            if (pos + 5 > span.Length || span[pos + 2] != ':')
            {
                throw ThrowHelper.Syntax(TomlErrorCode.InvalidDateTime, source, "Offset must be hh:mm.");
            }
            if (!DigitReader.TryReadDigits2(span.Slice(pos, 2), out int oh)
                || !DigitReader.TryReadDigits2(span.Slice(pos + 3, 2), out int om)
                || oh > 23 || om > 59)
            {
                throw ThrowHelper.Syntax(TomlErrorCode.InvalidDateTime, source, "Invalid offset value.");
            }
            pos += 5;
            if (pos != span.Length)
            {
                throw ThrowHelper.Syntax(TomlErrorCode.InvalidDateTime, source, "Unexpected trailing characters after offset.");
            }

            int minutes = oh * 60 + om;
            if (c == '-') minutes = -minutes;
            return new TomlOffsetDateTime(date, time, minutes);
        }

        if (pos != span.Length)
        {
            throw ThrowHelper.Syntax(TomlErrorCode.InvalidDateTime, source, "Unexpected trailing characters in date-time value.");
        }

        return kind switch
        {
            TomlKind.LocalDate => date,
            TomlKind.LocalTime => time,
            TomlKind.LocalDateTime => new TomlLocalDateTime(date, time),
            _ => throw ThrowHelper.Syntax(TomlErrorCode.InvalidDateTime, source, $"Kind {kind} is not a date-time kind."),
        };
    }

    /// <summary>Internal char-level reader shared with the parser for value validation. Returns true when valid.</summary>
    public static bool TryValidateScalar(TomlKind kind, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> source, TomlVersion version = TomlVersion.Latest)
    {
        try
        {
            switch (kind)
            {
                case TomlKind.String:
                    // Parse-time validation must not materialize the decoded string (the parser
                    // discards it). Allocation-free mirror of DecodeString; see the out-error
                    // overload for the rationale.
                    return ValidateStringNoAlloc(raw, version);
                case TomlKind.Integer:
                    DecodeInteger(raw, source);
                    return true;
                case TomlKind.Float:
                    // Allocation-free mirror of DecodeFloat (see the out-error overload);
                    // this overload carries no error detail, so the overflow detail is folded
                    // into a plain false like every other rejection.
                    return ValidateFloatNoAlloc(raw, out _);
                case TomlKind.Boolean:
                    DecodeBoolean(raw, source);
                    return true;
                case TomlKind.OffsetDateTime:
                case TomlKind.LocalDateTime:
                case TomlKind.LocalDate:
                case TomlKind.LocalTime:
                    DecodeDateTime(raw, source, kind, version);
                    return true;
                case TomlKind.Array:
                case TomlKind.InlineTable:
                    return raw.Length > 0;
                default:
                    return false;
            }
        }
        catch (TomlException)
        {
            return false;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Validation variant that preserves the original error of the failed decode,
    /// so a <c>NumericOverflow</c> is not downgraded to a generic invalid-number error.
    /// </summary>
    public static bool TryValidateScalar(TomlKind kind, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> source, out TomlSyntaxException? error, TomlVersion version = TomlVersion.Latest)
        => TryValidateScalar(kind, raw, source, out error, version, tokenOffset: 0);

    /// <summary>Token-offset variant: raw is a slice of source starting at tokenOffset, so overflow errors map to the token's line.</summary>
    public static bool TryValidateScalar(TomlKind kind, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> source, out TomlSyntaxException? error, TomlVersion version, int tokenOffset)
    {
        try
        {
            error = null;
            switch (kind)
            {
                case TomlKind.String:
                    // Parse-time validation must not materialize the decoded string (the parser
                    // discards it). The lexer has already verified termination and per-byte
                    // syntax; this re-checks the decoder's acceptance rules over the raw bytes
                    // without allocating (mirror of DecodeString/TryDecodeBasic/IsValidLiteralBody).
                    return ValidateStringNoAlloc(raw, version);
                case TomlKind.Integer:
                    DecodeInteger(raw, source, tokenOffset);
                    return true;
                case TomlKind.Float:
                    // Validation must not build the normalized string (StringBuilder -> string
                    // on every float). Mirror of DecodeFloat/TryNormalizeFloat over raw bytes:
                    // shape check + underscore stripping into a stack buffer + double.TryParse.
                    // A value that parses but overflows must surface the authoritative
                    // NumericOverflow error exactly as DecodeFloat would. raw is a slice
                    // of source starting at tokenOffset, so line/column are computed there.
                    if (!ValidateFloatNoAlloc(raw, out bool floatOverflow))
                    {
                        if (floatOverflow)
                        {
                            var (line, column) = TomlSourceMath.ComputeLineColumn(source, tokenOffset);
                            error = new TomlSyntaxException(
                                TomlErrorCode.NumericOverflow, 0, 0, line, column,
                                "Float value overflows a 64-bit floating point number.");
                        }
                        return false;
                    }
                    return true;
                case TomlKind.Boolean:
                    DecodeBoolean(raw, source);
                    return true;
                case TomlKind.OffsetDateTime:
                case TomlKind.LocalDateTime:
                case TomlKind.LocalDate:
                case TomlKind.LocalTime:
                    DecodeDateTime(raw, source, kind, version);
                    return true;
                case TomlKind.Array:
                case TomlKind.InlineTable:
                    return raw.Length > 0;
                default:
                    return false;
            }
        }
        catch (TomlSyntaxException ex)
        {
            error = ex;
            return false;
        }
        catch (TomlException)
        {
            error = null;
            return false;
        }
        catch (FormatException)
        {
            error = null;
            return false;
        }
    }

    // ------------------------------------------------------------------
    // String helpers
    // ------------------------------------------------------------------

    /// <summary>
    /// Allocation-free mirror of <see cref="DecodeString"/> used by parse-time validation.
    /// Acceptance must stay in lockstep with DecodeString/TryDecodeBasic/IsValidLiteralBody:
    /// any rule added there must be mirrored here (enforced by the lockstep acceptance
    /// cases in LexerScanRegressionTests and the official-suite run via ./test-official.sh).
    /// </summary>
    private static bool ValidateStringNoAlloc(ReadOnlySpan<byte> raw, TomlVersion version)
    {
        if (raw.IsEmpty)
        {
            return false;
        }

        if (raw.Length >= 6 && raw[0] == (byte)'"' && raw[1] == (byte)'"' && raw[2] == (byte)'"')
        {
            if (!(raw[^1] == (byte)'"' && raw[^2] == (byte)'"' && raw[^3] == (byte)'"'))
            {
                return false;
            }
            ReadOnlySpan<byte> inner = raw.Slice(3, raw.Length - 6);
            SkipLeadingNewline(ref inner);
            return ValidateBasicBodyNoAlloc(inner, multiline: true, version);
        }

        if (raw.Length >= 6 && raw[0] == (byte)'\'' && raw[1] == (byte)'\'' && raw[2] == (byte)'\'')
        {
            if (!(raw[^1] == (byte)'\'' && raw[^2] == (byte)'\'' && raw[^3] == (byte)'\''))
            {
                return false;
            }
            ReadOnlySpan<byte> inner = raw.Slice(3, raw.Length - 6);
            SkipLeadingNewline(ref inner);
            return IsValidLiteralBody(inner, multiline: true);
        }

        if (raw[0] == (byte)'"')
        {
            if (raw.Length < 2 || raw[^1] != (byte)'"')
            {
                return false;
            }
            ReadOnlySpan<byte> inner = raw.Slice(1, raw.Length - 2);
            return ValidateBasicBodyNoAlloc(inner, multiline: false, version);
        }

        if (raw[0] == (byte)'\'')
        {
            if (raw.Length < 2 || raw[^1] != (byte)'\'')
            {
                return false;
            }
            ReadOnlySpan<byte> inner = raw.Slice(1, raw.Length - 2);
            return IsValidLiteralBody(inner, multiline: false);
        }

        return false;
    }

    /// <summary>Allocation-free mirror of <see cref="TryDecodeBasic"/>: same accept/reject decisions, no output buffer.</summary>
    private static bool ValidateBasicBodyNoAlloc(ReadOnlySpan<byte> inner, bool multiline, TomlVersion version)
    {
        for (int i = 0; i < inner.Length; i++)
        {
            byte b = inner[i];

            if (b == (byte)'\\')
            {
                if (multiline)
                {
                    int j = i + 1;
                    while (j < inner.Length && (inner[j] == (byte)' ' || inner[j] == (byte)'\t')) j++;
                    if (j < inner.Length && inner[j] == (byte)'\n')
                    {
                        i = j;
                        while (i + 1 < inner.Length && IsTrimmedWhitespace(inner[i + 1])) i++;
                        continue;
                    }
                    if (j + 1 < inner.Length && inner[j] == (byte)'\r' && inner[j + 1] == (byte)'\n')
                    {
                        i = j + 1;
                        while (i + 1 < inner.Length && IsTrimmedWhitespace(inner[i + 1])) i++;
                        continue;
                    }
                }

                i++;
                if (i >= inner.Length)
                {
                    return false;
                }

                byte esc = inner[i];
                switch (esc)
                {
                    case (byte)'b':
                    case (byte)'t':
                    case (byte)'n':
                    case (byte)'f':
                    case (byte)'r':
                    case (byte)'"':
                    case (byte)'\\':
                        break;
                    case (byte)'e':
                        if (version < TomlVersion.V1_1) return false;
                        break;
                    case (byte)'x':
                        if (version < TomlVersion.V1_1) return false;
                        if (i + 2 >= inner.Length) return false;
                        if (!TryParseHex(inner.Slice(i + 1, 2), out int cpX)) return false;
                        if (!IsValidCodePoint(cpX)) return false;
                        i += 2;
                        break;
                    case (byte)'u':
                        if (i + 4 >= inner.Length) return false;
                        if (!TryParseHex(inner.Slice(i + 1, 4), out int cpU)) return false;
                        if (!IsValidCodePoint(cpU)) return false;
                        i += 4;
                        break;
                    case (byte)'U':
                        if (i + 8 >= inner.Length) return false;
                        if (!TryParseHex(inner.Slice(i + 1, 8), out int cpU8)) return false;
                        if (!IsValidCodePoint(cpU8)) return false;
                        i += 8;
                        break;
                    default:
                        return false;
                }
                continue;
            }

            if (b == (byte)'"')
            {
                // Unescaped quote. Multi-line bodies may hold one or two consecutive quotes.
                if (!multiline)
                {
                    return false;
                }
                if (i + 2 < inner.Length && inner[i + 1] == (byte)'"' && inner[i + 2] == (byte)'"')
                {
                    return false;
                }
                continue;
            }

            if (b == (byte)'\n')
            {
                if (!multiline) return false;
                continue;
            }

            if (b == (byte)'\r')
            {
                if (!multiline) return false;
                if (i + 1 >= inner.Length || inner[i + 1] != (byte)'\n') return false;
                i++;
                continue;
            }

            if (b < 0x20 && b != (byte)'\t')
            {
                return false;
            }
            if (b == 0x7F)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Code-point range check shared with <see cref="AppendCodePoint"/> (same accept set).</summary>
    private static bool IsValidCodePoint(int codePoint)
        => codePoint >= 0 && codePoint <= 0x10FFFF && codePoint is not (>= 0xD800 and <= 0xDFFF);

    /// <summary>
    /// Allocation-free mirror of <see cref="DecodeFloat"/> for parse-time validation: same
    /// token acceptance (special values, shape via TryNormalizeFloat rules, overflow) without
    /// the StringBuilder/ToString round-trip. Token length is bounded by MaxTokenLength (256K),
    /// so a stack buffer covers all practical tokens and the heap fallback keeps correctness
    /// for pathological lengths.
    /// </summary>
    private static bool ValidateFloatNoAlloc(ReadOnlySpan<byte> raw, out bool overflow)
    {
        overflow = false;

        if (raw.IsEmpty)
        {
            return false;
        }

        if (raw.SequenceEqual("inf"u8) || raw.SequenceEqual("+inf"u8)
            || raw.SequenceEqual("-inf"u8)
            || raw.SequenceEqual("nan"u8) || raw.SequenceEqual("+nan"u8) || raw.SequenceEqual("-nan"u8))
        {
            return true;
        }

        // Pathological token lengths (MaxTokenLength allows up to 256K) must keep identical
        // acceptance, so they delegate to DecodeFloat itself inside a translation wrapper.
        // This is still strictly better than the pre-change baseline, which took the
        // allocating DecodeFloat path for every float.
        if (raw.Length > 256)
        {
            try
            {
                DecodeFloat(raw, ReadOnlySpan<byte>.Empty);
                return true;
            }
            catch (TomlSyntaxException ex) when (ex.Code == TomlErrorCode.NumericOverflow)
            {
                overflow = true;
                return false;
            }
            catch (TomlException)
            {
                return false;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        // Strip underscores into a parseable buffer while checking the exact
        // TryNormalizeFloat shape (leading zeros, fraction/exponent digit rules).
        Span<char> stackBuffer = stackalloc char[256];
        Span<char> buffer = stackBuffer[..raw.Length];
        int n = 0;
        if (!NormalizeFloatShape(raw, buffer, ref n))
        {
            return false;
        }

        if (!double.TryParse(buffer[..n], NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
        {
            return false;
        }
        if (double.IsInfinity(value))
        {
            overflow = true; // NumericOverflow: same rejection as DecodeFloat
            return false;
        }
        return true;
    }

    /// <summary>
    /// Mirror of <see cref="TryNormalizeFloat"/>+<see cref="ConsumeDigits"/>: writes the
    /// underscore-stripped canonical token into <paramref name="buffer"/> and reports the
    /// written length. Returns false on any shape violation.
    /// </summary>
    private static bool NormalizeFloatShape(ReadOnlySpan<byte> raw, Span<char> buffer, ref int n)
    {
        int pos = 0;

        if (pos < raw.Length && (raw[pos] == (byte)'+' || raw[pos] == (byte)'-'))
        {
            buffer[n++] = (char)raw[pos];
            pos++;
        }

        if (pos >= raw.Length)
        {
            return false;
        }

        if (raw[pos] == (byte)'0')
        {
            buffer[n++] = '0';
            pos++;
            if (pos < raw.Length && raw[pos] >= (byte)'0' && raw[pos] <= (byte)'9')
            {
                return false; // leading zero
            }
        }
        else if (raw[pos] >= (byte)'1' && raw[pos] <= (byte)'9')
        {
            if (!ConsumeDigitsTo(raw, ref pos, buffer, ref n)) return false;
        }
        else
        {
            return false;
        }

        bool hasFraction = false;
        bool hasExponent = false;

        if (pos < raw.Length && raw[pos] == (byte)'.')
        {
            hasFraction = true;
            buffer[n++] = '.';
            pos++;
            if (pos >= raw.Length || raw[pos] < (byte)'0' || raw[pos] > (byte)'9')
            {
                return false; // at least one digit required after '.'
            }
            if (!ConsumeDigitsTo(raw, ref pos, buffer, ref n)) return false;
        }

        if (pos < raw.Length && (raw[pos] == (byte)'e' || raw[pos] == (byte)'E'))
        {
            hasExponent = true;
            buffer[n++] = 'e';
            pos++;
            if (pos < raw.Length && (raw[pos] == (byte)'+' || raw[pos] == (byte)'-'))
            {
                buffer[n++] = (char)raw[pos];
                pos++;
            }
            if (pos >= raw.Length || raw[pos] < (byte)'0' || raw[pos] > (byte)'9')
            {
                return false;
            }
            if (!ConsumeDigitsTo(raw, ref pos, buffer, ref n)) return false;
        }

        if (pos != raw.Length)
        {
            return false;
        }

        return hasFraction || hasExponent; // bare integers are not floats
    }

    /// <summary>Buffer-writing variant of <see cref="ConsumeDigits"/> with identical rules.</summary>
    private static bool ConsumeDigitsTo(ReadOnlySpan<byte> raw, ref int pos, Span<char> buffer, ref int n)
    {
        bool sawDigit = false;

        while (pos < raw.Length)
        {
            byte b = raw[pos];

            if (b >= (byte)'0' && b <= (byte)'9')
            {
                buffer[n++] = (char)b;
                sawDigit = true;
                pos++;
                continue;
            }

            if (b == (byte)'_')
            {
                if (!sawDigit) return false;
                if (pos + 1 >= raw.Length || raw[pos + 1] < (byte)'0' || raw[pos + 1] > (byte)'9')
                {
                    return false;
                }
                pos++;
                sawDigit = false;
                continue;
            }

            break;
        }

        return sawDigit;
    }

    private static void SkipLeadingNewline(ref ReadOnlySpan<byte> inner)
    {
        if (!inner.IsEmpty && inner[0] == (byte)'\n')
        {
            inner = inner.Slice(1);
        }
        else if (inner.Length >= 2 && inner[0] == (byte)'\r' && inner[1] == (byte)'\n')
        {
            inner = inner.Slice(2);
        }
    }

    /// <summary>
    /// Decodes a basic-string body (the caller stripped the quotes and, for multi-line
    /// strings, skipped the leading newline). Bodies without a single backslash decode to
    /// their own bytes: <see cref="TryDecodeBasic"/> copies every non-escape byte verbatim,
    /// so the validated span goes straight to <c>Encoding.UTF8.GetString</c>. Escape-bearing
    /// bodies take a single pass over a scratch buffer (stack-allocated for short bodies,
    /// pooled otherwise): every escape sequence emits at most as many bytes as it consumes,
    /// so a buffer of <c>inner.Length</c> can never overflow, and one
    /// <c>Encoding.UTF8.GetString</c> over the written slice finishes the decode.
    /// </summary>
    /// <remarks>
    /// This entry point also runs outside the parser (key materialization re-decodes raw
    /// node bytes), where the input has not necessarily passed parse-time validation, so
    /// the escape-free path re-checks the full acceptance set (control characters,
    /// unescaped quotes, CRLF pairing) via <see cref="ValidateBasicBodyNoAlloc"/> before
    /// decoding. Over backslash-free bodies that validator's accept/reject decisions are
    /// identical to TryDecodeBasic's, which keeps the thrown error byte-identical.
    /// </remarks>
    private static string DecodeBasicBody(ReadOnlySpan<byte> inner, bool multiline, ReadOnlySpan<byte> source, TomlVersion version, string invalidMessage)
    {
        // IndexOf is vectorized; it also makes the "no escapes at all" decision in one pass.
        if (inner.IndexOf((byte)'\\') < 0)
        {
            if (ValidateBasicBodyNoAlloc(inner, multiline, version))
            {
                return Encoding.UTF8.GetString(inner);
            }
            throw ThrowHelper.Syntax(TomlErrorCode.InvalidEscape, source, invalidMessage);
        }

        if (!TryDecodeBasic(inner, multiline, out string decoded, version))
        {
            throw ThrowHelper.Syntax(TomlErrorCode.InvalidEscape, source, invalidMessage);
        }
        return decoded;
    }

    private static bool TryDecodeBasicTrusted(ReadOnlySpan<byte> inner, int firstBackslash, bool multiline, out string decoded)
    {
        decoded = string.Empty;

        byte[]? rented = null;
        Span<byte> buffer = inner.Length <= 512
            ? stackalloc byte[512].Slice(0, inner.Length)
            : rented = ArrayPool<byte>.Shared.Rent(inner.Length);
        try
        {
            int written = firstBackslash;
            if (firstBackslash > 0)
            {
                inner.Slice(0, firstBackslash).CopyTo(buffer);
            }

            int i = firstBackslash;
            const int CopyScalarWindow = 16;

            while (i < inner.Length)
            {
                // Pre-validated input: inner[i] is either '\\' (at firstBackslash or loop-top)
                // or a short run leading into the next '\\'.
                if (inner[i] == (byte)'\\')
                {
                    if (multiline)
                    {
                        int j = i + 1;
                        while (j < inner.Length && (inner[j] == (byte)' ' || inner[j] == (byte)'\t')) j++;
                        if (j < inner.Length && inner[j] == (byte)'\n')
                        {
                            i = j + 1;
                            while (i < inner.Length && IsTrimmedWhitespace(inner[i])) i++;
                            goto CopyOrdinaryRun;
                        }
                        if (j + 1 < inner.Length && inner[j] == (byte)'\r' && inner[j + 1] == (byte)'\n')
                        {
                            i = j + 2;
                            while (i < inner.Length && IsTrimmedWhitespace(inner[i])) i++;
                            goto CopyOrdinaryRun;
                        }
                    }

                    i++;
                    if (i >= inner.Length)
                    {
                        return false;
                    }

                    byte esc = inner[i++];
                    switch (esc)
                    {
                        case (byte)'b': buffer[written++] = 0x08; break;
                        case (byte)'t': buffer[written++] = 0x09; break;
                        case (byte)'n': buffer[written++] = 0x0A; break;
                        case (byte)'f': buffer[written++] = 0x0C; break;
                        case (byte)'r': buffer[written++] = 0x0D; break;
                        case (byte)'"': buffer[written++] = (byte)'"'; break;
                        case (byte)'\\': buffer[written++] = (byte)'\\'; break;
                        case (byte)'e': buffer[written++] = 0x1B; break;
                        case (byte)'x':
                            if (i + 1 >= inner.Length) return false;
                            if (!TryParseHex(inner.Slice(i, 2), out int cpX)) return false;
                            if (!AppendCodePoint(buffer, ref written, cpX)) return false;
                            i += 2;
                            break;
                        case (byte)'u':
                            if (i + 3 >= inner.Length) return false;
                            if (!TryParseHex(inner.Slice(i, 4), out int cpU)) return false;
                            if (!AppendCodePoint(buffer, ref written, cpU)) return false;
                            i += 4;
                            break;
                        case (byte)'U':
                            if (i + 7 >= inner.Length) return false;
                            if (!TryParseHex(inner.Slice(i, 8), out int cpU8)) return false;
                            if (!AppendCodePoint(buffer, ref written, cpU8)) return false;
                            i += 8;
                            break;
                        default:
                            return false;
                    }
                }

            CopyOrdinaryRun:
                int copied = 0;
                while (i < inner.Length && copied < CopyScalarWindow)
                {
                    byte b = inner[i];
                    if (b == (byte)'\\')
                    {
                        break;
                    }
                    buffer[written++] = b;
                    i++;
                    copied++;
                }

                if (i < inner.Length && copied == CopyScalarWindow)
                {
                    int nextBackslash = inner.Slice(i).IndexOf((byte)'\\');
                    if (nextBackslash < 0)
                    {
                        int tail = inner.Length - i;
                        inner.Slice(i, tail).CopyTo(buffer.Slice(written));
                        written += tail;
                        break;
                    }
                    if (nextBackslash > 0)
                    {
                        inner.Slice(i, nextBackslash).CopyTo(buffer.Slice(written));
                        written += nextBackslash;
                        i += nextBackslash;
                    }
                }
            }

            decoded = Encoding.UTF8.GetString(buffer.Slice(0, written));
            return true;
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    private static bool TryDecodeBasic(ReadOnlySpan<byte> inner, bool multiline, out string decoded, TomlVersion version = TomlVersion.Latest)
    {
        decoded = string.Empty;

        // Every escape emits at most as many UTF-8 bytes as its source consumes
        // (\t: 2→1, \xHH: 4→≤2, \uHHHH: 6→≤3, \UHHHHHHHH: 10→≤4, line-ending
        // backslash: ≥2→0; verbatim bytes are 1→1), so a scratch buffer of
        // inner.Length can never overflow and one pass suffices.
        byte[]? rented = null;
        Span<byte> buffer = inner.Length <= 512
            ? stackalloc byte[512].Slice(0, inner.Length)
            : rented = ArrayPool<byte>.Shared.Rent(inner.Length);
        try
        {
            int written = 0;

            for (int i = 0; i < inner.Length; i++)
            {
                byte b = inner[i];

                if (b == (byte)'\\')
                {
                    // Line-ending backslash (multi-line only): trim whitespace through the newline.
                    if (multiline)
                    {
                        int j = i + 1;
                        while (j < inner.Length && (inner[j] == (byte)' ' || inner[j] == (byte)'\t')) j++;
                        if (j < inner.Length && inner[j] == (byte)'\n')
                        {
                            i = j;
                            while (i + 1 < inner.Length && IsTrimmedWhitespace(inner[i + 1])) i++;
                            continue;
                        }
                        if (j + 1 < inner.Length && inner[j] == (byte)'\r' && inner[j + 1] == (byte)'\n')
                        {
                            i = j + 1;
                            while (i + 1 < inner.Length && IsTrimmedWhitespace(inner[i + 1])) i++;
                            continue;
                        }
                    }

                    i++;
                    if (i >= inner.Length)
                    {
                        return false;
                    }

                    byte esc = inner[i];
                    switch (esc)
                    {
                        case (byte)'b': buffer[written++] = 0x08; break;
                        case (byte)'t': buffer[written++] = 0x09; break;
                        case (byte)'n': buffer[written++] = 0x0A; break;
                        case (byte)'f': buffer[written++] = 0x0C; break;
                        case (byte)'r': buffer[written++] = 0x0D; break;
                        case (byte)'"': buffer[written++] = (byte)'"'; break;
                        case (byte)'\\': buffer[written++] = (byte)'\\'; break;
                        case (byte)'e':
                            if (version < TomlVersion.V1_1) return false;
                            buffer[written++] = 0x1B;
                            break;
                        case (byte)'x':
                            if (version < TomlVersion.V1_1) return false;
                            if (i + 2 >= inner.Length) return false;
                            if (!TryParseHex(inner.Slice(i + 1, 2), out int cpX)) return false;
                            if (!AppendCodePoint(buffer, ref written, cpX)) return false;
                            i += 2;
                            break;
                        case (byte)'u':
                            if (i + 4 >= inner.Length) return false;
                            if (!TryParseHex(inner.Slice(i + 1, 4), out int cpU)) return false;
                            if (!AppendCodePoint(buffer, ref written, cpU)) return false;
                            i += 4;
                            break;
                        case (byte)'U':
                            if (i + 8 >= inner.Length) return false;
                            if (!TryParseHex(inner.Slice(i + 1, 8), out int cpU8)) return false;
                            if (!AppendCodePoint(buffer, ref written, cpU8)) return false;
                            i += 8;
                            break;
                        default:
                            return false;
                    }
                    continue;
                }

                if (b == (byte)'"')
                {
                    // Unescaped quote. Multi-line bodies may hold one or two consecutive quotes.
                    if (!multiline)
                    {
                        return false;
                    }
                    if (i + 2 < inner.Length && inner[i + 1] == (byte)'"' && inner[i + 2] == (byte)'"')
                    {
                        return false;
                    }
                    buffer[written++] = b;
                    continue;
                }

                if (b == (byte)'\n')
                {
                    if (!multiline) return false;
                    buffer[written++] = b;
                    continue;
                }

                if (b == (byte)'\r')
                {
                    if (!multiline) return false;
                    if (i + 1 >= inner.Length || inner[i + 1] != (byte)'\n') return false;
                    buffer[written++] = b;
                    buffer[written++] = (byte)'\n';
                    i++;
                    continue;
                }

                if (b < 0x20 && b != (byte)'\t')
                {
                    return false;
                }
                if (b == 0x7F)
                {
                    return false;
                }

                buffer[written++] = b;
            }

            decoded = Encoding.UTF8.GetString(buffer.Slice(0, written));
            return true;
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsTrimmedWhitespace(byte b)
        => b == (byte)' ' || b == (byte)'\t' || b == (byte)'\n' || b == (byte)'\r';

    private static bool IsValidLiteralBody(ReadOnlySpan<byte> inner, bool multiline)
    {
        for (int i = 0; i < inner.Length; i++)
        {
            byte b = inner[i];

            if (b == (byte)'\n')
            {
                if (!multiline) return false;
                continue;
            }

            if (b == (byte)'\r')
            {
                if (!multiline || i + 1 >= inner.Length || inner[i + 1] != (byte)'\n') return false;
                i++;
                continue;
            }

            if (b < 0x20 && b != (byte)'\t')
            {
                return false;
            }
            if (b == 0x7F)
            {
                return false;
            }
        }
        return true;
    }

    // ------------------------------------------------------------------
    // Number helpers
    // ------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int DigitValue(byte b)
    {
        if (b >= (byte)'0' && b <= (byte)'9') return b - '0';
        if (b >= (byte)'a' && b <= (byte)'f') return b - 'a' + 10;
        if (b >= (byte)'A' && b <= (byte)'F') return b - 'A' + 10;
        return -1;
    }

    private static string BaseName(int radix) => radix switch
    {
        16 => "hexadecimal",
        8 => "octal",
        2 => "binary",
        _ => "decimal",
    };

    /// <summary>
    /// Validates float syntax (leading-zero, underscore placement, exponent shape) and
    /// returns the literal with underscores removed, ready for invariant parsing.
    /// </summary>
    private static bool TryNormalizeFloat(ReadOnlySpan<byte> raw, out string normalized)
    {
        normalized = "";
        var builder = new StringBuilder(raw.Length);
        int pos = 0;

        if (pos < raw.Length && (raw[pos] == (byte)'+' || raw[pos] == (byte)'-'))
        {
            builder.Append((char)raw[pos]);
            pos++;
        }

        // Integer part.
        if (pos >= raw.Length)
        {
            return false;
        }

        if (raw[pos] == (byte)'0')
        {
            builder.Append('0');
            pos++;
            if (pos < raw.Length && raw[pos] >= (byte)'0' && raw[pos] <= (byte)'9')
            {
                return false; // leading zero
            }
        }
        else if (raw[pos] >= (byte)'1' && raw[pos] <= (byte)'9')
        {
            if (!ConsumeDigits(raw, ref pos, builder)) return false;
        }
        else
        {
            return false;
        }

        bool hasFraction = false;
        bool hasExponent = false;

        if (pos < raw.Length && raw[pos] == (byte)'.')
        {
            hasFraction = true;
            builder.Append('.');
            pos++;
            if (pos >= raw.Length || raw[pos] < (byte)'0' || raw[pos] > (byte)'9')
            {
                return false; // at least one digit required after '.'
            }
            if (!ConsumeDigits(raw, ref pos, builder)) return false;
        }

        if (pos < raw.Length && (raw[pos] == (byte)'e' || raw[pos] == (byte)'E'))
        {
            hasExponent = true;
            builder.Append('e');
            pos++;
            if (pos < raw.Length && (raw[pos] == (byte)'+' || raw[pos] == (byte)'-'))
            {
                builder.Append((char)raw[pos]);
                pos++;
            }
            if (pos >= raw.Length || raw[pos] < (byte)'0' || raw[pos] > (byte)'9')
            {
                return false;
            }
            if (!ConsumeDigits(raw, ref pos, builder)) return false;
        }

        if (pos != raw.Length)
        {
            return false;
        }

        if (!hasFraction && !hasExponent)
        {
            return false; // would be an integer token, not a float
        }

        normalized = builder.ToString();
        return true;
    }

    /// <summary>Consumes <c>digit (('_'? digit)*)</c> and appends digits to the builder.</summary>
    private static bool ConsumeDigits(ReadOnlySpan<byte> raw, ref int pos, StringBuilder builder)
    {
        bool sawDigit = false;

        while (pos < raw.Length)
        {
            byte b = raw[pos];

            if (b >= (byte)'0' && b <= (byte)'9')
            {
                builder.Append((char)b);
                sawDigit = true;
                pos++;
                continue;
            }

            if (b == (byte)'_')
            {
                if (!sawDigit) return false;
                if (pos + 1 >= raw.Length || raw[pos + 1] < (byte)'0' || raw[pos + 1] > (byte)'9')
                {
                    return false; // underscore must be followed by a digit
                }
                pos++;
                sawDigit = false; // require another digit right after the underscore
                continue;
            }

            break;
        }

        return sawDigit;
    }

    private static bool TryParseHex(ReadOnlySpan<byte> digits, out int value)
    {
        value = 0;
        if (digits.Length == 0 || digits.Length > 8)
        {
            return false;
        }
        foreach (byte b in digits)
        {
            int d = DigitValue(b);
            if (d < 0 || d > 15)
            {
                return false;
            }
            value = (value << 4) | d;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool AppendCodePoint(Span<byte> buffer, ref int written, int codePoint)
    {
        if (codePoint < 0 || codePoint > 0x10FFFF || (codePoint >= 0xD800 && codePoint <= 0xDFFF))
        {
            return false;
        }
        written += new Rune(codePoint).EncodeToUtf8(buffer.Slice(written));
        return true;
    }
}
