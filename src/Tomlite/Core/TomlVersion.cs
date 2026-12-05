namespace Tomlite;

/// <summary>
/// Supported TOML specification versions.
/// </summary>
public enum TomlVersion : byte
{
    /// <summary>TOML 1.0.0 specification (strict mode: no hex/escape escapes, single-line inline tables, required seconds in time).</summary>
    V1_0 = 10,

    /// <summary>TOML 1.1.0 specification (supports \xHH, \e, multiline inline tables with comments/trailing commas, optional seconds in time).</summary>
    V1_1 = 11,

    /// <summary>The latest supported TOML specification (currently <see cref="V1_1"/>).</summary>
    Latest = V1_1,
}
