namespace Tomlite;

public sealed partial class TomlNode
{
    /// <summary>Value carried by a write-side cursor; null for navigation cursors and after use.</summary>
    private TomlValue? _writeValue;

    /// <summary>Creates a write-side cursor carrying <paramref name="writeValue"/>.</summary>
    internal TomlNode(TomlValue writeValue)
    {
        _document = null!;
        _path = TomlNodePath.Empty;
        _writeValue = writeValue;
    }

    /// <summary>
    /// Takes the carried value (single use). Throws when this is a navigation cursor or the
    /// value was already consumed, instead of reading any shared/ambient slot.
    /// </summary>
    internal TomlValue TakeWriteValue()
    {
        var value = _writeValue;
        _writeValue = null;
        return value ?? throw new InvalidOperationException(
            "This TomlNode does not carry a value to write: it is a navigation cursor, or its " +
            "value was already consumed. Pass a value through the indexer or a fresh implicit conversion.");
    }
}
