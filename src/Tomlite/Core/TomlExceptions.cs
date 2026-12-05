namespace Tomlite;

/// <summary>Base type of all exceptions thrown by Tomlite.</summary>
public class TomlException : Exception
{
    public TomlException(string message) : base(message) { }
    public TomlException(string message, Exception? innerException) : base(message, innerException) { }
}

/// <summary>
/// Thrown when the input is not a valid TOML document. Carries a stable error code and a
/// precise source location: <see cref="Line"/> and <see cref="Column"/> are 1-based;
/// <see cref="Column"/> counts Unicode code points from the start of the line.
/// <see cref="ByteOffset"/> is 0-based.
/// </summary>
public sealed class TomlSyntaxException : TomlException
{
    public TomlErrorCode Code { get; }
    public int ByteOffset { get; }
    public int ByteLength { get; }
    public int Line { get; }
    public int Column { get; }
    public string Path { get; }

    public TomlSyntaxException(
        TomlErrorCode code,
        int byteOffset,
        int byteLength,
        int line,
        int column,
        string message,
        string? path = null)
        : base(FormatMessage(code, line, column, path, message))
    {
        if (byteOffset < 0) throw new ArgumentOutOfRangeException(nameof(byteOffset));
        if (byteLength < 0) throw new ArgumentOutOfRangeException(nameof(byteLength));
        if (line < 0) throw new ArgumentOutOfRangeException(nameof(line));
        if (column < 0) throw new ArgumentOutOfRangeException(nameof(column));
        Code = code;
        ByteOffset = byteOffset;
        ByteLength = byteLength;
        Line = line;
        Column = column;
        Path = path ?? "";
    }

    private static string FormatMessage(TomlErrorCode code, int line, int column, string? path, string message)
    {
        var location = line > 0 ? $" (line {line}, column {column})" : "";
        var pathPrefix = path is not null ? $"[{path}] " : "";
        return $"{pathPrefix}{code}{location}: {message}";
    }
}

/// <summary>Thrown when a queried key does not exist. Only for missing keys, never for type errors.</summary>
public sealed class TomlKeyNotFoundException : TomlException
{
    public string Path { get; }

    public TomlKeyNotFoundException(string path)
        : base($"Key '{path}' was not found.")
    {
        Path = path;
    }
}

/// <summary>Thrown when a value exists but its type does not match the requested conversion.</summary>
public sealed class TomlTypeMismatchException : TomlException
{
    public string Path { get; }
    public TomlKind Expected { get; }
    public TomlKind Actual { get; }

    public TomlTypeMismatchException(string path, TomlKind expected, TomlKind actual)
        : base($"Value at '{path}' is {actual} but {expected} was requested.")
    {
        Path = path;
        Expected = expected;
        Actual = actual;
    }
}

/// <summary>Thrown when an edit cannot be performed while preserving the document faithfully.</summary>
public sealed class TomlUnsupportedEditException : TomlException
{
    public TomlUnsupportedEditException(string message) : base(message) { }
}

/// <summary>Thrown when input exceeds a configured resource limit (file size, depth, node count, ...).</summary>
public sealed class TomlResourceLimitException : TomlException
{
    public TomlResourceLimitException(string message) : base(message) { }
}

/// <summary>Thrown when the file on disk changed since it was opened and the save policy is FailIfChanged.</summary>
public sealed class TomlConcurrencyException : TomlException
{
    public TomlConcurrencyException(string message) : base(message) { }
}

/// <summary>Thrown when a save operation fails partway (I/O, replacement, permissions, ...).</summary>
public sealed class TomlSaveException : TomlException
{
    public TomlSaveException(string message, Exception? innerException = null) : base(message, innerException) { }
}

internal static class ThrowHelper
{
    public static TomlSyntaxException Syntax(TomlErrorCode code, int byteOffset, int byteLength, ReadOnlySpan<byte> source, string message, string? path = null)
    {
        var (line, column) = TomlSourceMath.ComputeLineColumn(source, byteOffset);
        return new TomlSyntaxException(code, byteOffset, byteLength, line, column, message, path);
    }

    public static TomlSyntaxException Syntax(TomlErrorCode code, ReadOnlySpan<byte> source, string message, string? path = null)
        => Syntax(code, 0, 0, source, message, path);

    /// <summary>
    /// Variant for errors raised while decoding a token slice of the source: the
    /// line/column are computed at <paramref name="tokenOffset"/> (the position within
    /// <paramref name="source"/> where the offending token starts), so tokens on later
    /// lines report their real location instead of line 1. Byte offset/length stay 0 —
    /// the parser re-bases them onto the token span.
    /// </summary>
    public static TomlSyntaxException Syntax(TomlErrorCode code, ReadOnlySpan<byte> source, string message, int tokenOffset, string? path = null)
    {
        var (line, column) = TomlSourceMath.ComputeLineColumn(source, tokenOffset);
        return new TomlSyntaxException(code, 0, 0, line, column, message, path);
    }

    public static TomlKeyNotFoundException KeyNotFound(string path) => new(path);

    public static TomlTypeMismatchException TypeMismatch(string path, TomlKind expected, TomlKind actual) => new(path, expected, actual);

    public static TomlUnsupportedEditException UnsupportedEdit(string message) => new(message);

    public static TomlResourceLimitException ResourceLimit(string message) => new(message);

    public static TomlConcurrencyException Concurrency(string message) => new(message);

    public static TomlSaveException Save(string message, Exception? innerException = null) => new(message, innerException);
}
