namespace Tomlite;

/// <summary>A statically dispatched, reflection-free TOML table contract.</summary>
public interface ITomlCodable<TSelf> where TSelf : ITomlCodable<TSelf>
{
    static abstract TSelf Read(in TomlTableReader reader);
    static abstract void Validate(in TSelf value);
    static abstract void Write(ref TomlTableWriter writer, in TSelf value);
}

/// <summary>Implements the codable contract from one cached, explicitly declared codec.</summary>
public interface ITomlCodecProvider<TSelf> : ITomlCodable<TSelf>
    where TSelf : ITomlCodecProvider<TSelf>
{
    static abstract TomlCodec<TSelf> Codec { get; }

    static TSelf ITomlCodable<TSelf>.Read(in TomlTableReader reader) => TSelf.Codec.Read(in reader);
    static void ITomlCodable<TSelf>.Validate(in TSelf value) => TSelf.Codec.Validate(in value);
    static void ITomlCodable<TSelf>.Write(ref TomlTableWriter writer, in TSelf value)
        => TSelf.Codec.Write(ref writer, in value);
}

public delegate TValue TomlGetter<T, TValue>(in T value);
public delegate void TomlSetter<T, TValue>(ref T target, TValue value);
public delegate T TomlRead<T>(in TomlTableReader reader);
public delegate void TomlValidate<T>(in T value);
public delegate void TomlWrite<T>(ref TomlTableWriter writer, in T value);
public delegate void TomlEditAction<TState>(TomlEdit transaction, in TState state);

/// <summary>TOML has no null token. Skip retains an existing key; Remove deletes it.</summary>
public enum NullWritePolicy
{
    Skip,
    Remove,
}

/// <summary>Depth-checked validation for children of hand-written codable models.</summary>
public static class TomlValidation
{
    public const int MaxDepth = 64;
    [ThreadStatic] private static int _depth;
    internal static int Depth => _depth;

    public static void Validate<T>(in T value) where T : ITomlCodable<T>
        => ValidateCodable(in value, _depth + 1);

    public static void Validate<T>(in T value, TomlCodec<T> codec)
    {
        ArgumentNullException.ThrowIfNull(codec);
        codec.ValidateValue(in value, _depth + 1);
    }

    internal static void ValidateCodable<T>(in T value, int depth) where T : ITomlCodable<T>
    {
        using var guard = Enter(depth);
        if (value is null) throw new TomlException("A non-null TOML table is required.");
        T.Validate(in value);
    }

    internal static Guard Enter(int depth)
    {
        CheckDepth(depth);
        var guard = new Guard(_depth);
        _depth = depth;
        return guard;
    }

    internal static void CheckDepth(int depth)
    {
        if (depth > MaxDepth)
            throw new TomlException($"TOML binding exceeds the maximum table depth of {MaxDepth}; check for a cycle.");
    }

    internal readonly struct Guard(int previous) : IDisposable
    {
        public void Dispose() => _depth = previous;
    }
}
