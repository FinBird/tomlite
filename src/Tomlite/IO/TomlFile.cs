using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace Tomlite;

/// <summary>
/// File-oriented entry point. Opens a TOML file, records a content baseline
/// (SHA-256, length, mtime) for conflict detection, and saves atomically:
/// write to a unique temp file in the same directory, flush, then File.Replace.
/// On any failure the original file is untouched and temp files are cleaned up.
/// </summary>
internal static class TomlFile
{
    /// <summary>Opens and parses a TOML file. The returned document tracks the file baseline.</summary>
    /// <exception cref="TomlSyntaxException">Invalid TOML.</exception>
    /// <exception cref="System.IO.IOException">File read failure.</exception>
    public static TomlDocument Open(string path, TomlParseOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        string fullPath = Path.GetFullPath(path);
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 1, FileOptions.SequentialScan);
        TomlFileStat stat = TomlFileBaselineStore.CaptureStat(stream);
        byte[] bytes = ReadBytes(stream, (options ?? TomlParseOptions.Default).MaxFileSize);

        return AttachBaselineAndParse(fullPath, bytes, stat, options);
    }

    /// <summary>Async variant of <see cref="Open"/>.</summary>
    public static async Task<TomlDocument> OpenAsync(string path, TomlParseOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        string fullPath = Path.GetFullPath(path);
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        TomlFileStat stat = TomlFileBaselineStore.CaptureStat(stream);
        byte[] bytes = await ReadBytesAsync(stream, (options ?? TomlParseOptions.Default).MaxFileSize, cancellationToken).ConfigureAwait(false);

        return AttachBaselineAndParse(fullPath, bytes, stat, options);
    }

    // Use the opened handle's length before allocating. Reads remain bounded if the file
    // grows after that snapshot; a one-byte probe distinguishes exact-limit EOF from growth.
    internal static byte[] ReadBytes(Stream stream, long maxFileSize)
    {
        byte[] bytes = CreateReadBuffer(stream, maxFileSize);
        int count = 0;
        while (true)
        {
            if (count == bytes.Length)
            {
                int extra = stream.ReadByte();
                if (extra < 0) break;
                GrowReadBuffer(ref bytes, maxFileSize);
                bytes[count++] = (byte)extra;
            }
            else
            {
                int read = stream.Read(bytes.AsSpan(count));
                if (read == 0) break;
                count += read;
            }
        }
        if (count != bytes.Length) Array.Resize(ref bytes, count);
        return bytes;
    }

    internal static async Task<byte[]> ReadBytesAsync(Stream stream, long maxFileSize, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] bytes = CreateReadBuffer(stream, maxFileSize);
        int count = 0;
        byte[]? probe = null;
        while (true)
        {
            if (count == bytes.Length)
            {
                probe ??= new byte[1];
                if (await stream.ReadAsync(probe.AsMemory(), cancellationToken).ConfigureAwait(false) == 0) break;
                GrowReadBuffer(ref bytes, maxFileSize);
                bytes[count++] = probe[0];
            }
            else
            {
                int read = await stream.ReadAsync(bytes.AsMemory(count), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                count += read;
            }
        }
        if (count != bytes.Length) Array.Resize(ref bytes, count);
        return bytes;
    }

    private static byte[] CreateReadBuffer(Stream stream, long maxFileSize)
    {
        long length = stream.Length;
        ValidateReadLength(length, maxFileSize);
        return new byte[(int)length];
    }

    private static void GrowReadBuffer(ref byte[] bytes, long maxFileSize)
    {
        ValidateReadLength(bytes.Length + 1L, maxFileSize);
        long capacity = Math.Min(Array.MaxLength, Math.Max(256L, bytes.Length * 2L));
        if (maxFileSize >= 0) capacity = Math.Min(capacity, maxFileSize);
        Array.Resize(ref bytes, (int)capacity);
    }

    private static void ValidateReadLength(long length, long maxFileSize)
    {
        if (maxFileSize >= 0 && length > maxFileSize)
        {
            throw ThrowHelper.ResourceLimit(
                $"The document is at least {length} bytes, which exceeds the maximum file size of {maxFileSize} bytes.");
        }
        if (length > Array.MaxLength)
            throw new IOException("The file is too large to read into a byte array.");
    }

    /// <summary>
    /// Builds the baseline, then parses taking ownership of <paramref name="bytes"/>.
    /// The baseline is attached only after a successful parse (a failed open leaves no entry).
    /// </summary>
    private static TomlDocument AttachBaselineAndParse(string path, byte[] bytes, TomlFileStat stat, TomlParseOptions? options)
    {
        TomlDocument document = TomlDocument.ParseOwned(bytes, options);
        TomlFileBaselineStore.Record(document, TomlFileBaselineStore.Capture(path, stat, bytes));
        return document;
    }
}

/// <summary>Baseline info recorded at Open; internal to save-conflict detection.</summary>
internal sealed class TomlFileBaseline
{
    public string Path { get; init; } = "";
    public byte[] ContentSha256 { get; init; } = Array.Empty<byte>();
    public long Length { get; init; }
    public DateTimeOffset? LastWriteTimeUtc { get; init; }
}

/// <summary>Length + mtime snapshot taken just before the content read.</summary>
internal readonly struct TomlFileStat
{
    public TomlFileStat(long length, DateTimeOffset lastWriteTimeUtc)
    {
        Length = length;
        LastWriteTimeUtc = lastWriteTimeUtc;
    }

    public long Length { get; }
    public DateTimeOffset LastWriteTimeUtc { get; }
}

/// <summary>
/// Attaches the on-disk baseline to a document without touching the frozen
/// <see cref="TomlDocument"/> core files. Entries are weak: when the document is
/// collected, the baseline goes with it. Thread-safe (ConditionalWeakTable contract).
/// </summary>
internal static class TomlFileBaselineStore
{
    private static readonly ConditionalWeakTable<TomlDocument, TomlFileBaseline> Baselines = new();

    /// <summary>Snapshots length + mtime. Call before reading so a mid-read change invalidates the fast path.</summary>
    internal static TomlFileStat CaptureStat(FileStream stream)
        => new(stream.Length, new DateTimeOffset(File.GetLastWriteTimeUtc(stream.SafeFileHandle), TimeSpan.Zero));

    /// <summary>Captures a baseline for content read from <paramref name="path"/>.</summary>
    internal static TomlFileBaseline Capture(string path, TomlFileStat stat, ReadOnlySpan<byte> content) => new()
    {
        Path = Path.GetFullPath(path),
        ContentSha256 = ComputeSha256(content),
        // Use the pre-read stat, not content.Length: a mid-read growth then shows up as a
        // length mismatch and forces a hash comparison at save time.
        Length = stat.Length,
        LastWriteTimeUtc = stat.LastWriteTimeUtc,
    };

    /// <summary>Replaces (or creates) the baseline for a document after a successful save.</summary>
    internal static void Record(TomlDocument document, TomlFileBaseline baseline)
    {
        Baselines.Remove(document);
        Baselines.Add(document, baseline);
    }

    internal static bool TryGet(TomlDocument document, [NotNullWhen(true)] out TomlFileBaseline? baseline)
        => Baselines.TryGetValue(document, out baseline);

    /// <summary>The file's UTC mtime as a <see cref="DateTimeOffset"/> (offset zero).</summary>
    internal static DateTimeOffset ReadLastWriteTimeUtc(string path)
        => new(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);

    internal static byte[] ComputeSha256(ReadOnlySpan<byte> content) => SHA256.HashData(content);
}
