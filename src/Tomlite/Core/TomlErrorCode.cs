namespace Tomlite;

/// <summary>Stable error codes carried by <see cref="TomlSyntaxException"/>.</summary>
public enum TomlErrorCode
{
    None = 0,

    // Parse errors
    InvalidUtf8,
    InvalidToken,
    UnexpectedToken,
    UnexpectedEof,
    InvalidEscape,
    InvalidString,
    InvalidNumber,
    InvalidDateTime,
    NumericOverflow,
    DuplicateKey,
    InvalidTableRedefinition,
    InvalidArrayTableRedefinition,
    InlineTableExtension,
    ResourceLimitExceeded,
}
