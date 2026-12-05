namespace Tomlite;

/// <summary>
/// Minimal growable UTF-8 byte sink for emission. One backing array, amortized doubling,
/// a single <see cref="ToArray"/> copy at the end — the canonical emitter's only heap
/// allocations are this buffer and the returned array.
/// </summary>
internal sealed class ByteBufferWriter
{
    private byte[] _buffer;

    public ByteBufferWriter(int initialCapacity)
    {
        _buffer = new byte[Math.Max(initialCapacity, 256)];
    }

    public int Length { get; private set; }

    public byte this[Index index] => _buffer[index.GetOffset(Length)];

    public void WriteByte(byte b)
    {
        if (Length == _buffer.Length)
        {
            Array.Resize(ref _buffer, _buffer.Length * 2);
        }
        _buffer[Length++] = b;
    }

    public void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return;

        if (Length + bytes.Length > _buffer.Length)
        {
            int newSize = _buffer.Length * 2;
            while (newSize < Length + bytes.Length) newSize *= 2;
            Array.Resize(ref _buffer, newSize);
        }

        bytes.CopyTo(_buffer.AsSpan(Length));
        Length += bytes.Length;
    }

    public byte[] ToArray() => _buffer.AsSpan(0, Length).ToArray();

    /// <summary>IBufferWriter-style span acquisition: guarantees room for <paramref name="sizeHint"/> more bytes.</summary>
    public Span<byte> GetSpan(int sizeHint)
    {
        if (Length + sizeHint > _buffer.Length)
        {
            int newSize = _buffer.Length * 2;
            while (newSize < Length + sizeHint) newSize *= 2;
            Array.Resize(ref _buffer, newSize);
        }
        return _buffer.AsSpan(Length);
    }

    /// <summary>Commits <paramref name="count"/> bytes previously covered by a <see cref="GetSpan"/> result.</summary>
    public void Advance(int count) => Length += count;
}
