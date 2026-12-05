using System.Security.Cryptography;

namespace Tomlite;

// Save and rendering implementation for TomlDocument. Public entry points live
// in Model/TomlDocument.NodeApi.cs. Preserve rendering returns a defensive copy;
// the save path can use the owned source bytes without cloning them. Canonical
// rendering delegates to TomlCanonicalEmitter. FailIfChanged checks the baseline
// hash, and atomic saves write through a temporary file in the target directory.
//
// Save failure-state contract: every save validates its options and (for FailIfChanged)
// runs a conflict check BEFORE materializing the bytes, so a KNOWN conflict — already
// present when the save began — never mutates the document: a pending AppendTable element
// stays staged, the document version is unchanged, and the baseline is untouched. A
// cancelled token fails before anything is touched and is re-checked right before
// materialization.
//
// Materializing the save bytes can itself take real time (canonical emission plus its
// target-version verification, the Preserve version-conformance re-parse, or a pending
// element's edit commit). Whenever it does real work, a SECOND full SHA-256 conflict
// check runs immediately before the write, keeping the authoritative check adjacent to
// the write as in the original check-after-render design. A conflict raised by that
// second check is a NEW conflict that arose inside the window, not a known one: the
// pending element has already been committed and the document version has changed by the
// time it throws. Saves are not cross-filesystem transactions.
//
// Once the write itself has begun, failures cannot roll the document back; the baseline
// is not updated, so a retry re-runs the conflict check against the pre-save baseline.
// The two write paths differ in what the TARGET shows after a mid-write failure:
//   - Atomic (SaveAtomic / SaveAtomicAsync): the target keeps its previous content or the
//     complete new content (temp file + flush + File.Replace), but the swap is not
//     guaranteed atomic on media without rename-over-existing (see ReplaceTarget).
//   - Non-atomic (Save via File.WriteAllBytes): a mid-write IO failure or crash can leave
//     the destination TRUNCATED or partially written. Use the atomic saves when the file
//     must survive an interruption.

public sealed partial class TomlDocument
{
    private const int TempCreateAttempts = 5;
    private const int TempBufferSize = 4096;

    // ------------------------------------------------------------------
    // Rendering
    // ------------------------------------------------------------------

    internal byte[] ToBytesCore(TomlWriteMode mode) => ToBytesCore(mode, TomlVersion.Latest, formatOptions: null);

    internal byte[] ToBytesCore(TomlWriteMode mode, TomlVersion version, TomlFormatOptions? formatOptions = null)
    {
        TomlVersionValidation.EnsureSupported(version, nameof(version));

        // Commit any pending AppendTable element first so rendering and saving always
        // observe the full document state (header + staged key lines).
        FlushPendingElement();

        switch (mode)
        {
            case TomlWriteMode.Preserve:
                // Defensive copy: callers may mutate the result without touching the document.
                return (byte[])SourceArray.Clone();

            case TomlWriteMode.Canonical:
                // The canonical emitter produces deterministic, LF-normalized output; an
                // older target version additionally downgrades 1.1-only constructs.
                byte[] bytes = TomlCanonicalEmitter.Emit(this, version);
                EnsureVersionConformance(bytes, version, CanonicalConformanceMessage(version));
                return bytes;

            case TomlWriteMode.Format:
                // The format emitter re-indents but copies value lexemes verbatim; like
                // Preserve, a non-latest target is verified against the EMITTED bytes
                // (1.1-only syntax is not downgraded, only reported).
                byte[] formatBytes = TomlFormatEmitter.Emit(this, formatOptions);
                EnsureVersionConformance(formatBytes, version, FormatConformanceMessage(version));
                return formatBytes;

            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown write mode.");
        }
    }

    /// <summary>
    /// Save-path bytes without the defensive clone. Preserve mode returns the owned source
    /// array itself after committing any pending element: edits never rewrite that buffer in
    /// place (a commit replaces <c>_source</c> wholesale), so the reference stays stable for
    /// the duration of the write. The save path treats it as strictly read-only; concurrent
    /// edits or saves must be synchronized by the caller per the document contract.
    /// Canonical mode still emits a fresh buffer, and unknown modes keep ToBytesCore's
    /// ArgumentOutOfRangeException, so nothing is shared outside Preserve.
    /// </summary>
    /// <remarks>
    /// Version conformance for Preserve runs BEFORE the pending element is flushed (a failed
    /// check must not mutate the document); the staged entries themselves are always produced
    /// by <c>TomlValueEncoder</c>, which emits only constructs valid in every supported
    /// version, so validating the baseline source covers the bytes that will be saved.
    /// Because this method can take real time (flush, emit, re-parse), save cores that used
    /// it for more than returning the baseline source run a fresh conflict check on its
    /// result — see <see cref="SecondConflictCheckWarranted"/>.
    /// </remarks>
    internal byte[] GetSaveBytes(TomlWriteMode mode, TomlVersion version, TomlFormatOptions? formatOptions = null)
    {
        if (mode == TomlWriteMode.Preserve)
        {
            EnsureVersionConformance(null, version, PreserveConformanceMessage(version));
            FlushPendingElement();
            return SourceArray;
        }

        return ToBytesCore(mode, version, formatOptions);
    }

    // ------------------------------------------------------------------
    // Save (non-atomic)
    // ------------------------------------------------------------------

    internal void SaveCore(string path, TomlSaveOptions? options)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        // Concurrent saves/edits are serialized by the document monitor: materialization
        // and the baseline update are one critical section (file I/O included — saves are
        // not hot-path operations and the state they observe must not move underneath).
        lock (SyncRoot)
        {
            SaveCoreLocked(path, options);
        }
    }

    private void SaveCoreLocked(string path, TomlSaveOptions? options)
    {
        // The disposed guard comes before every other step: a disposed document must report
        // ObjectDisposedException from every entry point, even when a conflict/baseline error
        // would also apply.
        ThrowIfDisposed();
        ThrowIfEditing();

        string fullPath = Path.GetFullPath(path);
        (TomlWriteMode mode, TomlVersion version, TomlConflictPolicy policy) = ResolveSaveOptions(options);

        // Conflict precheck runs BEFORE the pending element is materialized: a conflicted
        // save must leave the document exactly as it was.
        if (policy == TomlConflictPolicy.FailIfChanged)
            EnsureUnchangedSinceBaseline(fullPath);

        bool hadPendingElement = PendingElement is not null;
        byte[] bytes = GetSaveBytes(mode, version, options?.FormatOptions);

        // Authoritative check kept adjacent to the write whenever materialization did real
        // work (see SecondConflictCheckWarranted).
        if (policy == TomlConflictPolicy.FailIfChanged && SecondConflictCheckWarranted(mode, version, hadPendingElement))
            EnsureUnchangedSinceBaseline(fullPath);

        try
        {
            // Non-atomic: a crash mid-write may truncate the destination. Use SaveAtomic
            // when the file must survive an interruption.
            File.WriteAllBytes(fullPath, bytes);
        }
        catch (Exception ex) when (IsIoFailure(ex))
        {
            throw ThrowHelper.Save($"Failed to write '{fullPath}'.", ex);
        }

        UpdateBaselineAfterSave(fullPath, bytes);
    }

    // ------------------------------------------------------------------
    // Save (atomic, sync)
    // ------------------------------------------------------------------

    internal void SaveAtomicCore(string path, TomlSaveOptions? options)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        // Serialized like SaveCore (see the lock note there).
        lock (SyncRoot)
        {
            SaveAtomicCoreLocked(path, options);
        }
    }

    private void SaveAtomicCoreLocked(string path, TomlSaveOptions? options)
    {
        // Disposed guard before everything else (see SaveCore).
        ThrowIfDisposed();
        ThrowIfEditing();

        string fullPath = Path.GetFullPath(path);
        (TomlWriteMode mode, TomlVersion version, TomlConflictPolicy policy) = ResolveSaveOptions(options);

        // Conflict precheck before materialization (see the failure-state contract above).
        if (policy == TomlConflictPolicy.FailIfChanged)
            EnsureUnchangedSinceBaseline(fullPath);

        bool hadPendingElement = PendingElement is not null;
        byte[] bytes = GetSaveBytes(mode, version, options?.FormatOptions);

        if (policy == TomlConflictPolicy.FailIfChanged && SecondConflictCheckWarranted(mode, version, hadPendingElement))
            EnsureUnchangedSinceBaseline(fullPath);

        WriteAtomically(fullPath, bytes);
        UpdateBaselineAfterSave(fullPath, bytes);
    }

    private static void WriteAtomically(string fullPath, byte[] bytes)
    {
        string tempPath = string.Empty;
        try
        {
            tempPath = CreateTempFile(fullPath, out FileStream stream);
            using (stream)
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            ReplaceTarget(tempPath, fullPath);
        }
        catch (TomlSaveException)
        {
            TryDelete(tempPath);
            throw;
        }
        catch (Exception ex) when (IsIoFailure(ex))
        {
            TryDelete(tempPath);
            throw ThrowHelper.Save($"Failed to atomically save '{fullPath}'.", ex);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    // ------------------------------------------------------------------
    // Save (atomic, async)
    // ------------------------------------------------------------------

    internal async Task SaveAtomicAsyncCore(string path, TomlSaveOptions? options, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        // A lock cannot span awaits, so the async save takes the document monitor around
        // the state-touching segments only (materialization, baseline update); the file
        // I/O between them runs without the lock. Document state observed by the write
        // is therefore the state materialized under the lock; a concurrent edit in the
        // I/O window updates the document but not the bytes being written — the same
        // application-level race the sync save contract documents.
        lock (SyncRoot)
        {
            // Disposed guard before everything else (see SaveCore), then cancellation: an
            // already-cancelled token must fail before any document state is touched
            // (nothing flushes, nothing is written).
            ThrowIfDisposed();
            ThrowIfEditing();
            cancellationToken.ThrowIfCancellationRequested();
        }

        string fullPath = Path.GetFullPath(path);
        (TomlWriteMode mode, TomlVersion version, TomlConflictPolicy policy) = ResolveSaveOptions(options);

        // Conflict precheck before materialization (see the failure-state contract above);
        // it honors the token, so a cancellation during the hash comparison also skips the flush.
        if (policy == TomlConflictPolicy.FailIfChanged)
            await EnsureUnchangedSinceBaselineAsync(fullPath, cancellationToken).ConfigureAwait(false);

        // Re-check cancellation right before materialization: the hash above can take time,
        // and a token cancelled in between must not flush the pending element.
        cancellationToken.ThrowIfCancellationRequested();

        byte[] bytes;
        bool hadPendingElement;
        lock (SyncRoot)
        {
            hadPendingElement = PendingElement is not null;
            bytes = GetSaveBytes(mode, version, options?.FormatOptions);
        }

        // Authoritative check kept adjacent to the write whenever materialization did real
        // work (see SecondConflictCheckWarranted); it honors the token as well.
        if (policy == TomlConflictPolicy.FailIfChanged && SecondConflictCheckWarranted(mode, version, hadPendingElement))
            await EnsureUnchangedSinceBaselineAsync(fullPath, cancellationToken).ConfigureAwait(false);

        await WriteAtomicallyAsync(fullPath, bytes, cancellationToken).ConfigureAwait(false);

        lock (SyncRoot)
        {
            // The file write runs outside the monitor; a Dispose racing it must not
            // resurrect baseline state on a disposed document (the bytes are already
            // on disk — the file side is external state either way).
            if (!_disposed)
            {
                UpdateBaselineAfterSave(fullPath, bytes);
            }
        }
    }

    private static async Task WriteAtomicallyAsync(string fullPath, byte[] bytes, CancellationToken cancellationToken)
    {
        string tempPath = string.Empty;
        try
        {
            tempPath = CreateTempFile(fullPath, out FileStream stream);
            await using (stream.ConfigureAwait(false))
            {
                await stream.WriteAsync(bytes.AsMemory(), cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

                // FileStream exposes no async fsync; Flush(flushToDisk: true) briefly blocks
                // but is required so a completed SaveAtomicAsync is durable.
                stream.Flush(flushToDisk: true);
            }

            // File.Replace has no async counterpart; run it off the caller's thread so the
            // caller is not blocked on the synchronous replacement syscall.
            await Task.Run(() => ReplaceTarget(tempPath, fullPath), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryDelete(tempPath);
            throw;
        }
        catch (TomlSaveException)
        {
            TryDelete(tempPath);
            throw;
        }
        catch (Exception ex) when (IsIoFailure(ex))
        {
            TryDelete(tempPath);
            throw ThrowHelper.Save($"Failed to atomically save '{fullPath}'.", ex);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    // ------------------------------------------------------------------
    // Save options resolution + target-version conformance
    // ------------------------------------------------------------------

    /// <summary>
    /// Whether a SECOND conflict check is warranted after materializing the save bytes.
    /// The upfront check rejects KNOWN conflicts before the pending element is flushed;
    /// materialization itself can take real time (canonical emission plus target-version
    /// verification, the Preserve version-conformance re-parse, or the pending element's
    /// edit commit), which would otherwise widen the window between the check and the write
    /// beyond the original check-after-render design. A fresh full SHA-256 comparison
    /// immediately before the write restores that adjacency — the check semantics are never
    /// weakened, only added to.
    /// </summary>
    /// <remarks>
    /// Skipped only when materialization was free: <c>Preserve</c> + <c>Latest</c> + no
    /// pending element means the bytes come straight from the baseline source, so the
    /// upfront check is already as close to the write as the original single-check design.
    /// A conflict raised by the second check is a NEW conflict from inside the window: the
    /// pending element has already been committed when it throws (see the class header) —
    /// saves are not cross-filesystem transactions.
    /// </remarks>
    private static bool SecondConflictCheckWarranted(TomlWriteMode mode, TomlVersion version, bool hadPendingElement)
        => hadPendingElement
           || mode != TomlWriteMode.Preserve
           || version != TomlVersion.Latest;

    /// <summary>
    /// Validates <paramref name="options"/> and fills in the defaults. Undefined enum values
    /// (possible because the enums have explicit numeric values) are rejected up front —
    /// previously an undefined <see cref="TomlConflictPolicy"/> silently behaved as Overwrite
    /// and an undefined <see cref="TomlSaveOptions.Version"/> was silently ignored.
    /// </summary>
    private static (TomlWriteMode Mode, TomlVersion Version, TomlConflictPolicy Policy) ResolveSaveOptions(TomlSaveOptions? options)
    {
        if (options is null)
        {
            return (TomlWriteMode.Preserve, TomlVersion.Latest, TomlConflictPolicy.FailIfChanged);
        }

        if (options.Mode is not (TomlWriteMode.Preserve or TomlWriteMode.Canonical or TomlWriteMode.Format))
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.Mode, "Unknown write mode.");
        }
        if (options.ConflictPolicy is not (TomlConflictPolicy.FailIfChanged or TomlConflictPolicy.Overwrite))
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.ConflictPolicy, "Unknown conflict policy.");
        }
        TomlVersionValidation.EnsureSupported(options.Version, nameof(options));
        options.FormatOptions?.Validate();

        return (options.Mode, options.Version, options.ConflictPolicy);
    }

    /// <summary>
    /// Reuses the parser as the conformance oracle: the same lexer gates that enforce a
    /// version at parse time decide whether the bytes conform to the target version. Limits
    /// mirror the document's parse options (the content was already admitted under them);
    /// MaxFileSize is disabled because the buffer itself was already accepted at parse time.
    /// </summary>
    private TomlParseOptions ConformanceParseOptions(TomlVersion version) => new()
    {
        Version = version,
        MaxDepth = ParseOptions.MaxDepth,
        MaxTokenLength = ParseOptions.MaxTokenLength,
        MaxNodeCount = ParseOptions.MaxNodeCount,
        MaxFileSize = -1,
    };

    /// <summary>True when the document's baseline grammar already guarantees the target version's restrictions.</summary>
    private bool ParseVersionCovers(TomlVersion target)
        => target >= TomlVersion.Latest || ParseOptions.Version <= target;

    /// <summary>
    /// Shared gate body for all three write modes: re-parse <paramref name="bytes"/> under the
    /// target version and throw <see cref="TomlSaveException"/> with a mode-specific message.
    /// Callers that pass null bytes verify the document's own source (Preserve).
    /// </summary>
    /// <exception cref="TomlSaveException">The bytes contain syntax the target version forbids.</exception>
    private void EnsureVersionConformance(byte[]? bytes, TomlVersion target, string message)
    {
        if (ParseVersionCovers(target))
        {
            return;
        }

        bytes ??= SourceArray;

        if (!TomlParser.TryParse(bytes, ConformanceParseOptions(target), out _, out TomlSyntaxException? error))
        {
            throw ThrowHelper.Save(
                $"{message} (line {error!.Line}, column {error.Column}: {error.Message}).", error);
        }
    }

    /// <summary>Preserve-mode message: the saved bytes ARE the document's source.</summary>
    private string PreserveConformanceMessage(TomlVersion target)
        => $"The document contains syntax that is not valid in TOML {VersionText(target)} and cannot be saved " +
           $"with Mode={TomlWriteMode.Preserve} and Version={target}. " +
           $"Use Mode={TomlWriteMode.Canonical} to convert the document, or save with Version=TomlVersion.Latest.";

    /// <summary>Canonical-mode message: a failure here is a defect in the downgrade path, not user error.</summary>
    private string CanonicalConformanceMessage(TomlVersion target)
        => $"The canonical emitter produced output that is not valid in TOML {VersionText(target)}.";

    /// <summary>Format-mode message: the emitter copies value lexemes verbatim, so this is expected user error.</summary>
    private string FormatConformanceMessage(TomlVersion target)
        => $"The formatted output contains syntax that is not valid in TOML {VersionText(target)}. " +
           $"Use Mode={TomlWriteMode.Canonical} to convert 1.1-only constructs, or save with Version=TomlVersion.Latest.";

    /// <summary>Human-readable version label for exception messages.</summary>
    private static string VersionText(TomlVersion version)
        => version switch
        {
            TomlVersion.V1_0 => "1.0",
            TomlVersion.V1_1 => "1.1",
            _ => version.ToString(),
        };

    // ------------------------------------------------------------------
    // Conflict detection
    // ------------------------------------------------------------------

    /// <summary>
    /// Requires a baseline for <paramref name="fullTargetPath"/> and throws
    /// <see cref="TomlConcurrencyException"/> when the file no longer matches it.
    /// </summary>
    /// <remarks>
    /// Conflict detection has two stages. The baseline metadata (length, mtime) is a
    /// PRECHECK only: a mismatch alone proves the file changed, so the conflict surfaces
    /// without streaming the file through SHA-256. A metadata match proves nothing (a
    /// rewrite with identical length and timestamp is possible — see
    /// ExternalModificationIsDetectedEvenWhenLengthAndTimestampAreUnchanged), so the
    /// full-content SHA-256 comparison always runs and remains the authoritative check.
    /// Metadata must never replace the content hash.
    /// </remarks>
    private void EnsureUnchangedSinceBaseline(string fullTargetPath)
    {
        TomlFileBaseline baseline = GetBaselineFor(fullTargetPath);
        EnsureTargetExists(fullTargetPath);

        if (!TargetMetadataMatches(baseline, fullTargetPath))
        {
            ThrowContentChanged(fullTargetPath);
        }

        byte[] currentHash;
        try
        {
            currentHash = HashTargetSha256(fullTargetPath);
        }
        catch (Exception ex) when (IsIoFailure(ex))
        {
            throw ThrowHelper.Save($"Failed to re-read '{fullTargetPath}' for conflict detection.", ex);
        }

        VerifyContentMatches(baseline, fullTargetPath, currentHash);
    }

    private async Task EnsureUnchangedSinceBaselineAsync(string fullTargetPath, CancellationToken cancellationToken)
    {
        TomlFileBaseline baseline = GetBaselineFor(fullTargetPath);
        EnsureTargetExists(fullTargetPath);

        if (!TargetMetadataMatches(baseline, fullTargetPath))
        {
            ThrowContentChanged(fullTargetPath);
        }

        byte[] currentHash;
        try
        {
            currentHash = await HashTargetSha256Async(fullTargetPath, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsIoFailure(ex))
        {
            throw ThrowHelper.Save($"Failed to re-read '{fullTargetPath}' for conflict detection.", ex);
        }

        VerifyContentMatches(baseline, fullTargetPath, currentHash);
    }

    /// <summary>
    /// Metadata-only precheck against the baseline (length + UTC mtime, the stat captured
    /// before the content read at Open). A mismatch proves the target changed; a match
    /// does NOT prove it is unchanged — the caller must still run the SHA-256 comparison.
    /// </summary>
    private static bool TargetMetadataMatches(TomlFileBaseline baseline, string fullTargetPath)
    {
        var info = new FileInfo(fullTargetPath);
        if (!info.Exists)
        {
            return false;
        }
        if (info.Length != baseline.Length)
        {
            return false;
        }
        return baseline.LastWriteTimeUtc is not { } mtime
            || new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero) == mtime;
    }

    /// <summary>The conflict error for a target that no longer matches the baseline.</summary>
    private static void ThrowContentChanged(string fullTargetPath)
    {
        throw ThrowHelper.Concurrency(
            $"'{fullTargetPath}' changed on disk since it was opened; refusing to overwrite. " +
            "Use ConflictPolicy.Overwrite to save anyway.");
    }

    /// <summary>
    /// Streams the target through SHA-256 without materializing it: a fixed pooled read
    /// window replaces the whole-file ReadAllBytes allocation. Open flags match the
    /// previous re-read (FileShare.Read, SequentialScan), so a file deleted between the
    /// existence check and this open still surfaces as an IO failure, and an externally
    /// written-but-still-open file cannot be locked out.
    /// </summary>
    private static byte[] HashTargetSha256(string fullTargetPath)
    {
        using FileStream stream = new FileStream(
            fullTargetPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 0, FileOptions.SequentialScan);
        return SHA256.HashData(stream);
    }

    private static async Task<byte[]> HashTargetSha256Async(string fullTargetPath, CancellationToken cancellationToken)
    {
        using FileStream stream = new FileStream(
            fullTargetPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 0, FileOptions.SequentialScan);
        return await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns the baseline, requiring that it covers the target path.</summary>
    /// <exception cref="TomlUnsupportedEditException">No baseline, or the baseline belongs to another file.</exception>
    private TomlFileBaseline GetBaselineFor(string fullTargetPath)
    {
        if (!TomlFileBaselineStore.TryGet(this, out TomlFileBaseline? baseline))
        {
            throw ThrowHelper.UnsupportedEdit(
                "Document has no file baseline; use TomlFile.Open or ConflictPolicy.Overwrite");
        }

        if (!PathsEqual(baseline.Path, fullTargetPath))
        {
            throw ThrowHelper.UnsupportedEdit(
                $"Document was opened from '{baseline.Path}', so '{fullTargetPath}' has no baseline. " +
                "Use TomlFile.Open or ConflictPolicy.Overwrite");
        }

        return baseline;
    }

    /// <summary>
    /// Confirms the target still exists.
    /// </summary>
    /// <exception cref="TomlConcurrencyException">The file disappeared since it was opened.</exception>
    private static void EnsureTargetExists(string fullTargetPath)
    {
        if (!File.Exists(fullTargetPath))
        {
            throw ThrowHelper.Concurrency(
                $"'{fullTargetPath}' was deleted or renamed since it was opened; refusing to save.");
        }
    }

    /// <summary>Compares the freshly computed target digest against the baseline's digest.</summary>
    private static void VerifyContentMatches(TomlFileBaseline baseline, string fullTargetPath, byte[] currentContentSha256)
    {
        if (!currentContentSha256.AsSpan().SequenceEqual(baseline.ContentSha256))
        {
            ThrowContentChanged(fullTargetPath);
        }
    }

    private static bool PathsEqual(string first, string second)
        => string.Equals(
            first,
            second,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    // ------------------------------------------------------------------
    // Temp file + replacement plumbing
    // ------------------------------------------------------------------

    /// <summary>
    /// Creates a uniquely named temp file next to <paramref name="fullPath"/>.
    /// CreateNew guarantees we never clobber someone else's file; on the (rare) random
    /// name collision we simply pick another name.
    /// </summary>
    private static string CreateTempFile(string fullPath, out FileStream stream)
    {
        string directory = Path.GetDirectoryName(fullPath) is { Length: > 0 } dir
            ? dir
            : Directory.GetCurrentDirectory();

        IOException? lastFailure = null;
        for (int attempt = 0; attempt < TempCreateAttempts; attempt++)
        {
            string candidate = Path.Combine(
                directory,
                ".tomlite." + Path.GetRandomFileName() + ".tmp");

            try
            {
                stream = new FileStream(
                    candidate,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    TempBufferSize,
                    FileOptions.None);
                return candidate;
            }
            catch (IOException ex)
            {
                lastFailure = ex; // Collision or transient sharing violation: retry with a new name.
            }
        }

        throw ThrowHelper.Save(
            $"Could not create a temporary file next to '{fullPath}' after {TempCreateAttempts} attempts.",
            lastFailure);
    }

    /// <summary>
    /// Moves the fully written temp file over the target. An existing target is replaced via
    /// <see cref="File.Replace(string, string, string?)"/>; a missing target is a plain move.
    /// </summary>
    private static void ReplaceTarget(string tempPath, string fullPath)
    {
        if (!File.Exists(fullPath))
        {
            File.Move(tempPath, fullPath);
            return;
        }

        try
        {
            File.Replace(tempPath, fullPath, destinationBackupFileName: null);
        }
        catch (PlatformNotSupportedException)
        {
            // Keep the fallback limited to an explicit unsupported-platform result. An
            // ordinary IO failure can be transient (for example, a sharing violation); a
            // delete-and-move fallback could make the target briefly disappear from readers.
            File.Move(tempPath, fullPath, overwrite: true);
        }
    }

    private static void TryDelete(string tempPath)
    {
        if (tempPath.Length == 0)
            return;

        try
        {
            File.Delete(tempPath);
        }
        catch
        {
            // Best effort only: a leaked .tmp file is preferable to masking the original failure.
        }
    }

    private void UpdateBaselineAfterSave(string fullPath, byte[] bytes)
    {
        // If stat fails after the write, keep the content hash and skip only the
        // timestamp comparison on the next save.
        DateTimeOffset? mtime;
        try
        {
            mtime = TomlFileBaselineStore.ReadLastWriteTimeUtc(fullPath);
        }
        catch (Exception ex) when (IsIoFailure(ex))
        {
            mtime = null;
        }

        TomlFileBaselineStore.Record(this, new TomlFileBaseline
        {
            Path = fullPath,
            ContentSha256 = SHA256.HashData(bytes),
            Length = bytes.Length,
            LastWriteTimeUtc = mtime,
        });
    }

    private static bool IsIoFailure(Exception exception)
        => exception is IOException or UnauthorizedAccessException or NotSupportedException;
}
