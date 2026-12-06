using System.Buffers;

namespace Tomlite;

/// <summary>
/// Edit-commit side of <see cref="TomlDocument"/>.
/// </summary>
/// <remarks>
/// Editing contract: every edit is a full re-parse — <c>TomlEdit → TomlPatchWriter.Apply →
/// TomlParser.TryParse → CommitNewBaseline</c>. The published baseline is therefore always
/// rebuilt as one internally consistent unit (nodes, scalar element buffer, kind table,
/// PureScalarRun ownership runs, sibling overrides), which is the prerequisite for the
/// "consecutive scalar handle = same run" sibling derivation in <see cref="TomlArrayIndex"/>
/// and for trusted decode via <c>IsBaselineValidated</c>. In-place mutation of any single
/// structure without re-running the builder is a contract violation.
/// </remarks>
public sealed partial class TomlDocument
{
    private bool _editInProgress;

    internal void ThrowIfEditing()
    {
        if (_editInProgress)
        {
            throw new InvalidOperationException("Cannot modify a document inside its Edit callback; use the supplied TomlEdit instead.");
        }
    }

    /// <summary>Begins a batch edit transaction; commits atomically when the delegate returns normally.
    /// Re-throws (and leaves the document unchanged) when the delegate or the commit fails.
    /// Transactions from concurrent threads are serialized by the document monitor; the
    /// delegate itself runs under the lock, so it must not call back into APIs that block
    /// on other threads' completion. Mutations of this document inside the delegate must
    /// use the supplied transaction; reentrant writes and disposal throw InvalidOperationException.</summary>
    public void Edit(Action<TomlEdit> editAction)
    {
        ArgumentNullException.ThrowIfNull(editAction);
        Edit(editAction, static (TomlEdit tx, in Action<TomlEdit> action) => action(tx));
    }

    /// <summary>State-passing batch edit; a cached static callback needs no per-call closure.</summary>
    public void Edit<TState>(in TState state, TomlEditAction<TState> editAction)
    {
        ArgumentNullException.ThrowIfNull(editAction);

        lock (_syncRoot)
        {
            // A disposed document has an emptied parse result; without this guard every staged
            // path would resolve as missing (KeyNotFound) instead of reporting the real problem.
            ThrowIfDisposed();
            ThrowIfEditing();

            // A pending AppendTable element must land before any other transaction: its staged
            // lines are computed against the current baseline and would misalign otherwise.
            FlushPendingElement();

            _editInProgress = true;
            try
            {
                var tx = new TomlEdit(this);
                editAction(tx, in state);
                tx.CompleteTableWrites();

                if (tx.IsEmpty)
                {
                    tx.ResolvePendingSections(this);
                    return;
                }

                var sorted = tx.BuildSortedPatches();
                var newResult = TomlPatchWriter.Apply(_source, sorted, _parseOptions, out var newSource);
                CommitNewBaseline(newSource, newResult);

                tx.ResolvePendingSections(this);
            }
            finally
            {
                _editInProgress = false;
            }
        }
    }

    /// <summary>
    /// Stages edits via <see cref="TomlEdit"/> and streams the resulting UTF-8 TOML bytes directly
    /// into <paramref name="writer"/> without mutating the document baseline or running a second full
    /// re-parse. Use <see cref="Edit"/> when subsequent queries on this document must see the edits.
    /// </summary>
    public void EditTo(IBufferWriter<byte> writer, Action<TomlEdit> editAction)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(editAction);
        EditTo(writer, editAction, static (TomlEdit tx, in Action<TomlEdit> action) => action(tx));
    }

    /// <summary>
    /// State-passing variant of <see cref="EditTo(IBufferWriter{byte}, Action{TomlEdit})"/>.
    /// </summary>
    public void EditTo<TState>(IBufferWriter<byte> writer, in TState state, TomlEditAction<TState> editAction)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(editAction);

        lock (_syncRoot)
        {
            ThrowIfDisposed();
            ThrowIfEditing();
            FlushPendingElement();

            _editInProgress = true;
            try
            {
                var tx = new TomlEdit(this);
                editAction(tx, in state);
                tx.CompleteTableWrites();

                if (tx.IsEmpty)
                {
                    writer.Write(_source);
                    return;
                }

                var sorted = tx.BuildSortedPatches();
                TomlPatchWriter.MergeTo(_source, sorted, writer);
            }
            finally
            {
                _editInProgress = false;
            }
        }
    }

    /// <summary>
    /// Stages edits via <see cref="TomlEdit"/> and returns the merged UTF-8 TOML byte array without
    /// mutating the document baseline or running a second full re-parse.
    /// </summary>
    public byte[] EditToUtf8Bytes(Action<TomlEdit> editAction)
    {
        ArgumentNullException.ThrowIfNull(editAction);
        return EditToUtf8Bytes(editAction, static (TomlEdit tx, in Action<TomlEdit> action) => action(tx));
    }

    /// <summary>
    /// State-passing variant of <see cref="EditToUtf8Bytes(Action{TomlEdit})"/>.
    /// </summary>
    public byte[] EditToUtf8Bytes<TState>(in TState state, TomlEditAction<TState> editAction)
    {
        ArgumentNullException.ThrowIfNull(editAction);

        lock (_syncRoot)
        {
            ThrowIfDisposed();
            ThrowIfEditing();
            FlushPendingElement();

            _editInProgress = true;
            try
            {
                var tx = new TomlEdit(this);
                editAction(tx, in state);
                tx.CompleteTableWrites();

                if (tx.IsEmpty)
                {
                    return (byte[])_source.Clone();
                }

                var sorted = tx.BuildSortedPatches();
                return TomlPatchWriter.MergeOnly(_source, sorted);
            }
            finally
            {
                _editInProgress = false;
            }
        }
    }
}
