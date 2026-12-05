using System.Text;

namespace Tomlite;

/// <summary>
/// Canonical re-emission of a parsed document: deterministic UTF-8 with LF newlines, one
/// key/value per line, table headers separated by a blank line, comments and original layout
/// discarded. Output conventions are documented in <c>docs/API.md</c>.
/// <para>
/// Design note: the emitter works off the existing node tree and the raw source spans it
/// already owns — it does not re-decode and re-encode scalar values. Scalar lexemes therefore
/// keep their source spelling (<c>1_000</c>, <c>0x1F</c>, literal strings, ...), and container
/// values (arrays / inline tables) are re-flowed onto a single line by a small byte-level
/// normalizer that respects basic/literal/multi-line strings and drops comments. This keeps the
/// emitter independent of the parsing/decoding modules while still guaranteeing parseable output.
/// </para>
/// <para>
/// Target version: <see cref="Emit(TomlDocument, TomlVersion)"/> accepts an older target
/// version (the save path validates the value first). For a TOML 1.0 target the normalizer
/// additionally downgrades the constructs whose lexer gates differ between 1.0 and 1.1 —
/// <c>\xHH</c>/<c>\e</c> escapes in basic strings and quoted keys (re-encoded via the shared
/// escape decoder/encoder), times with omitted seconds (<c>hh:mm</c> becomes <c>hh:mm:00</c>,
/// including the time part of date-times) and trailing commas inside inline tables. It is otherwise
/// byte-level and version-blind: the shared escape decoder lives in Core
/// (<c>TomlStringEscapes</c>), so this module does not depend on Parsing. Conformance of the final output is
/// verified by the save path, not here.
/// </para>
/// <para>
/// Memory model: emission writes UTF-8 bytes directly into one growable buffer (a single
/// final <c>byte[]</c> allocation on <see cref="Emit(TomlDocument, Tomlite.TomlVersion)"/>). Earlier revisions routed every token
/// through <c>StringBuilder</c> strings and re-encoded the whole document with
/// <c>Encoding.UTF8.GetBytes</c>, which allocated ~14x the document size for large inputs.
/// The byte path is semantically identical: the parser has already validated the source as
/// UTF-8, so bytes pass through verbatim and the only transformed bytes are the structural
/// ASCII ones (whitespace collapsing, comment dropping, LF newlines).
/// </para>
/// </summary>
internal static class TomlCanonicalEmitter
{
    /// <summary>
    /// Renders the document in canonical form, conforming to <paramref name="version"/>.
    /// Older targets additionally downgrade the constructs listed in the class remarks.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="version"/> is not a supported <see cref="TomlVersion"/>.</exception>
    /// <exception cref="TomlUnsupportedEditException">The node tree is malformed (missing spans or cycle/limit exceeded).</exception>
    public static byte[] Emit(TomlDocument doc, TomlVersion version)
    {
        ArgumentNullException.ThrowIfNull(doc);
        TomlVersionValidation.EnsureSupported(version, nameof(version));

        var result = doc.ParseResult;
        if (result.NodeCount == 0)
        {
            return Array.Empty<byte>();
        }

        byte[] source = doc.SourceArray;
        var writer = new ByteBufferWriter(source.Length + 64);
        new Emitter(result.Nodes, source, writer, version).Write();

        return writer.ToArray();
    }

    private sealed class Emitter(SegmentedBuffer<NodeEntry> nodes, byte[] source, ByteBufferWriter writer, TomlVersion version)
        : TomlStatementEmitter(nodes, TomlWriteMode.Canonical)
    {
        private byte[] _prefix = new byte[64];
        private int _prefixLength;

        public void Write() => EmitDocument();

        protected override void EmitHeader(in NodeEntry node, int depth)
        {
            if (writer.Length > 0)
            {
                writer.WriteByte((byte)'\n');
            }

            bool isArray = (node.Flags & TomlNodeFlags.ArrayElement) != 0;
            writer.WriteBytes(isArray ? "[["u8 : "["u8);
            NormalizeInto(writer, source, node.KeyStart, node.KeyLength, version);
            writer.WriteBytes(isArray ? "]]\n"u8 : "]\n"u8);
        }

        protected override void EmitAssignment(in NodeEntry node, int depth)
        {
            if (node.ValueLength <= 0)
            {
                throw new TomlUnsupportedEditException(
                    $"Canonical emission encountered a key/value node without a value span (kind {node.Kind}).");
            }

            if (_prefixLength > 0)
            {
                writer.WriteBytes(_prefix.AsSpan(0, _prefixLength));
                writer.WriteByte((byte)'.');
            }
            NormalizeInto(writer, source, node.KeyStart, node.KeyLength, version);
            writer.WriteBytes(" = "u8);
            NormalizeInto(writer, source, node.ValueStart, node.ValueLength, version);
            writer.WriteByte((byte)'\n');
        }

        protected override int PushDottedKey(in NodeEntry node)
        {
            // Retain the enclosing prefix and rewind to it when this branch ends.
            int mark = _prefixLength;
            EnsurePrefixCapacity(ref _prefix, _prefixLength + 1 + NormalizedKeyBound(node.KeyLength, version));
            if (_prefixLength > 0)
            {
                _prefix[_prefixLength++] = (byte)'.';
            }
            _prefixLength += NormalizeToBuffer(source.AsSpan(node.KeyStart, node.KeyLength), _prefix.AsSpan(_prefixLength), version);
            return mark;
        }

        protected override void PopDottedKey(int mark) => _prefixLength = mark;
    }

    /// <summary>
    /// Upper bound for the normalized form of a token of <paramref name="length"/> input bytes.
    /// For <see cref="TomlVersion.Latest"/> normalization never grows a token (each output byte
    /// maps to at least one consumed input byte). An older target re-encodes 1.1-only escapes,
    /// which CAN grow: the worst case is <c>\e</c> (2 input bytes → <c>\u001b</c>, 6 output
    /// bytes), so the bound is 3x.
    /// </summary>
    private static int NormalizedKeyBound(int length, TomlVersion version)
        => version < TomlVersion.V1_1 ? length * 3 : length;

    /// <summary>
    /// Normalizes a raw token span (whitespace collapsing, comment dropping) straight into the
    /// output <paramref name="builder"/> — no intermediate byte[] is materialized. The span is
    /// acquired via <see cref="ByteBufferWriter.GetSpan"/> (large enough per
    /// <see cref="NormalizedKeyBound"/>) and committed with <see cref="ByteBufferWriter.Advance"/>
    /// after <see cref="NormalizeToBuffer"/> reports the written length.
    /// </summary>
    private static void NormalizeInto(ByteBufferWriter builder, ReadOnlySpan<byte> source, int start, int length, TomlVersion version)
    {
        if (length <= 0) return;

        Span<byte> target = builder.GetSpan(NormalizedKeyBound(length, version));
        int written = NormalizeToBuffer(source.Slice(start, length), target, version);
        builder.Advance(written);
    }

    /// <summary>
    /// Span-target variant of the normalizer used by <see cref="NormalizeInto"/>: writes the
    /// normalized token into <paramref name="target"/> (guaranteed large enough by the caller)
    /// and returns the written length.
    /// </summary>
    private static int NormalizeToBuffer(ReadOnlySpan<byte> span, Span<byte> target, TomlVersion version)
    {
        bool downgrade = version < TomlVersion.V1_1;
        int outPos = 0;
        bool pendingSpace = false;
        // Downgrade-only state: a ',' inside '{...}' is held back until the next token shows
        // whether it was a trailing comma (dropped for 1.0) or a separator (emitted).
        bool pendingComma = false;
        int inlineTableDepth = 0;

        int i = 0;
        while (i < span.Length)
        {
            byte b = span[i];

            if (b == (byte)'#')
            {
                // Comment: skip to end of line (the newline itself becomes pending whitespace).
                while (i < span.Length && span[i] != (byte)'\n' && span[i] != (byte)'\r') i++;
                pendingSpace = true;
                continue;
            }

            if (IsWhitespace(b))
            {
                pendingSpace = true;
                i++;
                continue;
            }

            if (b == (byte)'"' || b == (byte)'\'')
            {
                if (downgrade && pendingComma)
                {
                    // A string token can never be the closing '}' that would drop the comma.
                    target[outPos++] = (byte)',';
                    pendingComma = false;
                }
                if (pendingSpace && outPos > 0 && NeedsSpaceBeforeByte(target, outPos, b)) target[outPos++] = (byte)' ';
                pendingSpace = false;
                int end = TomlSourceMath.SkipStringLiteral(span, i);
                if (downgrade && b == (byte)'"' && BasicStringHas11OnlyEscapes(span.Slice(i, end - i)))
                {
                    outPos += WriteDowngradedBasicString(span.Slice(i, end - i), target.Slice(outPos));
                }
                else
                {
                    span.Slice(i, end - i).CopyTo(target.Slice(outPos));
                    outPos += end - i;
                }
                i = end;
                continue;
            }

            if (downgrade)
            {
                if (pendingComma)
                {
                    pendingComma = false;
                    if (b == (byte)'}' && inlineTableDepth > 0)
                    {
                        // Trailing comma inside an inline table: legal in 1.1, forbidden in 1.0.
                        // Drop the comma and emit the closing brace here (one depth level only).
                        inlineTableDepth--;
                        target[outPos++] = (byte)'}';
                        i++;
                        continue;
                    }
                    target[outPos++] = (byte)',';
                }

                if (IsShortTimeStart(span, i, outPos, pendingSpace, target))
                {
                    if (pendingSpace && outPos > 0 && NeedsSpaceBeforeByte(target, outPos, b)) target[outPos++] = (byte)' ';
                    // 1.1 allows omitting seconds (hh:mm, also in date-times); 1.0 requires hh:mm:ss.
                    span.Slice(i, 5).CopyTo(target.Slice(outPos));
                    outPos += 5;
                    target[outPos++] = (byte)':';
                    target[outPos++] = (byte)'0';
                    target[outPos++] = (byte)'0';
                    i += 5;
                    pendingSpace = false;
                    continue;
                }

                if (b == (byte)',' && inlineTableDepth > 0)
                {
                    // Hold the comma: whether it survives depends on the NEXT token
                    // ('}' makes it a trailing comma, which a 1.0 target forbids).
                    pendingComma = true;
                    i++;
                    continue;
                }

                if (b == (byte)'{')
                {
                    inlineTableDepth++;
                }
                else if (b == (byte)'}')
                {
                    if (inlineTableDepth > 0) inlineTableDepth--;
                }
            }

            if (pendingSpace && outPos > 0 && NeedsSpaceBeforeByte(target, outPos, b)) target[outPos++] = (byte)' ';
            pendingSpace = false;
            target[outPos++] = b;
            i++;
        }

        return outPos;
    }

    /// <summary>
    /// Detects a basic string token that uses escapes introduced by TOML 1.1 (<c>\xHH</c>,
    /// <c>\e</c>) and therefore needs re-encoding for a 1.0 target. Escape-aware: a literal
    /// <c>x</c> or <c>e</c> after an escaped backslash (<c>\\x</c>) does not match.
    /// </summary>
    private static bool BasicStringHas11OnlyEscapes(ReadOnlySpan<byte> token)
    {
        for (int i = 0; i < token.Length; i++)
        {
            if (token[i] != (byte)'\\')
            {
                continue;
            }
            if (i + 1 >= token.Length)
            {
                return false; // the parser never produces a trailing lone backslash
            }
            byte esc = token[i + 1];
            if (esc == (byte)'x' || esc == (byte)'e')
            {
                return true;
            }
            i++; // skip the escaped byte: '\x' etc. must follow a REAL escape introducer
        }
        return false;
    }

    /// <summary>
    /// Re-encodes a basic string token (single-line or multi-line, quotes included) that uses
    /// 1.1-only escapes into a 1.0-legal single-line basic string: the inner content is decoded
    /// with the shared escape decoder (Latest accepts every escape the parser can produce) and
    /// re-encoded with the shared encoder, whose rules (<c>\b\t\n\f\r\"\\</c> + <c>\uXXXX</c>,
    /// Unicode as UTF-8) are exactly the 1.0 escape set. A multi-line token collapses to one
    /// line, which canonical output requires anyway. Returns the written byte count; the caller
    /// sizes the target at 3x the token length, the worst-case growth (<c>\e</c> → <c>\u001b</c>).
    /// </summary>
    private static int WriteDowngradedBasicString(ReadOnlySpan<byte> token, Span<byte> target)
    {
        bool multiLine = token.Length >= 6 && token[1] == (byte)'"' && token[2] == (byte)'"';
        int quoteRun = multiLine ? 3 : 1;
        ReadOnlySpan<byte> inner = token.Slice(quoteRun, token.Length - quoteRun * 2);

        if (multiLine && !inner.IsEmpty)
        {
            // The lexer's multiline rule trims exactly one newline right after the opener;
            // the raw token still contains it, so strip it here to keep the decoded value exact.
            if (inner[0] == (byte)'\n')
            {
                inner = inner.Slice(1);
            }
            else if (inner.Length >= 2 && inner[0] == (byte)'\r' && inner[1] == (byte)'\n')
            {
                inner = inner.Slice(2);
            }
        }

        byte[] decoded = TomlStringEscapes.DecodeBasicStringEscapes(inner, TomlVersion.Latest);
        string text = Encoding.UTF8.GetString(decoded);
        string escaped = TomlValueEncoder.EscapeBasicString(text);

        int pos = 0;
        target[pos++] = (byte)'"';
        pos += Encoding.UTF8.GetBytes(escaped, target.Slice(pos));
        target[pos++] = (byte)'"';
        return pos;
    }

    /// <summary>
    /// Detects <c>hh:mm</c> at <paramref name="i"/>: a short time (seconds omitted) that a 1.0
    /// target must write as <c>hh:mm:00</c>. A colon only appears inside time lexemes outside
    /// strings, so the 2+2 digit shape is a time; the guard excludes the time part of a FULL
    /// time (followed by ':') and offset lexemes (<c>+hh:mm</c> / <c>-hh:mm</c>, where the run
    /// is preceded by the sign) and any position glued to a preceding digit. The source was
    /// validated by the parser, so hour/minute ranges need no re-checking here.
    /// </summary>
    private static bool IsShortTimeStart(ReadOnlySpan<byte> span, int i, int outPos, bool pendingSpace, ReadOnlySpan<byte> outputSoFar)
    {
        if (i + 5 > span.Length)
        {
            return false;
        }
        if (!IsDigit(span[i]) || !IsDigit(span[i + 1]) || span[i + 2] != (byte)':'
            || !IsDigit(span[i + 3]) || !IsDigit(span[i + 4]))
        {
            return false;
        }
        if (i + 5 < span.Length && span[i + 5] == (byte)':')
        {
            return false; // seconds follow: already a full time
        }
        if (pendingSpace || outPos == 0)
        {
            return true; // token boundary (whitespace, comment, or span start)
        }
        byte prev = outputSoFar[outPos - 1];
        return !(IsDigit(prev) || prev == (byte)':' || prev == (byte)'+' || prev == (byte)'-' || prev == (byte)'.');
    }

    private static bool IsDigit(byte b) => b is >= (byte)'0' and <= (byte)'9';

    private static bool NeedsSpaceBeforeByte(ReadOnlySpan<byte> target, int outPos, byte next)
    {
        byte prev = target[outPos - 1];
        if (prev == (byte)'[' || prev == (byte)'{' || prev == (byte)',' || prev == (byte)'.') return false;
        return next != (byte)']' && next != (byte)'}' && next != (byte)',' && next != (byte)'.';
    }

    private static bool IsWhitespace(byte b) => b == (byte)' ' || b == (byte)'\t' || b == (byte)'\n' || b == (byte)'\r';

    private static void EnsurePrefixCapacity(ref byte[] scratch, int required)
    {
        if (required <= scratch.Length) return;
        int newSize = scratch.Length * 2;
        while (newSize < required) newSize *= 2;
        Array.Resize(ref scratch, newSize);
    }
}
