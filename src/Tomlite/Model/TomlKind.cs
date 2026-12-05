namespace Tomlite;

/// <summary>Discriminated kind of a TOML value or table node.</summary>
public enum TomlKind : byte
{
    /// <summary>No value (used by a virtual missing <c>TomlNode</c>).</summary>
    None = 0,

    /// <summary>Alias of <see cref="None"/>: the node does not exist (safe-navigation cursor state).</summary>
    Missing = 0,

    Table,
    ArrayOfTables,
    String,
    Integer,
    Float,
    Boolean,
    OffsetDateTime,
    LocalDateTime,
    LocalDate,
    LocalTime,
    Array,
    InlineTable,
}
