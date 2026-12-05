namespace Tomlite;

/// <summary>Composable adapters for optional fields and collection element mappings.</summary>
public static class TomlValueCodec
{
    public static TomlValueCodec<T[]> Array<T>(TomlValueCodec<T>? elementCodec = null)
        => new ArrayCodec<T>(elementCodec ?? ScalarCodecCache<T>.Instance);
    public static TomlValueCodec<List<T>> List<T>(TomlValueCodec<T>? elementCodec = null)
        => new ListCodec<T>(elementCodec ?? ScalarCodecCache<T>.Instance);
    public static TomlValueCodec<T?> Nullable<T>(TomlValueCodec<T>? codec = null, NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where T : struct
        => new NullableCodec<T>(codec ?? ScalarCodecCache<T>.Instance, nullWritePolicy);
    public static TomlValueCodec<T?> Optional<T>(TomlValueCodec<T> codec, NullWritePolicy nullWritePolicy = NullWritePolicy.Skip) where T : class
    {
        ArgumentNullException.ThrowIfNull(codec);
        return new OptionalReferenceCodec<T>(codec, nullWritePolicy);
    }
    public static TomlValueCodec<T> Codable<T>() where T : ITomlCodable<T> => CodableCodec<T>.Instance;
}
