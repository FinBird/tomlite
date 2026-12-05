namespace Tomlite;

/// <summary>
/// Indentation character used by <see cref="TomlWriteMode.Format"/> output.
/// </summary>
public enum TomlIndentStyle : byte
{
    /// <summary>Indent with spaces (default).</summary>
    Space = 0,

    /// <summary>Indent with tabs.</summary>
    Tab = 1,
}

/// <summary>
/// Layout options for <see cref="TomlWriteMode.Format"/> output. Values outside their
/// documented ranges are rejected with <see cref="ArgumentOutOfRangeException"/> at
/// emission time. Only meaningful when the save/render mode is <see cref="TomlWriteMode.Format"/>.
/// </summary>
public sealed class TomlFormatOptions
{
    public static TomlFormatOptions Default => new();

    /// <summary>Indentation character. Default <see cref="TomlIndentStyle.Space"/>.</summary>
    public TomlIndentStyle IndentStyle { get; init; } = TomlIndentStyle.Space;

    /// <summary>Indentation width per level (0–8). Default 2. Ignored for <see cref="TomlIndentStyle.Tab"/>.</summary>
    public int IndentSize { get; init; } = 2;

    /// <summary>Indent table/array-of-tables headers by their nesting depth: <c>[a]</c> stays at column 0, <c>[a.b]</c> one level deeper (default false).</summary>
    public bool IndentTables { get; init; }

    /// <summary>Indent key/value entries one level below their table (default true).</summary>
    public bool IndentEntries { get; init; } = true;

    /// <summary>
    /// Pad runs of adjacent single-line assignments so their <c>=</c> signs line up (default
    /// false). A run is a stretch of consecutive single-line assignments at the same indent
    /// with no blank line or standalone comment between them; runs shorter than two
    /// statements are left alone. The padding is inserted before the <c>=</c> as extra spaces
    /// up to the widest key of the run — existing whitespace around <c>=</c> is never removed.
    /// Widths count UTF-8 bytes. Multi-line statements (multi-line strings, arrays or inline
    /// tables spanning lines) and statements that array wrapping will reflow do not
    /// participate and end the run. Off by default: with the default options the output is
    /// byte-identical to previous releases.
    /// </summary>
    public bool AlignEquals { get; init; }

    /// <summary>
    /// Maximum rendered width of an assignment line whose value is a single-line array;
    /// such lines exceeding this width are re-flowed with one element per line (trailing
    /// comma after every element, closing bracket on its own line aligned with the array's
    /// start column). Default 0: arrays are never re-flowed. Arrays that already span lines
    /// in the source, arrays inside inline tables, and empty arrays are never re-flowed.
    /// Element lexemes are copied verbatim (nested arrays and inline tables stay on one
    /// line). Negative values are rejected with
    /// <see cref="ArgumentOutOfRangeException"/> at emission time.
    /// </summary>
    public int ArrayWrapWidth { get; init; }

    internal void Validate()
    {
        if ((uint)IndentSize > 8)
        {
            throw new ArgumentOutOfRangeException(nameof(IndentSize), IndentSize,
                "TomlFormatOptions.IndentSize must be between 0 and 8.");
        }
        if (IndentStyle is not (TomlIndentStyle.Space or TomlIndentStyle.Tab))
        {
            throw new ArgumentOutOfRangeException(nameof(IndentStyle), IndentStyle, "Unknown indent style.");
        }
        if (ArrayWrapWidth < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ArrayWrapWidth), ArrayWrapWidth,
                "TomlFormatOptions.ArrayWrapWidth must be non-negative (0 disables wrapping).");
        }
    }

    internal int IndentWidth => IndentStyle == TomlIndentStyle.Tab ? 1 : IndentSize;
}

/// <summary>Options controlling <see cref="TomlFile"/> save behavior.</summary>
public sealed class TomlSaveOptions
{
    public static TomlSaveOptions Default => new();

    /// <summary>Write mode; <see cref="TomlWriteMode.Preserve"/> by default.
    /// Values outside the enum definition are rejected with <see cref="ArgumentOutOfRangeException"/> at save time.</summary>
    public TomlWriteMode Mode { get; init; } = TomlWriteMode.Preserve;

    /// <summary>
    /// Layout options for <see cref="TomlWriteMode.Format"/> saves; ignored by the other modes.
    /// Null uses <see cref="TomlFormatOptions.Default"/>.
    /// </summary>
    public TomlFormatOptions? FormatOptions { get; init; }

    /// <summary>Conflict policy; <see cref="TomlConflictPolicy.FailIfChanged"/> by default. Only meaningful when the document was opened from a file.
    /// Values outside the enum definition are rejected with <see cref="ArgumentOutOfRangeException"/> at save time.</summary>
    public TomlConflictPolicy ConflictPolicy { get; init; } = TomlConflictPolicy.FailIfChanged;

    /// <summary>
    /// Target TOML specification version for saves. Default <see cref="TomlVersion.Latest"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="TomlVersion.Latest"/> (the default) writes the document as-is: no version
    /// conformance work, no re-parse, and the save bytes are identical to previous releases.
    /// </para>
    /// <para>
    /// An older target version is a hard contract, checked against the same lexer gates the
    /// parser uses for that version:
    /// <list type="bullet">
    /// <item><see cref="TomlWriteMode.Preserve"/> keeps the original bytes, so the document
    /// itself must already conform; when it contains syntax the target version forbids (for a
    /// TOML 1.0 target: <c>\xHH</c>/<c>\e</c> escapes, times without seconds, newlines or
    /// trailing commas inside inline tables), the save fails with <see cref="TomlSaveException"/>
    /// before anything is written and the document is left untouched.</item>
    /// <item><see cref="TomlWriteMode.Canonical"/> re-emits the document, so 1.1-only
    /// constructs are converted instead (escapes re-encoded as <c>\uXXXX</c>, omitted seconds
    /// restored as <c>:00</c>, inline tables re-flowed to one line without trailing commas) and
    /// the emitted output is verified to parse under the target version.</item>
    /// </list>
    /// </para>
    /// <para>
    /// Invalid enum values (e.g. an undefined <c>(TomlVersion)42</c>) are rejected with
    /// <see cref="ArgumentOutOfRangeException"/> before any state is touched.
    /// </para>
    /// </remarks>
    public TomlVersion Version { get; init; } = TomlVersion.Latest;
}

/// <summary>
/// Shared validation for user-supplied <see cref="TomlVersion"/> values. Enums with explicit
/// numeric values accept undefined casts at compile time; every boundary that receives a
/// version from public options must funnel it through here so unsupported values fail fast
/// with a consistent message instead of silently changing version-gated behavior.
/// </summary>
internal static class TomlVersionValidation
{
    /// <summary>Throws <see cref="ArgumentOutOfRangeException"/> unless <paramref name="version"/> is a supported release (V1_0, V1_1, or its alias Latest).</summary>
    internal static void EnsureSupported(TomlVersion version, string paramName)
    {
        if (version is not (TomlVersion.V1_0 or TomlVersion.V1_1))
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                version,
                $"Unsupported TOML version '{version}'. Supported values are TomlVersion.V1_0 and TomlVersion.Latest (V1_1).");
        }
    }
}

/// <summary>Resource limits and specification settings applied while parsing. Values are conservative defaults; tune per workload.</summary>
public sealed class TomlParseOptions
{
    public static TomlParseOptions Default => new();

    /// <summary>Target TOML specification version. Default <see cref="TomlVersion.Latest"/> (TOML 1.1).</summary>
    public TomlVersion Version { get; init; } = TomlVersion.Latest;

    /// <summary>Maximum input size in bytes. Default 1 MiB.</summary>
    public long MaxFileSize { get; init; } = 1 * 1024 * 1024;

    /// <summary>Maximum container nesting depth (tables, arrays, inline tables). Default 64.</summary>
    public int MaxDepth { get; init; } = 64;

    /// <summary>Maximum size in bytes of a single token (e.g. a string literal). Default 256 KiB.</summary>
    public int MaxTokenLength { get; init; } = 256 * 1024;

    /// <summary>Maximum number of nodes (tables, keys, values) in one document. Default 200_000.</summary>
    public int MaxNodeCount { get; init; } = 200_000;
}

/// <summary>
/// Single source of truth for the structural depth limits and the relationship between
/// them. Defaults are frozen here: changing either value changes public exception
/// thresholds, so any change is a deliberate behavioral decision.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="MaxParseDepthHardLimit"/> (512) is the ceiling for user-configured
/// <see cref="TomlParseOptions.MaxDepth"/> (default 64). The parser is the entry point for
/// caller-supplied input, so it must tolerate the deepest legal configuration; its hard
/// limit only prevents an uncatchable stack overflow.
/// </para>
/// <para>
/// <see cref="MaxEncodeDepth"/> (64) is the recursion ceiling when encoding in-memory
/// values back to TOML. It matches the <em>default</em> parse depth, so every document
/// parsed with default options round-trips through the writer. A caller who raises
/// <see cref="TomlParseOptions.MaxDepth"/> beyond 64 owns the deeper nesting; the canonical
/// emitter (its own intermediate limit of 256) covers documents between the two limits.
/// </para>
/// </remarks>
internal static class TomlDepthLimits
{
    /// <summary>Hard ceiling for <see cref="TomlParseOptions.MaxDepth"/> (parser recursion clamp).</summary>
    internal const int MaxParseDepthHardLimit = 512;

    /// <summary>Recursion ceiling while encoding values (<c>TomlValueEncoder</c>); equals the default parse depth.</summary>
    internal const int MaxEncodeDepth = 64;
}
