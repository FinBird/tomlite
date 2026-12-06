using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Net;
using System.Text;

namespace Tomlite;

/// <summary>
/// Deferred path-text carrier for strict read paths (<c>Get&lt;T&gt;</c>): the dotted path
/// string is rendered only when an exception site actually needs it, so successful reads
/// never allocate path text. Materialization reuses the exact builders the eager paths
/// used (<see cref="TomlDocument.BuildPathString"/> / <see cref="TomlNode.PathText"/>),
/// keeping exception messages byte-for-byte identical.
/// </summary>
internal readonly ref struct LazyPathText
{
    private readonly TomlDocument? _document;
    private readonly TomlNode? _node;
    private readonly ReadOnlySpan<string> _steps;
    private readonly int _nodeId;

    /// <summary>No path context (TryGet-style call sites that never materialize).</summary>
    public static LazyPathText None => default;

    private LazyPathText(TomlDocument document, ReadOnlySpan<string> steps)
    {
        _document = document;
        _node = null;
        _steps = steps;
        _nodeId = -1;
    }

    private LazyPathText(TomlDocument document, int nodeId)
    {
        _document = document;
        _node = null;
        _steps = default;
        _nodeId = nodeId;
    }

    internal static LazyPathText FromValue(TomlDocument document, int nodeId) => new(document, nodeId);

    private LazyPathText(TomlNode node)
    {
        _document = null;
        _node = node;
        _steps = default;
        _nodeId = -1;
    }

    /// <summary>Lazy path for a flat step list owned by <paramref name="document"/>.</summary>
    public static LazyPathText FromSteps(TomlDocument document, ReadOnlySpan<string> steps)
        => new(document, steps);

    /// <summary>Lazy path rendered from a node's own navigation path.</summary>
    public static LazyPathText FromNode(TomlNode node)
        => new(node);

    /// <summary>True when a path can be rendered (the caller throws only when this holds).</summary>
    public bool HasText => _document is not null || _node is not null;

    /// <summary>Renders the dotted path text; identical output to the previously eager construction.</summary>
    public string Materialize()
    {
        if (_document is not null)
        {
            return _nodeId >= 0 ? _document.GetValuePath(_nodeId)
                : TomlDocument.BuildPathString(_steps, _steps.Length);
        }
        return _node?.PathText ?? string.Empty;
    }
}

/// <summary>
/// Type-dispatched conversion from a value node (or raw array element span) to BCL types.
/// Native TOML kinds are decoded by <see cref="TomlValueDecoder"/>; extra parsable
/// targets are a fixed static whitelist (IPAddress, Version, Guid, Int128, UInt128,
/// BigInteger, Half, decimal, float) parsed with the invariant culture — arbitrary
/// <see cref="IUtf8SpanParsable{TSelf}"/> types are NOT supported (no reflection, AOT-safe).
/// </summary>
internal static class TomlNodeReader
{
    // ------------------------------------------------------------------
    // Node-based entry points
    // ------------------------------------------------------------------

    public static T Get<T>(TomlDocument document, int nodeId, LazyPathText path)
    {
        var entry = document.GetNode(nodeId);
        ReadOnlySpan<byte> raw = entry.ValueLength > 0
            ? document.Source.Slice(entry.ValueStart, entry.ValueLength)
            : default;
        return GetFromSpanCore<T>(raw, entry.Kind, path, IsParseValidated(document), (entry.Flags & TomlNodeFlags.EscapeFree) != 0);
    }

    public static bool TryGet<T>(TomlDocument document, int nodeId, [MaybeNullWhen(false)] out T value)
    {
        var entry = document.GetNode(nodeId);
        ReadOnlySpan<byte> raw = entry.ValueLength > 0
            ? document.Source.Slice(entry.ValueStart, entry.ValueLength)
            : default;
        return TryGetFromSpanCore(raw, entry.Kind, out value, IsParseValidated(document), (entry.Flags & TomlNodeFlags.EscapeFree) != 0);
    }

    public static bool TryGetFromSpan<T>(ReadOnlySpan<byte> raw, [MaybeNullWhen(false)] out T value)
        => TryGetFromSpanCore(raw, Classify(raw), out value, trusted: false);

    public static T GetFromSpan<T>(ReadOnlySpan<byte> raw, LazyPathText path)
        => GetFromSpanCore<T>(raw, Classify(raw), path, trusted: false);

    /// <summary>
    /// True when <paramref name="document"/>'s current baseline is fully validated, i.e.
    /// safe for trusted (validation-skipping) decode. Every published baseline — the
    /// initial parse and every edit-commit re-parse (<c>CommitNewBaseline</c>) — has been
    /// validated in full by <c>TomlParser.ParseCore</c>, so reads may skip per-access
    /// re-validation regardless of the document version.
    /// </summary>
    private static bool IsParseValidated(TomlDocument document) => document.IsBaselineValidated;

    // ------------------------------------------------------------------
    // Core conversion
    // ------------------------------------------------------------------

    private static T GetFromSpanCore<T>(ReadOnlySpan<byte> raw, TomlKind kind, LazyPathText path, bool trusted, bool escapeFree = false)
    {
        if (!TryConvert(raw, kind, out T? value, path, trusted, escapeFree))
        {
            throw ThrowHelper.TypeMismatch(path.Materialize(), TypeToKind(typeof(T)), kind);
        }
        return value!;
    }

    private static bool TryGetFromSpanCore<T>(ReadOnlySpan<byte> raw, TomlKind kind, [MaybeNullWhen(false)] out T value, bool trusted, bool escapeFree = false)
    {
        try
        {
            if (TryConvert(raw, kind, out value, LazyPathText.None, trusted, escapeFree))
            {
                return true;
            }
        }
        catch (ArgumentException) when (typeof(T) == typeof(DateOnly) || typeof(T) == typeof(TimeOnly)
            || typeof(T) == typeof(DateTime) || typeof(T) == typeof(DateTimeOffset))
        {
            // Some valid TOML dates, times and offsets are outside the BCL ranges.
        }
        value = default;
        return false;
    }

    private static bool TryConvert<T>(ReadOnlySpan<byte> raw, TomlKind kind, [MaybeNullWhen(false)] out T value, LazyPathText path, bool trusted, bool escapeFree = false)
    {
        // Fast dispatch for native types (typeof(T) checks are JIT-eliminated for value types).
        if (typeof(T) == typeof(string))
        {
            if (kind != TomlKind.String)
            {
                value = default;
                return false;
            }
            value = trusted
                ? (T)(object)TomlValueDecoder.DecodeStringTrusted(raw, escapeFree)
                : (T)(object)TomlValueDecoder.DecodeString(raw, SourceFor(raw), TomlVersion.Latest);
            return true;
        }
        if (typeof(T) == typeof(long))
        {
            if (kind != TomlKind.Integer)
            {
                value = default;
                return false;
            }
            value = (T)(object)TomlValueDecoder.DecodeInteger(raw, SourceFor(raw));
            return true;
        }
        if (typeof(T) == typeof(int))
        {
            if (kind != TomlKind.Integer)
            {
                value = default;
                return false;
            }
            long l = TomlValueDecoder.DecodeInteger(raw, SourceFor(raw));
            if (l is < int.MinValue or > int.MaxValue)
            {
                // Strict Get surfaces the overflow as a mismatch annotated like the
                // legacy conversion path did (Data["Reason"] = "IntegerOverflow").
                // TryGet honors its never-throws contract and reports plain failure.
                if (!path.HasText)
                {
                    value = default;
                    return false;
                }
                var overflow = new TomlTypeMismatchException(
                    path.Materialize(), TomlKind.Integer, TomlKind.Integer);
                overflow.Data["Reason"] = "IntegerOverflow";
                overflow.Data["Value"] = l;
                throw overflow;
            }
            value = (T)(object)(int)l;
            return true;
        }
        if (typeof(T) == typeof(double))
        {
            if (kind == TomlKind.Float)
            {
                value = (T)(object)TomlValueDecoder.DecodeFloat(raw, SourceFor(raw));
                return true;
            }
            if (kind == TomlKind.Integer)
            {
                value = (T)(object)(double)TomlValueDecoder.DecodeInteger(raw, SourceFor(raw));
                return true;
            }
            value = default;
            return false;
        }
        if (typeof(T) == typeof(bool))
        {
            if (kind != TomlKind.Boolean)
            {
                value = default;
                return false;
            }
            value = (T)(object)TomlValueDecoder.DecodeBoolean(raw, SourceFor(raw));
            return true;
        }
        if (typeof(T) == typeof(TomlOffsetDateTime))
        {
            if (kind != TomlKind.OffsetDateTime)
            {
                value = default;
                return false;
            }
            value = (T)(object)(TomlOffsetDateTime)TomlValueDecoder.DecodeDateTime(raw, SourceFor(raw), kind);
            return true;
        }
        if (typeof(T) == typeof(TomlLocalDateTime))
        {
            if (kind != TomlKind.LocalDateTime)
            {
                value = default;
                return false;
            }
            value = (T)(object)(TomlLocalDateTime)TomlValueDecoder.DecodeDateTime(raw, SourceFor(raw), kind);
            return true;
        }
        if (typeof(T) == typeof(TomlLocalDate))
        {
            if (kind != TomlKind.LocalDate)
            {
                value = default;
                return false;
            }
            value = (T)(object)(TomlLocalDate)TomlValueDecoder.DecodeDateTime(raw, SourceFor(raw), kind);
            return true;
        }
        if (typeof(T) == typeof(TomlLocalTime))
        {
            if (kind != TomlKind.LocalTime)
            {
                value = default;
                return false;
            }
            value = (T)(object)(TomlLocalTime)TomlValueDecoder.DecodeDateTime(raw, SourceFor(raw), kind);
            return true;
        }
        if (typeof(T) == typeof(DateOnly))
        {
            if (kind != TomlKind.LocalDate)
            {
                value = default;
                return false;
            }
            var ld = (TomlLocalDate)TomlValueDecoder.DecodeDateTime(raw, SourceFor(raw), kind);
            value = (T)(object)ld.ToDateOnly();
            return true;
        }
        if (typeof(T) == typeof(TimeOnly))
        {
            if (kind != TomlKind.LocalTime)
            {
                value = default;
                return false;
            }
            var lt = (TomlLocalTime)TomlValueDecoder.DecodeDateTime(raw, SourceFor(raw), kind);
            value = (T)(object)lt.ToTimeOnly();
            return true;
        }
        if (typeof(T) == typeof(DateTime))
        {
            if (kind != TomlKind.LocalDateTime)
            {
                value = default;
                return false;
            }
            var ldt = (TomlLocalDateTime)TomlValueDecoder.DecodeDateTime(raw, SourceFor(raw), kind);
            value = (T)(object)ldt.ToDateTime();
            return true;
        }
        if (typeof(T) == typeof(DateTimeOffset))
        {
            if (kind != TomlKind.OffsetDateTime)
            {
                value = default;
                return false;
            }
            var odt = (TomlOffsetDateTime)TomlValueDecoder.DecodeDateTime(raw, SourceFor(raw), kind);
            value = (T)(object)odt.ToDateTimeOffset();
            return true;
        }

        // Whitelisted parsable targets (IPAddress, Guid, Version, Int128, ...).
        return TryParseSpanParsable(raw, kind, out value);
    }

    private static bool TryParseSpanParsable<T>(ReadOnlySpan<byte> raw, TomlKind kind, [MaybeNullWhen(false)] out T value)
    {
        // Strings parse directly; integers/floats parse from their decimal token text.
        // All other kinds are rejected (dates have their own strongly typed conversions).
        if (kind is not (TomlKind.String or TomlKind.Integer or TomlKind.Float))
        {
            value = default;
            return false;
        }

        if (typeof(T) == typeof(Guid))
        {
            // Guid is ISpanParsable but not IParsable<string>-friendly with InvariantCulture
            // for all overloads; decode and parse explicitly.
            if (kind != TomlKind.String)
            {
                value = default;
                return false;
            }
            var text = TomlValueDecoder.DecodeString(raw, SourceFor(raw), TomlVersion.Latest);
            bool ok = Guid.TryParse(text, out var g);
            value = ok ? (T)(object)g : default;
            return ok;
        }

        // TOML non-finite float lexemes. BCL float.TryParse accepts "Infinity" but not
        // the spec's 3-letter "inf", so the generic parsable fallback below would reject
        // tokens the parser has already validated (and the writer emits). Exact byte
        // comparison against the same lexeme set TomlValueDecoder.DecodeFloat accepts;
        // scoped to Float-kind tokens so string values keep pure BCL parse semantics.
        if (kind == TomlKind.Float && typeof(T) == typeof(float))
        {
            if (raw.SequenceEqual("inf"u8) || raw.SequenceEqual("+inf"u8))
            {
                value = (T)(object)float.PositiveInfinity;
                return true;
            }
            if (raw.SequenceEqual("-inf"u8))
            {
                value = (T)(object)float.NegativeInfinity;
                return true;
            }
            if (raw.SequenceEqual("nan"u8) || raw.SequenceEqual("+nan"u8) || raw.SequenceEqual("-nan"u8))
            {
                value = (T)(object)float.NaN;
                return true;
            }
        }

        // Half shares the float lexeme contract: BCL Half.TryParse likewise accepts
        // "Infinity" but never the 3-letter spec lexemes, so mirror the float arm above.
        if (kind == TomlKind.Float && typeof(T) == typeof(Half))
        {
            if (raw.SequenceEqual("inf"u8) || raw.SequenceEqual("+inf"u8))
            {
                value = (T)(object)Half.PositiveInfinity;
                return true;
            }
            if (raw.SequenceEqual("-inf"u8))
            {
                value = (T)(object)Half.NegativeInfinity;
                return true;
            }
            if (raw.SequenceEqual("nan"u8) || raw.SequenceEqual("+nan"u8) || raw.SequenceEqual("-nan"u8))
            {
                value = (T)(object)Half.NaN;
                return true;
            }
        }

        // TOML float tokens may carry digit-separating underscores ("1_000.5") that BCL
        // numeric TryParse never accepts, while Get<double> normalizes them away through
        // DecodeFloat — so the float-family channels strip them here to stay consistent.
        // Rare path: tokens without '_' keep the raw-text string parse below unchanged.
        if (kind == TomlKind.Float
            && (typeof(T) == typeof(float) || typeof(T) == typeof(Half))
            && raw.Contains((byte)'_'))
        {
            return TryParseStrippedFloat(raw, out value);
        }

        // All other whitelisted parsable targets (IPAddress, Version, Int128, BigInteger, ...):
        // decode the token once and parse through the cached generic delegate.
        var decoded = DecodeTokenText(raw, kind);
        return TomlParsableCache.TryParse(decoded, out value);
    }

    /// <summary>
    /// Underscore-stripping fallback for Float-kind tokens read as <see cref="float"/> or
    /// <see cref="Half"/>: the separators are removed into a scratch buffer (stack for
    /// practical token lengths, pooled for the MaxTokenLength-bounded pathological tail)
    /// and the stripped text is parsed with the same NumberStyles/invariant semantics as
    /// the string path below. Placement must match the parser's float rule
    /// (<c>ConsumeDigitsTo</c>: a digit on both sides); anything else keeps failing
    /// exactly like the raw-text BCL parse. Float tokens are pure ASCII, so the byte to
    /// char widening is lossless for everything TryParse can accept.
    /// </summary>
    private static bool TryParseStrippedFloat<T>(ReadOnlySpan<byte> raw, [MaybeNullWhen(false)] out T value)
    {
        char[]? rented = null;
        Span<char> buffer = raw.Length <= 256
            ? stackalloc char[256].Slice(0, raw.Length)
            : rented = ArrayPool<char>.Shared.Rent(raw.Length);
        try
        {
            int n = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                byte b = raw[i];
                if (b == (byte)'_')
                {
                    if (i == 0 || i + 1 >= raw.Length
                        || raw[i - 1] < (byte)'0' || raw[i - 1] > (byte)'9'
                        || raw[i + 1] < (byte)'0' || raw[i + 1] > (byte)'9')
                    {
                        value = default;
                        return false;
                    }
                    continue;
                }
                buffer[n++] = (char)b;
            }

            if (typeof(T) == typeof(float))
            {
                if (float.TryParse(buffer[..n], NumberStyles.Float, CultureInfo.InvariantCulture, out float f))
                {
                    value = (T)(object)f;
                    return true;
                }
            }
            else if (Half.TryParse(buffer[..n], NumberStyles.Float, CultureInfo.InvariantCulture, out Half h))
            {
                value = (T)(object)h;
                return true;
            }

            value = default;
            return false;
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    private static string DecodeTokenText(ReadOnlySpan<byte> raw, TomlKind kind)
    {
        if (kind == TomlKind.String)
        {
            return TomlValueDecoder.DecodeString(raw, SourceFor(raw), TomlVersion.Latest);
        }
        // Numeric tokens normalize underscores away so `1_000` parses for the
        // whitelisted parsable targets (matching Get<long>/Get<double> acceptance);
        // radix prefixes (0x/0o/0b) and exponents are already valid token text.
        return kind == TomlKind.Integer
            ? TomlValueDecoder.DecodeInteger(raw, SourceFor(raw)).ToString(CultureInfo.InvariantCulture)
            : Encoding.UTF8.GetString(raw);
    }

    private static TomlKind TypeToKind(Type type)
    {
        if (type == typeof(string)) return TomlKind.String;
        if (type == typeof(long) || type == typeof(int)) return TomlKind.Integer;
        if (type == typeof(double) || type == typeof(float) || type == typeof(Half)) return TomlKind.Float;
        if (type == typeof(bool)) return TomlKind.Boolean;
        if (type == typeof(TomlOffsetDateTime) || type == typeof(DateTimeOffset)) return TomlKind.OffsetDateTime;
        if (type == typeof(TomlLocalDateTime) || type == typeof(DateTime)) return TomlKind.LocalDateTime;
        if (type == typeof(TomlLocalDate) || type == typeof(DateOnly)) return TomlKind.LocalDate;
        if (type == typeof(TomlLocalTime) || type == typeof(TimeOnly)) return TomlKind.LocalTime;
        return TomlKind.String; // parsable targets come from string tokens by default
    }

    private static TomlKind Classify(ReadOnlySpan<byte> raw) => TomlNodeArrays.ClassifyArrayElement(raw);

    // ------------------------------------------------------------------
    // Span helpers
    // ------------------------------------------------------------------

    private static ReadOnlySpan<byte> SourceFor(ReadOnlySpan<byte> raw) => raw;
}

/// <summary>
/// Reflection-free parse dispatch for extra parsable BCL targets (IPAddress, Version,
/// Guid, Int128, ...). Each supported type is one explicit switch arm: no reflection,
/// AOT-safe, trivially extensible.
/// </summary>
internal static class TomlParsableCache
{
    public static bool TryParse<T>(string text, [MaybeNullWhen(false)] out T value)
    {
        // Fast path per concrete type: statically resolved TryParse, no boxing for
        // value types (the cast happens only on success).
        if (typeof(T) == typeof(IPAddress))
        {
            bool ok = IPAddress.TryParse(text, out var r);
            value = ok ? (T)(object)r! : default;
            return ok;
        }
        if (typeof(T) == typeof(Version))
        {
            bool ok = Version.TryParse(text, out var r);
            value = ok ? (T)(object)r! : default;
            return ok;
        }
        if (typeof(T) == typeof(Guid))
        {
            bool ok = Guid.TryParse(text, out var r);
            value = ok ? (T)(object)r : default;
            return ok;
        }
        if (typeof(T) == typeof(Int128))
        {
            bool ok = Int128.TryParse(text, CultureInfo.InvariantCulture, out var r);
            value = ok ? (T)(object)r : default;
            return ok;
        }
        if (typeof(T) == typeof(UInt128))
        {
            bool ok = UInt128.TryParse(text, CultureInfo.InvariantCulture, out var r);
            value = ok ? (T)(object)r : default;
            return ok;
        }
        if (typeof(T) == typeof(BigInteger))
        {
            bool ok = BigInteger.TryParse(text, CultureInfo.InvariantCulture, out var r);
            value = ok ? (T)(object)r : default;
            return ok;
        }
        if (typeof(T) == typeof(Half))
        {
            bool ok = Half.TryParse(text, CultureInfo.InvariantCulture, out var r);
            value = ok ? (T)(object)r : default;
            return ok;
        }
        if (typeof(T) == typeof(decimal))
        {
            bool ok = decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var r);
            value = ok ? (T)(object)r : default;
            return ok;
        }
        if (typeof(T) == typeof(float))
        {
            bool ok = float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var r);
            value = ok ? (T)(object)r : default;
            return ok;
        }
        value = default;
        return false;
    }
}
