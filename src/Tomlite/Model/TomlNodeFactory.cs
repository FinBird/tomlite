namespace Tomlite;

/// <summary>
/// Builds write-side cursors carrying a materialized <see cref="TomlValue"/>.
/// The value is attached to the returned <see cref="TomlNode"/> instance and consumed
/// exactly once by the staging call it is passed to. There is no ambient (thread-static)
/// state, so a value cannot leak into an unrelated write that happens to evaluate a
/// navigation cursor on the same thread.
/// </summary>
internal static class TomlNodeFactory
{
    internal static TomlNode From<T>(T value) => new(TomlValue.FromScalar(value));

    internal static TomlNode From(TomlValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new TomlNode(value);
    }
}
