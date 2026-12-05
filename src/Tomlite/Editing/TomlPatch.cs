namespace Tomlite;

/// <summary>
/// A single byte-level replacement/insertion within the document source.
/// Patches are validated (sorted, non-overlapping) before being applied by
/// TomlPatchWriter. Offsets are absolute into the current baseline source buffer.
/// </summary>
internal readonly struct TomlPatch
{
    /// <summary>Byte offset of the replaced region. For pure insertions this is the insertion point.</summary>
    public readonly int Start;

    /// <summary>Number of baseline bytes replaced. 0 = insertion.</summary>
    public readonly int Length;

    /// <summary>Replacement bytes (may be empty for deletions).</summary>
    public readonly byte[] NewBytes;

    /// <summary>
    /// Join-order number assigned when the change set is assembled for commit. It breaks
    /// ties in the commit sort so the applied order is deterministic: a zero-length insert
    /// at the same offset as a replacement is applied first (a replacement applied first
    /// would consume past the insert point and be judged as overlapping it), and patches
    /// with equal sort keys apply in the order they were added.
    /// </summary>
    public readonly int Sequence;

    public TomlPatch(int start, int length, byte[] newBytes, int sequence = 0)
    {
        if (start < 0) throw new ArgumentOutOfRangeException(nameof(start));
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
        Start = start;
        Length = length;
        NewBytes = newBytes ?? throw new ArgumentNullException(nameof(newBytes));
        Sequence = sequence;
    }

    /// <summary>Returns a copy stamped with the given join-order sequence.</summary>
    public TomlPatch WithSequence(int sequence) => new(Start, Length, NewBytes, sequence);

    public static TomlPatch Insert(int at, byte[] bytes) => new(at, 0, bytes);
    public static TomlPatch Replace(int start, int length, byte[] bytes) => new(start, length, bytes);
    public static TomlPatch Delete(int start, int length) => new(start, length, Array.Empty<byte>());

    public override string ToString() => Length == 0
        ? $"Insert @{Start} ({NewBytes.Length} bytes)"
        : $"Replace @{Start}+{Length} -> {NewBytes.Length} bytes";
}
