using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Tomlite;

// ============================================================================
// TomlDocument — the unified-cursor surface (TomlNode) + flat path through-API.
//
// Layered access model:
//   * doc.Root / doc["a"]["b"]      : high-level modern C# navigation (TomlNode)
//   * doc.Get<T>("a", "b") etc.     : low-level flat key-value pass-through
//
// Write semantics: every write through TomlNode upserts (set-or-insert) and
// auto-creates missing plain-table ancestors (auto-vivification).
// ============================================================================

public sealed partial class TomlDocument
{
    // ------------------------------------------------------------------
    // Root access
    // ------------------------------------------------------------------

    /// <summary>The root table as a unified node cursor.</summary>
    public TomlNode Root => new(this, Array.Empty<string>());

    /// <summary>Navigates to a root-level child key (missing keys yield Missing nodes).</summary>
    public TomlNode this[string key]
    {
        get
        {
            ArgumentNullException.ThrowIfNull(key);
            return new(this, new[] { key });
        }
        set
        {
            ArgumentNullException.ThrowIfNull(key);
            NodeUpsert(new[] { key }, value);
        }
    }

    // ------------------------------------------------------------------
    // Unified load/save entries (wrapping TomlFile / SaveCore)
    // ------------------------------------------------------------------

    /// <summary>Loads a TOML file and records a conflict-detection baseline (SHA-256 + stat).</summary>
    public static TomlDocument Load(string path, TomlParseOptions? options = null)
        => TomlFile.Open(path, options);

    /// <summary>Async variant of <see cref="Load"/>.</summary>
    public static Task<TomlDocument> LoadAsync(string path, TomlParseOptions? options = null, CancellationToken cancellationToken = default)
        => TomlFile.OpenAsync(path, options, cancellationToken);

    /// <summary>Atomic save: temp file + flush + File.Replace, with conflict detection against the baseline.</summary>
    public void Save(TomlSaveOptions? options = null) => SaveAtomicCore(Path.GetFullPath(SourcePathOfBaseline()), options);

    /// <summary>Async atomic save.</summary>
    public Task SaveAsync(TomlSaveOptions? options = null, CancellationToken cancellationToken = default)
        => SaveAtomicAsyncCore(Path.GetFullPath(SourcePathOfBaseline()), options, cancellationToken);

    /// <summary>Renders the document as a TOML string (Preserve mode by default).
    /// <paramref name="formatOptions"/> applies to <see cref="TomlWriteMode.Format"/> only.</summary>
    public string ToTomlString(TomlWriteMode mode = TomlWriteMode.Preserve, TomlFormatOptions? formatOptions = null)
    {
        if (mode == TomlWriteMode.Preserve)
        {
            // Commit any pending AppendTable element first so rendering observes the full
            // document state (same contract as ToBytesCore).
            FlushPendingElement();

            // Decode the owned source directly: the defensive byte[] clone that
            // ToUtf8Bytes(Preserve) returns would only be handed to GetString and
            // immediately discarded, so this path skips it.
            return System.Text.Encoding.UTF8.GetString(Source);
        }

        // Canonical/Format (and any unknown enum value) keeps the ToBytesCore behavior,
        // including the emitter path and ArgumentOutOfRange validation for invalid modes.
        return System.Text.Encoding.UTF8.GetString(ToBytesCore(mode, TomlVersion.Latest, formatOptions));
    }

    /// <summary>Renders the document to bytes (Preserve mode emits the exact source bytes).
    /// <paramref name="formatOptions"/> applies to <see cref="TomlWriteMode.Format"/> only.</summary>
    public byte[] ToUtf8Bytes(TomlWriteMode mode = TomlWriteMode.Preserve, TomlFormatOptions? formatOptions = null)
        => ToBytesCore(mode, TomlVersion.Latest, formatOptions);

    /// <summary>
    /// Writes the document as UTF-8 bytes directly to <paramref name="writer"/> without creating a
    /// defensive copy in <see cref="TomlWriteMode.Preserve"/> mode.
    /// </summary>
    public void WriteTo(IBufferWriter<byte> writer, TomlWriteMode mode = TomlWriteMode.Preserve, TomlFormatOptions? formatOptions = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (mode == TomlWriteMode.Preserve)
        {
            ThrowIfDisposed();
            FlushPendingElement();
            writer.Write(Source);
            return;
        }

        writer.Write(ToBytesCore(mode, TomlVersion.Latest, formatOptions));
    }

    /// <summary>Saves to the given path (non-atomic; use <see cref="SaveAtomic"/> for crash safety).</summary>
    public void Save(string path, TomlSaveOptions? options = null) => SaveCore(path, options);

    /// <summary>Atomic save: unique temp file, flush-to-disk, then File.Replace.</summary>
    public void SaveAtomic(string path, TomlSaveOptions? options = null) => SaveAtomicCore(path, options);

    /// <summary>Async atomic save to the given path.</summary>
    public Task SaveAtomicAsync(string path, TomlSaveOptions? options = null, CancellationToken cancellationToken = default)
        => SaveAtomicAsyncCore(path, options, cancellationToken);

    private string SourcePathOfBaseline()
    {
        ThrowIfDisposed();
        if (TomlFileBaselineStore.TryGet(this, out var baseline))
        {
            return baseline.Path;
        }
        throw ThrowHelper.Save(
            "This document has no file baseline (it was created via Parse/Create, not Load). Use Save(path) instead.");
    }

    // ------------------------------------------------------------------
    // Flat path pass-through (low-level, allocation-light)
    // ------------------------------------------------------------------

    /// <summary>
    /// Reads a value by path segments. Missing -> TomlKeyNotFoundException; wrong type -> TomlTypeMismatchException.
    /// Successful queries resolve the caller's span in place — the path array is copied
    /// only when an exception site needs the rendered path text.
    /// </summary>
    public T Get<T>(params ReadOnlySpan<string> keys)
    {
        FlushPendingElement();
        ValidateStepsInPlace(keys);
        int nodeId = TomlPathWalker.ResolveValue(this, keys);
        if (nodeId < 0 || !IsValueNode(nodeId))
        {
            throw ThrowHelper.KeyNotFound(TomlDocument.BuildPathString(keys, keys.Length));
        }
        return TomlNodeReader.Get<T>(this, nodeId, LazyPathText.FromSteps(this, keys));
    }

    /// <summary>Reads a value by path with a default for the missing case.</summary>
    public T GetOrDefault<T>(T defaultValue, params ReadOnlySpan<string> keys)
    {
        FlushPendingElement();
        ValidateStepsInPlace(keys);
        int nodeId = TomlPathWalker.ResolveValue(this, keys);
        if (nodeId < 0 || !IsValueNode(nodeId))
        {
            return defaultValue!;
        }
        return TomlNodeReader.Get<T>(this, nodeId, LazyPathText.FromSteps(this, keys));
    }

    /// <summary>Safe read by path: missing or wrong type -> false (never throws).</summary>
    public bool TryGet<T>([MaybeNullWhen(false)] out T value, params ReadOnlySpan<string> keys)
    {
        value = default;
        FlushPendingElement();
        ValidateStepsInPlace(keys);
        int nodeId = TomlPathWalker.ResolveValue(this, keys);
        if (nodeId < 0 || !IsValueNode(nodeId))
        {
            return false;
        }
        return TomlNodeReader.TryGet(this, nodeId, out value);
    }

    /// <summary>
    /// Batch edit scope over the document itself (read-your-own-writes): mutations made
    /// through <c>doc["a"]["b"] = ...</c> inside the delegate commit incrementally.
    /// For a single atomic multi-edit commit use the transactional API
    /// <c>Edit(Action&lt;TomlEdit&gt;)</c>.
    /// </summary>
    public void Batch(Action<TomlDocument> batchAction)
    {
        ArgumentNullException.ThrowIfNull(batchAction);
        ThrowIfDisposed();
        batchAction(this);
    }

    /// <summary>Upserts a value at the path; missing plain-table ancestors are created.</summary>
    public void Set<T>(T value, params ReadOnlySpan<string> keys)
    {
        var steps = ValidateSteps(keys);
        NodeUpsert(steps, TomlNodeFactory.From(TomlValue.FromScalar(value)));
    }
    /// <summary>True when the path exists (any kind, tables included).</summary>
    public bool ContainsKey(params ReadOnlySpan<string> keys)
    {
        FlushPendingElement();
        ValidateStepsInPlace(keys);
        return TomlPathWalker.ResolveValue(this, keys) >= 0;
    }

    /// <summary>Removes the key at the path; false when missing. Resolution happens under
    /// the document monitor so a concurrent commit cannot invalidate the node id.</summary>
    public bool Remove(params ReadOnlySpan<string> keys)
    {
        var steps = ValidateSteps(keys);
        lock (SyncRoot)
        {
            FlushPendingElement();
            int nodeId = TomlPathWalker.ResolveValue(this, steps);
            if (nodeId < 0)
            {
                return false;
            }

            Edit(tx => tx.Remove(steps));
            return true;
        }
    }

    /// <summary>
    /// Ensures a plain table exists at the path (creates missing headers at the document end).
    /// The write-side counterpart of <see cref="ContainsKey"/> for tables.
    /// </summary>
    public void EnsureTable(params ReadOnlySpan<string> keys)
    {
        var steps = ValidateSteps(keys);
        Edit(tx => tx.EnsureSection(steps));
    }

    /// <summary>The raw UTF-8 bytes of the value token at the path (empty when missing).</summary>
    public ReadOnlySpan<byte> GetRawUtf8(params ReadOnlySpan<string> keys)
    {
        FlushPendingElement();
        ValidateStepsInPlace(keys);
        int nodeId = TomlPathWalker.ResolveValue(this, keys);
        if (nodeId < 0)
        {
            return default;
        }
        var node = GetNode(nodeId);
        return node.ValueLength > 0
            ? Source.Slice(node.ValueStart, node.ValueLength)
            : default;
    }

    // ------------------------------------------------------------------
    // Internal staging bridge for TomlNode writes
    // ------------------------------------------------------------------

    /// <summary>
    /// Upserts a value carried by a write-side cursor (the value attached to
    /// <paramref name="valueNode"/>) at the given path, creating missing plain-table ancestors.
    /// </summary>
    internal void NodeUpsert(string[] path, TomlNode valueNode)
    {
        ThrowIfDisposed();
        var pendingValue = valueNode.TakeWriteValue();
        Edit(tx => tx.UpsertAutoCreate(path, pendingValue));
    }

    /// <summary>
    /// Replaces an absolute byte span of the source with the encoded value
    /// (nested-array element writes, where no node exists). The caller must hold
    /// <see cref="SyncRoot"/> from resolution through commit.
    /// </summary>
    internal void NodeUpsertSpan(int start, int length, TomlNode valueNode)
    {
        Debug.Assert(SyncRoot.IsHeldByCurrentThread);
        ThrowIfDisposed();
        var pendingValue = valueNode.TakeWriteValue();
        Edit(tx => tx.ReplaceValueSpan(start, length, pendingValue));
    }

    /// <summary>
    /// Replaces or inserts a single key (bare key) inside an exact table node
    /// (anchored write). The caller must hold <see cref="SyncRoot"/> from resolution through commit.
    /// </summary>
    internal void NodeUpsertAnchoredAt(int tableNodeId, string key, TomlNode valueNode)
    {
        Debug.Assert(SyncRoot.IsHeldByCurrentThread);
        ThrowIfDisposed();
        var pendingValue = valueNode.TakeWriteValue();
        Edit(tx => tx.UpsertNode(tableNodeId, key, TomlValueEncoder.EncodeValue(pendingValue)));
    }

    /// <summary>
    /// Replaces the value token of an exact node (anchored writes inside
    /// array-of-tables elements, where logical paths cannot address the element).
    /// The caller must hold <see cref="SyncRoot"/> from resolution through commit.
    /// </summary>
    internal void NodeUpsertAnchored(int targetNodeId, TomlNode valueNode)
    {
        Debug.Assert(SyncRoot.IsHeldByCurrentThread);
        ThrowIfDisposed();
        var pendingValue = valueNode.TakeWriteValue();

        Edit(tx => tx.ReplaceNodeValue(targetNodeId, TomlValueEncoder.EncodeValue(pendingValue)));
    }

    /// <summary>
    /// Appends a new element to the array of tables at the path (creating the container
    /// as a table array when missing) with the given staged key-value entries, in one
    /// atomic commit. Entry keys are relative to the container path (possibly dotted).
    /// </summary>
    internal void CommitArrayTableElement(string[] containerPath, KeyValuePair<string[], TomlValue>[] entries)
    {
        ThrowIfDisposed();

        Edit(tx =>
        {
            EnsureContainerForAppend(tx, containerPath);
            tx.AppendArrayTableHeader(containerPath);

            // Stage the key lines: they land after the [[header]] at the document end.
            foreach (var (key, value) in entries)
            {
                tx.AppendLastHeaderKeyValue(key, value);
            }
        });
    }

    private TomlPendingElement? _pendingElement;
    private bool _pendingFlushInProgress;
    private int _hasPendingOrFlush;

    /// <summary>The pending not-yet-committed AppendTable element, if any.</summary>
    internal TomlPendingElement? PendingElement
    {
        get => _pendingElement;
        set
        {
            _pendingElement = value;
            if (!_pendingFlushInProgress)
            {
                Volatile.Write(ref _hasPendingOrFlush, value is null ? 0 : 1);
            }
        }
    }

    /// <summary>Flushes the pending array-of-tables element (no-op when none is staged).
    /// A flush mutates the document, so it takes the document monitor: reads that trigger
    /// it block behind concurrent writers instead of racing them. A single published
    /// state keeps the no-pending read path lock-free and stays set throughout a flush,
    /// including when the element is temporarily cleared during its commit.</summary>
    internal void FlushPendingElement()
    {
        if (Volatile.Read(ref _hasPendingOrFlush) == 0)
        {
            return;
        }

        lock (_syncRoot)
        {
            if (PendingElement is { } pending)
            {
                _pendingFlushInProgress = true;
                try
                {
                    pending.Flush();
                }
                finally
                {
                    _pendingFlushInProgress = false;
                    Volatile.Write(ref _hasPendingOrFlush, PendingElement is null ? 0 : 1);
                }
            }
        }
    }

    /// <summary>
    /// Discards the pending (not-yet-committed) <see cref="TomlNode.AppendTable"/> element,
    /// if one is staged, together with its uncommitted writes. Use this when a flush keeps
    /// failing for a reason the staged values cannot fix (e.g. a resource limit): the failed
    /// element otherwise stays staged and every later read, render or save would retry the
    /// flush and throw the same exception until the document is disposed. Committed content
    /// is unaffected and <see cref="Version"/> does not change — the document stays on its
    /// current committed baseline. No-op when no element is pending.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The document has been disposed.</exception>
    public void DiscardPendingElement()
    {
        // The disposed guard runs under the monitor (same as Edit), so a discard can never
        // interleave with a concurrent Acquire/Flush: the field store is the whole mutation.
        lock (_syncRoot)
        {
            ThrowIfDisposed();
            PendingElement = null;
        }
    }

    private void EnsureContainerForAppend(TomlEdit tx, string[] containerPath)
    {
        int nodeId = TomlNode.ResolveNodeBySteps(this, containerPath);
        if (nodeId >= 0)
        {
            var node = GetNode(nodeId);
            if (node.Kind is TomlKind.Table or TomlKind.ArrayOfTables)
            {
                return; // existing plain table or array of tables: extendable
            }
            throw ThrowHelper.TypeMismatch(
                BuildPathString(containerPath, containerPath.Length), TomlKind.Table, node.Kind);
        }

        // Missing container: the [[path]] header appended below creates it in one
        // statement — nothing to ensure here.
    }

    private bool IsValueNode(int nodeId)
    {
        var node = GetNode(nodeId);
        return node.ValueLength > 0
               || node.Kind is TomlKind.Table or TomlKind.InlineTable or TomlKind.ArrayOfTables;
    }

    private static string[] ValidateSteps(ReadOnlySpan<string> keys)
    {
        // Write-side callers need an owned array for the edit transaction anyway; the
        // copy is only worth allocating once every segment is known to be non-empty.
        ValidateStepsInPlace(keys);
        return keys.ToArray();
    }

    /// <summary>
    /// Path validation without materializing anything: identical checks and exception
    /// types to the historical array-returning variant, but the caller's span is only
    /// read in place, so successful reads never copy the path into an array. The span
    /// is consumed immediately — never stored in a cursor, field or exception.
    /// </summary>
    private static void ValidateStepsInPlace(ReadOnlySpan<string> keys)
    {
        if (keys.Length == 0)
        {
            throw new ArgumentException("At least one path segment is required.", nameof(keys));
        }
        foreach (var segment in keys)
        {
            ArgumentException.ThrowIfNullOrEmpty(segment);
        }
    }
}
