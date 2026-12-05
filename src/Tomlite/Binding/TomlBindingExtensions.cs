namespace Tomlite;

public sealed partial class TomlDocument
{
    public T Read<T>() where T : ITomlCodable<T>
    {
        FlushPendingElement();
        return CodableCodec<T>.Instance.ReadValue(this, 0, 0);
    }

    public T Read<T>(TomlCodec<T> codec)
    {
        ArgumentNullException.ThrowIfNull(codec);
        FlushPendingElement();
        return codec.ReadValue(this, 0, 0);
    }

    public void Write<T>(in T value) where T : ITomlCodable<T> => WriteBinding(in value, CodableCodec<T>.Instance, null);
    public void Write<T>(in T value, TomlCodec<T> codec)
    {
        ArgumentNullException.ThrowIfNull(codec);
        WriteBinding(in value, codec, null);
    }

    internal void WriteBinding<T>(in T value, TomlValueCodec<T> codec, TomlNode? target)
    {
        lock (_syncRoot)
        {
            ThrowIfDisposed();
            ThrowIfEditing();
            // Do not even resolve a node here: resolution may flush a pending append.
            // Failed preflight must leave bytes, version, and pending state untouched.
            codec.ValidateValue(in value, 0);
            var state = new BindingWriteState<T>(value, codec, target);
            Edit(in state, static (TomlEdit tx, in BindingWriteState<T> state) =>
            {
                var writer = state.Target is null ? tx.Table() : state.Target.OpenBindingWriter(tx);
                state.Codec.WriteTable(ref writer, in state.Value);
            });
        }
    }

    private readonly struct BindingWriteState<T>(T value, TomlValueCodec<T> codec, TomlNode? target)
    {
        internal readonly T Value = value;
        internal readonly TomlValueCodec<T> Codec = codec;
        internal readonly TomlNode? Target = target;
    }
}

public sealed partial class TomlNode
{
    public T Read<T>() where T : ITomlCodable<T> => ReadBinding(CodableCodec<T>.Instance);
    public T Read<T>(TomlCodec<T> codec)
    {
        ArgumentNullException.ThrowIfNull(codec);
        return ReadBinding(codec);
    }
    private T ReadBinding<T>(TomlValueCodec<T> codec)
    {
        var location = ResolveLoc();
        if (!location.Found) throw ThrowHelper.KeyNotFound(PathText);
        if (location.IsSubSpan) throw ThrowHelper.TypeMismatch(PathText, TomlKind.Table, Kind);
        return codec.ReadValue(_document, location.NodeId, 0);
    }

    public void Write<T>(in T value) where T : ITomlCodable<T>
        => _document.WriteBinding(in value, CodableCodec<T>.Instance, this);
    public void Write<T>(in T value, TomlCodec<T> codec)
    {
        ArgumentNullException.ThrowIfNull(codec);
        _document.WriteBinding(in value, codec, this);
    }

    internal TomlTableWriter OpenBindingWriter(TomlEdit transaction)
    {
        var loc = ResolveLoc();
        if (loc.Found)
        {
            if (loc.IsSubSpan) throw ThrowHelper.TypeMismatch(PathText, TomlKind.Table, Kind);
            var kind = _document.GetNode(loc.NodeId).Kind;
            if (kind is not (TomlKind.Table or TomlKind.InlineTable)) throw ThrowHelper.TypeMismatch(PathText, TomlKind.Table, kind);
            return new(transaction.OpenWriteRoot(loc.NodeId, PathSteps), 0);
        }
        if (HasElementSteps) throw ThrowHelper.KeyNotFound(PathText);
        return transaction.Table(PathSteps);
    }
}
