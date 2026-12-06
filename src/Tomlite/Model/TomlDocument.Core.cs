using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Tomlite;

/// <summary>
/// A parsed TOML document. Owns its source UTF-8 bytes and a compact node index,
/// supports lossless queries and source-preserving edits.
/// <para>Thread safety: write operations (<see cref="TomlEdit"/> transactions,
/// indexer writes, <c>Set</c>, saves, pending-element flushes) are serialized internally
/// by a per-document monitor, so concurrent writers no longer corrupt the document state.
/// Concurrent read-only access on a stable baseline (no write in progress, no pending
/// element) remains lock-free and safe; application-level read-modify-write sequences
/// (read a value, then write a dependent one) still need caller-side coordination, and
/// concurrent reads DURING a write stay caller-synchronized per the documented contract.</para>
/// </summary>
public sealed partial class TomlDocument : IDisposable
{
    private byte[] _source;
    private TomlParseResult _parseResult;
    private int _version;
    private TomlParseOptions _parseOptions;

    // Serializes every mutating operation (transactions, pending flushes, save
    // materialization, dispose). System.Threading.Lock is reentrant, avoids Monitor
    // sync-block lookup overhead, and keeps nested call chains on one thread.
    // Readers on a stable baseline never take this lock.
    private readonly Lock _syncRoot = new();

    /// <summary>The lock guarding all mutating operations (internal: staged writes on the pending element take it too).</summary>
    internal Lock SyncRoot => _syncRoot;

    private TomlDocument(byte[] source, TomlParseResult parseResult, TomlParseOptions? parseOptions = null)
    {
        _source = source;
        _parseResult = parseResult;
        _version = 1;
        _parseOptions = parseOptions ?? TomlParseOptions.Default;
    }

    /// <summary>The parse options this document was created with; edit commits reuse them
    /// so that documents opened with relaxed limits stay editable (contract §4).</summary>
    internal TomlParseOptions ParseOptions => _parseOptions;

    /// <summary>The document version; incremented on every committed edit.</summary>
    /// <exception cref="ObjectDisposedException">The document has been disposed.</exception>
    public int Version
    {
        get
        {
            ThrowIfDisposed();
            return _version;
        }
    }

    /// <summary>
    /// Whether the current baseline's string scalars are fully validated and safe for
    /// trusted (validation-skipping) decode.
    /// </summary>
    /// <remarks>
    /// <para>Invariant: every published baseline — the initial parse
    /// (<c>TomlDocument.Parse</c>/<c>ParseOwned</c>/<c>Create</c>) or the full re-parse
    /// performed by <see cref="TomlEdit"/> commits (<c>CommitNewBaseline</c>) —
    /// has been validated in full by <c>TomlParser.ParseCore</c> before publication.
    /// String bodies therefore never contain unvalidated escape sequences, and readers
    /// may skip re-validation when decoding.</para>
    /// <para>This property is the explicit downgrade point for the future: if a
    /// non-reparsing edit path (in-place patching without a full re-parse) is ever
    /// introduced, it must set this to <c>false</c> (or publish a separate validated
    /// flag per region) so that trusted decode degrades safely.</para>
    /// </remarks>
    internal bool IsBaselineValidated => true;

    // ------------------------------------------------------------------
    // Construction
    // ------------------------------------------------------------------

    /// <summary>Parses TOML from UTF-8 bytes. The input is copied once; the caller may reuse its buffer.</summary>
    /// <exception cref="TomlSyntaxException">The input is not a valid TOML document.</exception>
    /// <exception cref="TomlResourceLimitException">The input exceeds a configured limit.</exception>
    public static TomlDocument Parse(ReadOnlySpan<byte> utf8Toml, TomlParseOptions? options = null)
    {
        var effective = options ?? TomlParseOptions.Default;
        if (effective.MaxFileSize >= 0 && utf8Toml.Length > effective.MaxFileSize)
        {
            throw ThrowHelper.ResourceLimit(
                $"The document is {utf8Toml.Length} bytes, which exceeds the maximum file size of {effective.MaxFileSize} bytes.");
        }
        var copy = utf8Toml.ToArray();
        return ParseOwned(copy, effective);
    }

    /// <summary>Parses TOML from a string (encoded to UTF-8 internally).</summary>
    public static TomlDocument Parse(string toml, TomlParseOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(toml);
        // The freshly encoded buffer is exclusively owned by this method, so it can be
        // handed to ParseOwned directly instead of copying it a second time.
        return ParseOwned(System.Text.Encoding.UTF8.GetBytes(toml), options);
    }

    /// <summary>
    /// Parses TOML taking ownership of the provided buffer without copying.
    /// The caller must not modify <paramref name="ownedUtf8Toml"/> afterwards.
    /// Used by <see cref="TomlFile.Open"/> to avoid a redundant copy.
    /// </summary>
    internal static TomlDocument ParseOwned(byte[] ownedUtf8Toml, TomlParseOptions? options = null)
    {
        var effective = options ?? TomlParseOptions.Default;
        var result = TomlParser.Parse(ownedUtf8Toml, effective);
        return new TomlDocument(ownedUtf8Toml, result, effective);
    }

    /// <summary>Creates a new empty document. Edits (<c>EnsureSection</c>, <c>Upsert</c>) build it from scratch.</summary>
    public static TomlDocument Create()
    {
        var nodes = new SegmentedBuffer<NodeEntry>();
        nodes.Add(new NodeEntry
        {
            ParentId = -1,
            NameId = -1,
            Kind = TomlKind.Table,
            Flags = TomlNodeFlags.None,
            KeyStart = 0,
            KeyLength = 0,
            ValueStart = 0,
            ValueLength = 0,
            StatementStart = 0,
            StatementLength = 0,
            NewlineStart = 0,
            NewlineLength = 0,
            LeadingTriviaStart = 0,
            LeadingTriviaLength = 0,
            FirstChildId = -1,
            NextSiblingId = -1,
            LastChildId = -1,
        });
        var result = new TomlParseResult { Nodes = nodes };
        result.BuildChildIndex();
        return new TomlDocument(Array.Empty<byte>(), result);
    }

    // ------------------------------------------------------------------
    // Internal accessors for partials (Query / Editing / Save) and modules
    // ------------------------------------------------------------------

    /// <summary>The owned source bytes of the current version.</summary>
    internal ReadOnlySpan<byte> Source
    {
        get
        {
            ThrowIfDisposed();
            return _source.AsSpan();
        }
    }

    internal byte[] SourceArray
    {
        get
        {
            ThrowIfDisposed();
            return _source;
        }
    }

    internal TomlParseResult ParseResult
    {
        get
        {
            ThrowIfDisposed();
            return _parseResult;
        }
    }

    internal NodeEntry GetNode(int nodeId)
    {
        ThrowIfDisposed();
        // A3 invariant: every node id handed to GetNode (from cursors, enumerators, child
        // chains) must resolve inside the current baseline's node buffers. An out-of-range
        // id here would mean a stale handle survived an edit commit or a chain walk
        // diverged — both are parser/reader contract bugs, so pin them in Debug builds.
        Debug.Assert(_parseResult.IsValidNodeId(nodeId),
            $"GetNode called with invalid node id {nodeId}.");
        if (nodeId < ScalarArrayEntry.HandleFlag)
        {
            return _parseResult.Nodes[nodeId];
        }
        int index = nodeId - ScalarArrayEntry.HandleFlag;
        var entry = _parseResult.ScalarElements![index];
        // A3: parent comes from the ownership runs (binary search); next sibling is the
        // implicit consecutive handle inside a run, else the sparse override. Kind uses
        // the parser-recorded side table (1B) and only falls back to a token re-scan when
        // the side table is absent or lacks this element.
        var run = TomlParseResult.FindScalarRun(_parseResult.ScalarRuns, index);
        var kinds = _parseResult.ScalarKinds;
        TomlKind? knownKind = null;
        TomlNodeFlags flags = TomlNodeFlags.None;
        if (kinds is not null && kinds.Has(index))
        {
            byte rawKind = kinds.Get(index);
            knownKind = (TomlKind)(rawKind & ScalarKindTable.KindMask);
            if ((rawKind & ScalarKindTable.EscapeFreeFlag) != 0)
            {
                flags = TomlNodeFlags.EscapeFree;
            }
        }
        return new NodeEntry
        {
            ParentId = run.Count > 0 ? run.ParentId : -1,
            NameId = -1,
            Kind = knownKind ?? TomlNodeArrays.ClassifyArrayElement(_source.AsSpan(entry.ValueStart, entry.ValueLength)),
            Flags = flags,
            ValueStart = entry.ValueStart,
            ValueLength = entry.ValueLength,
            StatementStart = entry.ValueStart,
            StatementLength = entry.ValueLength,
            FirstChildId = -1,
            NextSiblingId = _parseResult.ScalarNextSiblingId(index),
            LastChildId = -1,
        };
    }

    internal int GetArrayElementCount(int arrayId)
    {
        ThrowIfDisposed();
        return _parseResult.Arrays is not null && _parseResult.Arrays.TryGetValue(arrayId, out var index)
            ? index.Count : 0;
    }

    internal int GetArrayElementNode(int arrayId, int elementIndex)
    {
        ThrowIfDisposed();
        return _parseResult.Arrays is not null && _parseResult.Arrays.TryGetValue(arrayId, out var index)
            ? index.GetElement(this, elementIndex) : -1;
    }

    internal TomlKeyTable Keys
    {
        get
        {
            ThrowIfDisposed();
            return _parseResult.Keys;
        }
    }

    internal TomlChildIndex ChildIndex =>
        _parseResult.ChildIndex ?? throw new InvalidOperationException("Child index not built.");

    /// <summary>Direct child lookup by interned name; no array-of-tables semantics.</summary>
    internal bool TryGetChildDirect(int parentId, int nameId, out int nodeId)
        => ChildIndex.TryGetValue(parentId, nameId, out nodeId);

    /// <summary>Appends a freshly parsed node array and source as the new baseline (edit commit).</summary>
    internal void CommitNewBaseline(byte[] newSource, TomlParseResult newResult)
    {
        _source = newSource;
        _parseResult = newResult;
        _version++;
    }

    /// <summary>
    /// Releases the owned source buffer and node index. The document becomes unusable;
    /// using any handle derived from it afterwards throws <see cref="ObjectDisposedException"/>.
    /// Serialized against other mutating operations by the document monitor.
    /// </summary>
    public void Dispose()
    {
        lock (_syncRoot)
        {
            if (_disposed) return;
            ThrowIfEditing();
            _disposed = true;
            _source = Array.Empty<byte>();
            _parseResult = new TomlParseResult();
        }
    }

    private bool _disposed;

    /// <summary>Throws <see cref="ObjectDisposedException"/> once this document has been disposed.
    /// Also called from query/edit entry points that would otherwise answer from the emptied
    /// parse result (e.g. a disposed document reporting every key as missing).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ThrowIfDisposed()
    {
        if (_disposed)
        {
            ThrowDisposed();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDisposed()
        => throw new ObjectDisposedException(nameof(TomlDocument));
}
