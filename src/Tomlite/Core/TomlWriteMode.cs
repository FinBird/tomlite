namespace Tomlite;

/// <summary>Write mode for saving a document.</summary>
public enum TomlWriteMode : byte
{
    /// <summary>Preserve the original bytes as faithfully as possible (default). Unrepresentable edits are rejected.</summary>
    Preserve = 0,

    /// <summary>Emit deterministic, canonically formatted TOML. Original layout is not preserved.</summary>
    Canonical = 1,

    /// <summary>
    /// Re-emit with normalized indentation (AST-based): standalone comments, blank lines,
    /// trailing comments and original value lexemes are preserved; newlines are normalized
    /// to LF. Indentation is controlled via <see cref="TomlFormatOptions"/> (save options).
    /// </summary>
    Format = 2,
}

/// <summary>Policy for detecting external concurrent modification on save.</summary>
public enum TomlConflictPolicy : byte
{
    /// <summary>Fail the save with <see cref="TomlConcurrencyException"/> if the on-disk file changed since Open (default).</summary>
    FailIfChanged = 0,

    /// <summary>Overwrite regardless of external changes.</summary>
    Overwrite = 1,
}
