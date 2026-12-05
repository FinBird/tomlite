namespace Tomlite;

/// <summary>
/// Scope object for <see cref="TomlDocument.Edit"/> batch transactions. All changes are
/// staged as patches and applied atomically on commit: a candidate byte stream is built,
/// strictly re-parsed, and only then committed. On any failure the document is untouched.
/// <para>
/// Staging model: every staged change has a structured target identity (<see cref="PatchKey"/>),
/// never a separator-joined path string. Replace/remove patches for existing nodes are keyed
/// by the baseline node id, raw span patches by their absolute offset/length, and logical
/// paths (staged new keys, pending sections) by segment-by-segment comparison — so a key that
/// contains <c>\u0001</c>, <c>\u0002</c> or any other character cannot collide with a
/// different key or path.
/// </para>
/// <para>
/// Staged new keys (Add / Upsert of a missing key) are tracked per logical path for the rest
/// of the transaction: a repeated Upsert rewrites the buffered line (last write wins, one
/// line), a repeated Add throws "key already exists", and Remove cancels the buffered line.
/// All insertion lines that land at the same offset share one editable buffer and become a
/// single ordered insert patch at commit.
/// </para>
/// </summary>
public sealed partial class TomlEdit
{
    private readonly TomlDocument _doc;

    // One patch per TARGET, identified structurally (see PatchKey): existing keys resolve to
    // their baseline node id, so path/anchored writes to the same node coalesce; synthetic
    // node/span patches live in their own key kinds instead of control-character strings.
    // Every staging/cache collection below is lazily allocated on first use so a
    // replace-only or insert-only transaction pays only for the lanes it touches.
    private Dictionary<PatchKey, TomlPatch>? _patchesByTarget;

    // Insertion lines are buffered per absolute offset. Buffers stay editable until commit so
    // a repeated Upsert on a key inserted earlier in this transaction can rewrite its line.
    private List<TomlInsertBuffer>? _insertBuffers;
    private Dictionary<int, TomlInsertBuffer>? _insertBuffersByOffset;

    // Root keys and existing-table keys at EOF must precede appended section headers.
    // This leading-key lane is rendered before the header buffer at a shared offset.
    private List<TomlInsertBuffer>? _rootInsertBuffers;
    private Dictionary<int, TomlInsertBuffer>? _rootBuffersByOffset;

    // Newline style of the root lane (recorded when the lane buffer is created) so the
    // separator between root keys and an appended header matches the document style.
    private Dictionary<int, byte[]>? _rootLaneNewlines;

    // Keys inserted by this transaction (Add / Upsert on a missing key), keyed by their full
    // logical path. Drives deterministic repeated-Upsert (last wins), Add duplicate rejection
    // and Add/Upsert-then-Remove cancellation.
    private Dictionary<PatchKey, StagedInsert>? _stagedInserts;

    // The baseline is immutable while a transaction stages (patches apply only at commit), so
    // insertion planning is deterministic per parent table and is cached for the lifetime of
    // THIS transaction: the insertion point (absolute offset + newline style) per parent id
    // (0 = the root lane) and the re-emitted dotted-key prefix per parent id. K inserts into
    // the same table then cost O(K) total instead of K tail-subtree scans (or whole-document
    // first-header scans on the root lane) and K parent-chain walks. Both caches die with the
    // TomlEdit instance (one is created per Edit call), so a committed baseline can never be
    // served stale data. Allocated lazily on first insert so replace-only edits pay nothing.
    private Dictionary<int, (int At, byte[] Newline)>? _insertPointByParent;
    private Dictionary<int, string[]>? _keyPrefixByParent;

    // Scratch buffer for FindPendingAncestor prefix probes: reused across probes and calls
    // (sized up as needed) so a deep staged insert allocates no per-prefix arrays. Slots
    // beyond a probe's logical length are never read.
    private string[]? _pendingProbeScratch;

    // Number of insertion lines that are still active (headers and key lines). Lets IsEmpty
    // stay accurate after a staged insert is cancelled.
    private int _activeInsertLines;

    private List<string[]>? _pendingSections;

    // Each pending section keeps a stable tail handle in the shared EOF buffer so keys
    // staged after another header still land in their owning section.
    private Dictionary<PatchKey, (string[] Path, int Tail)>? _pendingByPath;

    // Shared end-of-file insertion buffer: EnsureSection headers and any key lines that
    // target those pending sections merge into ONE insert patch (commit-order safe).
    private TomlInsertBuffer? _eofBuffer;

    // Node-anchored key inserts (array-of-tables elements, header tables): keyed by
    // (tableNodeId, key). The baseline is immutable while staging, so a repeated insert of
    // the same key into the same element rewrites its buffered line (last write wins).
    private Dictionary<(int, string), StagedInsert>? _stagedNodeInserts;

    // Inline-table member inserts: new entries accumulate per inline node and render as
    // ONE insert patch just before the closing brace at commit (comma placement handled
    // there, against the immutable baseline content).
    private Dictionary<int, List<(string Key, byte[] Line)>>? _pendingInlineInserts;

    private Dictionary<PatchKey, TomlPatch> PatchesByTarget => _patchesByTarget ??= new();
    private Dictionary<PatchKey, StagedInsert> StagedInserts => _stagedInserts ??= new();

    internal TomlEdit(TomlDocument document)
    {
        _doc = document;
    }
}
