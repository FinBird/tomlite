using Xunit;

namespace Tomlite.Tests;

public class BindingMatrixTests
{
    public sealed class Matrix<T> where T : struct
    {
        public T Scalar { get; set; }
        public T? Optional { get; set; }
        public T[] Array { get; set; } = [];
        public List<T> List { get; set; } = [];
    }

    private static void RoundTrip<T>(T sample, TomlValueCodec<T>? adapter = null) where T : struct
    {
        var codec = TomlCodec.ForClass<Matrix<T>>()
            .Field("scalar", static x => x.Scalar, static (x, v) => x.Scalar = v, adapter)
            .Nullable("optional", static x => x.Optional, static (x, v) => x.Optional = v, adapter)
            .Array("array", static x => x.Array, static (x, v) => x.Array = v, adapter)
            .List("list", static x => x.List, static (x, v) => x.List = v, adapter).Build();
        var source = new Matrix<T> { Scalar = sample, Optional = sample, Array = [sample, sample], List = [sample] };
        using var doc = TomlDocument.Create();
        doc.Write(source, codec);
        Assert.Equal(2, doc.Version);
        var actual = doc.Read(codec);
        Assert.Equal(source.Scalar, actual.Scalar);
        Assert.Equal(source.Optional, actual.Optional);
        Assert.Equal(source.Array, actual.Array);
        Assert.Equal(source.List, actual.List);
        using var missing = TomlDocument.Parse("");
        Assert.Null(missing.Read(codec).Optional);
    }

    [Fact]
    public void AllScalarAndNullableCollectionKindsRoundTrip()
    {
        RoundTrip(true);
        RoundTrip(int.MinValue);
        RoundTrip(long.MaxValue);
        RoundTrip(1.25f);
        RoundTrip(-2.5);
        RoundTrip(float.PositiveInfinity);
        RoundTrip(double.NegativeInfinity);
        RoundTrip(float.NaN);
        RoundTrip(double.NaN);
    }

    [Fact]
    public void AllEightDateTimeKindsAndNullableCollectionsRoundTrip()
    {
        RoundTrip(new DateOnly(2026, 12, 6));
        RoundTrip(new TimeOnly(12, 3, 4).Add(TimeSpan.FromTicks(1234567)));
        RoundTrip(new DateTime(2026, 12, 6, 12, 3, 4).AddTicks(1234567));
        RoundTrip(new DateTimeOffset(2026, 12, 6, 12, 3, 4, TimeSpan.FromHours(5.5)).AddTicks(1234567));
        var date = new TomlLocalDate(2026, 12, 6);
        var time = new TomlLocalTime(12, 3, 4, 123456789);
        RoundTrip(date);
        RoundTrip(time);
        RoundTrip(new TomlLocalDateTime(date, time));
        RoundTrip(new TomlOffsetDateTime(date, time, -90));
        RoundTrip(new TomlOffsetDateTime(date, time, 0, isUtc: true));
    }

    private enum Mode : ulong { A = 1, B = ulong.MaxValue }
    [Fact]
    public void EnumAndNullableEnumCollectionsUseExplicitOrDefaultCachedMaps()
    {
        RoundTrip(Mode.B, TomlEnumCodec<Mode>.Default);
        RoundTrip(Mode.A, TomlEnumCodec.Create((Mode.A, "a-value"), (Mode.B, "b-value")));
    }

    public sealed class Strings
    {
        public string Scalar { get; set; } = "";
        public string[] Array { get; set; } = [];
        public List<string> List { get; set; } = [];
        public int[]? OptionalArray { get; set; }
    }
    private static readonly TomlCodec<Strings> StringCodec = TomlCodec.ForClass<Strings>()
        .Field("scalar", static x => x.Scalar, static (x, v) => x.Scalar = v)
        .Array("array", static x => x.Array, static (x, v) => x.Array = v)
        .List("list", static x => x.List, static (x, v) => x.List = v)
        .Optional("optional", static x => x.OptionalArray, static (x, v) => x.OptionalArray = v,
            TomlValueCodec.Array<int>(), NullWritePolicy.Remove).Build();

    [Fact]
    public void StringsAndOptionalCollectionsRoundTripAndValidateEveryElement()
    {
        var value = new Strings { Scalar = "quote: \" \n Unicode: 雪", Array = ["a", "b"], List = ["c"], OptionalArray = [1, 2] };
        using var doc = TomlDocument.Create();
        doc.Write(value, StringCodec);
        var actual = doc.Read(StringCodec);
        Assert.Equal(value.Scalar, actual.Scalar);
        Assert.Equal(value.Array, actual.Array);
        Assert.Equal(value.List, actual.List);
        Assert.Equal(value.OptionalArray, actual.OptionalArray);
        value.OptionalArray = null;
        doc.Write(value, StringCodec);
        Assert.False(doc["optional"].Exists);
        string before = doc.ToTomlString();
        int version = doc.Version;
        value.Array = ["okay", null!];
        Assert.Throws<TomlException>(() => doc.Write(value, StringCodec));
        Assert.Equal(before, doc.ToTomlString());
        Assert.Equal(version, doc.Version);
        value.Array = null!;
        Assert.Throws<TomlException>(() => doc.Write(value, StringCodec));
    }

    [Fact]
    public void ExternalBclDtoUsesIndependentConstructorCodec()
    {
        var codec = TomlCodec.Create<System.Net.IPEndPoint>(
            static (in r) => new(System.Net.IPAddress.Parse(r.String("host", "127.0.0.1")), r.Int32("port")),
            static (in x) => { if (x.Address is null) throw new TomlException("Address is required."); },
            static (ref w, in x) => { w.Value("host", x.Address.ToString()); w.Value("port", x.Port); });
        using var doc = TomlDocument.Parse("host='127.0.0.1'\nport=80");
        var value = doc.Read(codec);
        Assert.Equal(80, value.Port);
        value.Port = 443;
        doc.Write(value, codec);
        Assert.Equal(443, doc.Read(codec).Port);
    }

    [Fact]
    public void TransactionFailureAndCommitFailureLeaveBytesAndVersionIntact()
    {
        using var doc = TomlDocument.Parse("keep=1\n");
        Assert.Throws<InvalidOperationException>(() => doc.Edit(static tx =>
        {
            var writer = tx.Table();
            writer.Value("keep", 2);
            throw new InvalidOperationException("write failed");
        }));
        Assert.Equal("keep=1\n", doc.ToTomlString());
        Assert.Equal(1, doc.Version);
        Assert.Throws<TomlUnsupportedEditException>(() => doc.Edit(static tx =>
        {
            var writer = tx.Table();
            writer.Value("bad", new TomlLocalDate(2026, 99, 1));
        }));
        Assert.Equal("keep=1\n", doc.ToTomlString());
        Assert.Equal(1, doc.Version);
        using var limited = TomlDocument.Parse("keep=1\n", new TomlParseOptions { MaxFileSize = 32 });
        Assert.Throws<TomlResourceLimitException>(() => limited.Edit(static tx =>
        {
            var writer = tx.Table();
            writer.Value("large", new string('x', 64));
        }));
        Assert.Equal("keep=1\n", limited.ToTomlString());
        Assert.Equal(1, limited.Version);
    }

    [Fact]
    public void NestedArrayOfTablesOverwriteDoesNotAppendOrChangeSiblings()
    {
        using var doc = TomlDocument.Parse("[[groups]]\nid=1\n[[groups.items]]\nx=100\n[[groups]]\nid=2\n[[groups.items]]\nx=200\n");
        var itemCodec = TomlCodec.ForStruct<BindingTests.Point>()
            .Field("x", static (in x) => x.X, static (ref x, v) => x.X = v).Build();
        var holderCodec = TomlCodec.ForClass<Holder>()
            .TableArray("items", static x => x.Items, static (x, v) => x.Items = v, itemCodec).Build();
        var value = new Holder { Items = [new() { X = 3 }, new() { X = 4 }] };
        doc["groups"][0].Write(value, holderCodec);
        doc["groups"][0].Write(value, holderCodec);
        Assert.Equal(2, doc["groups"].Count);
        Assert.Equal(2, doc["groups"][0]["items"].Count);
        Assert.Equal(3, doc["groups"][0]["items"][0]["x"].Get<int>());
        Assert.Equal(4, doc["groups"][0]["items"][1]["x"].Get<int>());
        Assert.Equal(200, doc["groups"][1]["items"][0]["x"].Get<int>());
        Assert.Equal(1, doc["groups"][0]["id"].Get<int>());
    }

    public sealed class Holder
    {
        public BindingTests.Point[] Items { get; set; } = [];
    }
}
