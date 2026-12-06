using System.Buffers;

namespace Tomlite;

/// <summary>
/// Applies a validated, sorted, non-overlapping patch list to the baseline source,
/// producing candidate bytes; then re-parses them strictly. Used by edit commits.
/// </summary>
internal static class TomlPatchWriter
{
    /// <summary>
    /// Applies patches to the baseline and re-parses the result.
    /// Patches must be sorted by <see cref="TomlPatch.Start"/> and non-overlapping
    /// (a zero-length insertion may share an offset with another patch, in which case the
    /// insertion is applied first, i.e. its bytes precede the replacement).
    /// </summary>
    /// <exception cref="TomlUnsupportedEditException">Patches are out of order or overlap, or a range is out of bounds.</exception>
    /// <exception cref="TomlSyntaxException">The candidate bytes are not valid TOML (I03).</exception>
    /// <exception cref="TomlResourceLimitException">The candidate bytes exceed a parse limit.</exception>
    public static TomlParseResult Apply(
        byte[] baselineSource,
        IReadOnlyList<TomlPatch> sortedPatches,
        TomlParseOptions options,
        out byte[] newSource)
    {
        ArgumentNullException.ThrowIfNull(baselineSource);
        ArgumentNullException.ThrowIfNull(sortedPatches);

        Validate(baselineSource, sortedPatches);

        newSource = Merge(baselineSource, sortedPatches);

        if (!TomlParser.TryParse(newSource, options, out TomlParseResult result, out TomlSyntaxException? error))
        {
            if (error!.Code == TomlErrorCode.ResourceLimitExceeded)
            {
                throw new TomlResourceLimitException(error.Message);
            }

            throw error;
        }

        // The parser builds this index, but an edit commit must never publish a
        // result whose child index is missing: the query and editing layers both depend on it.
        if (result.ChildIndex is null)
        {
            result.BuildChildIndex();
        }

        return result;
    }

    /// <summary>
    /// Validates and merges sorted patches into a new UTF-8 buffer without re-parsing.
    /// </summary>
    public static byte[] MergeOnly(byte[] baselineSource, IReadOnlyList<TomlPatch> sortedPatches)
    {
        ArgumentNullException.ThrowIfNull(baselineSource);
        ArgumentNullException.ThrowIfNull(sortedPatches);

        Validate(baselineSource, sortedPatches);
        return Merge(baselineSource, sortedPatches);
    }

    /// <summary>
    /// Validates sorted patches and streams the patched document directly into <paramref name="writer"/>
    /// without allocating an intermediate merged buffer or re-parsing.
    /// </summary>
    public static void MergeTo(byte[] baselineSource, IReadOnlyList<TomlPatch> sortedPatches, IBufferWriter<byte> writer)
    {
        ArgumentNullException.ThrowIfNull(baselineSource);
        ArgumentNullException.ThrowIfNull(sortedPatches);
        ArgumentNullException.ThrowIfNull(writer);

        Validate(baselineSource, sortedPatches);

        if (sortedPatches.Count == 0)
        {
            writer.Write(baselineSource);
            return;
        }

        int read = 0;
        for (int i = 0; i < sortedPatches.Count; i++)
        {
            var patch = sortedPatches[i];
            if (patch.Start > read)
            {
                writer.Write(baselineSource.AsSpan(read, patch.Start - read));
            }
            if (patch.NewBytes.Length > 0)
            {
                writer.Write(patch.NewBytes);
            }
            read = patch.Start + patch.Length;
        }

        if (read < baselineSource.Length)
        {
            writer.Write(baselineSource.AsSpan(read));
        }
    }

    private static void Validate(byte[] baselineSource, IReadOnlyList<TomlPatch> patches)
    {
        int previousStart = -1;
        int cursor = 0;

        for (int i = 0; i < patches.Count; i++)
        {
            var patch = patches[i];

            if (patch.Start < previousStart)
            {
                throw ThrowHelper.UnsupportedEdit(
                    $"Patches are not sorted by offset: patch #{i} starts at {patch.Start}, " +
                    $"after a patch at {previousStart}. Sort the change set before committing.");
            }

            if (patch.Start < cursor)
            {
                throw ThrowHelper.UnsupportedEdit(
                    $"Patches overlap: patch #{i} [{patch.Start}, +{patch.Length}) starts before " +
                    $"offset {cursor}, which an earlier patch already consumed.");
            }

            if (patch.Start > baselineSource.Length
                || (long)patch.Start + patch.Length > baselineSource.Length)
            {
                throw ThrowHelper.UnsupportedEdit(
                    $"Patch #{i} [{patch.Start}, +{patch.Length}) is outside the {baselineSource.Length}-byte baseline.");
            }

            previousStart = patch.Start;
            cursor = patch.Start + patch.Length;
        }
    }

    private static byte[] Merge(byte[] baselineSource, IReadOnlyList<TomlPatch> patches)
    {
        if (patches.Count == 0)
        {
            return (byte[])baselineSource.Clone();
        }

        long size = baselineSource.Length;
        for (int i = 0; i < patches.Count; i++)
        {
            size += patches[i].NewBytes.Length - patches[i].Length;
        }

        if (size < 0 || size > int.MaxValue)
        {
            throw ThrowHelper.UnsupportedEdit($"Patch merge produced an invalid document size ({size} bytes).");
        }

        var merged = new byte[(int)size];
        int read = 0;
        int write = 0;

        for (int i = 0; i < patches.Count; i++)
        {
            var patch = patches[i];

            if (patch.Start > read)
            {
                int untouched = patch.Start - read;
                Buffer.BlockCopy(baselineSource, read, merged, write, untouched);
                write += untouched;
            }

            if (patch.NewBytes.Length > 0)
            {
                Buffer.BlockCopy(patch.NewBytes, 0, merged, write, patch.NewBytes.Length);
                write += patch.NewBytes.Length;
            }

            read = patch.Start + patch.Length;
        }

        if (read < baselineSource.Length)
        {
            int tail = baselineSource.Length - read;
            Buffer.BlockCopy(baselineSource, read, merged, write, tail);
            write += tail;
        }

        if (write != merged.Length)
        {
            // Unreachable unless the size arithmetic above is wrong; fail loudly instead of
            // publishing a partially copied document.
            throw ThrowHelper.UnsupportedEdit(
                $"Internal patch-merge size mismatch (computed {merged.Length}, wrote {write}).");
        }

        return merged;
    }
}
