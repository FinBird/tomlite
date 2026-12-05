using System.Text;
using Xunit;

namespace Tomlite.Tests;

[Collection("Process allocation")]
public class BindingTests
{
    public enum Mode { Off, On, ON = 2, Alias = Off }

    public sealed class Child : ITomlCodecProvider<Child>
    {
        public string Host { get; set; } = "0.0.0.0";
        public int Port { get; set; } = 8080;
        public static TomlCodec<Child> Codec { get; } = TomlCodec.ForClass<Child>()
            .Field("host", static x => x.Host, static (x, v) => x.Host = v)
            .Field("port", static x => x.Port, static (x, v) => x.Port = v).Build();
    }

    public sealed class Config : ITomlCodecProvider<Config>
    {
        public string Name { get; set; } = "default";
        public Child Server { get; set; } = new();
        public Child[] Endpoints { get; set; } = [];
        public List<Child> Workers { get; set; } = [];
        public int? Limit { get; set; }
        public Mode Mode { get; set; }
        public static TomlCodec<Config> Codec { get; } = TomlCodec.ForClass<Config>()
            .Field("name", static x => x.Name, static (x, v) => x.Name = v)
            .Table("server", static x => x.Server, static (x, v) => x.Server = v)
            .TableArray("endpoints", static x => x.Endpoints, static (x, v) => x.Endpoints = v)
            .TableList("workers", static x => x.Workers, static (x, v) => x.Workers = v)
            .Nullable("limit", static x => x.Limit, static (x, v) => x.Limit = v)
            .Enum("mode", static x => x.Mode, static (x, v) => x.Mode = v).Build();
    }

    public struct Point : ITomlCodecProvider<Point>
    {
        public int X { get; set; }
        public long Y { get; set; }
        public bool Enabled { get; set; }
        public static TomlCodec<Point> Codec { get; } = TomlCodec.ForStruct<Point>()
            .Field("x", static (in p) => p.X, static (ref p, v) => p.X = v)
            .Field("y", static (in p) => p.Y, static (ref p, v) => p.Y = v)
            .Field("enabled", static (in p) => p.Enabled, static (ref p, v) => p.Enabled = v).Build();
    }

    public struct PointContainer : ITomlCodecProvider<PointContainer>
    {
        public Point Point { get; set; }
        public Point? Optional { get; set; }
        public Point[] Points { get; set; }
        public static TomlCodec<PointContainer> Codec { get; } = TomlCodec.ForStruct<PointContainer>()
            .Table("point", static (in x) => x.Point, static (ref x, v) => x.Point = v)
            .NullableTable("optional", static (in x) => x.Optional, static (ref x, v) => x.Optional = v)
            .TableArray("points", static (in x) => x.Points, static (ref x, v) => x.Points = v).Build();
    }

    [Fact]
    public void MissingKeysKeepInitializersAndDoNotWrite()
    {
        using var doc = TomlDocument.Parse("[server]\nport = 9000\n");
        var value = doc.Read<Config>();
        Assert.Equal("default", value.Name);
        Assert.Equal("0.0.0.0", value.Server.Host);
        Assert.Equal(9000, value.Server.Port);
        Assert.Empty(value.Endpoints);
        Assert.Equal(1, doc.Version);
    }

    [Fact]
    public void DeepNullPreflightDoesNotFlushPendingOrChangeDocument()
    {
        using var doc = TomlDocument.Parse("# original\nname = 'before'\n");
        var pending = doc["pending"].AppendTable();
        pending["value"] = 12;
        int version = doc.Version;
        var value = new Config { Workers = [new Child { Host = null! }] };
        Assert.Throws<TomlException>(() => doc.Write(value));
        Assert.Equal(version, doc.Version);
        Assert.NotNull(doc.PendingElement);
        doc.DiscardPendingElement();
        Assert.Equal("# original\nname = 'before'\n", doc.ToTomlString());
    }

    [Fact]
    public void SuccessfulWriteCommitsOnceAndArrayReplacementIsIdempotent()
    {
        using var doc = TomlDocument.Parse("# preamble\n[[endpoints]]\nhost = 'old'\nport = 1\n[[endpoints]]\nhost = 'old2'\nport = 2\n[unrelated]\nkeep = true # untouched\n");
        var cfg = new Config { Name = "new", Endpoints = [new() { Host = "new-host", Port = 42 }], Workers = [new()] };
        doc.Write(cfg);
        Assert.Equal(2, doc.Version);
        var first = doc.Read<Config>();
        Assert.Single(first.Endpoints);
        Assert.Equal("new-host", first.Endpoints[0].Host);
        Assert.Equal(42, first.Endpoints[0].Port);
        doc.Write(cfg);
        Assert.Equal(3, doc.Version);
        Assert.Single(doc.Read<Config>().Endpoints);
        Assert.Contains("keep = true # untouched", doc.ToTomlString());
        cfg.Endpoints = [];
        doc.Write(cfg);
        Assert.Empty(doc.Read<Config>().Endpoints);
        Assert.Equal(TomlKind.Array, doc["endpoints"].Kind);
        cfg.Endpoints = [new()];
        doc.Write(cfg);
        Assert.Single(doc.Read<Config>().Endpoints);
    }

    public sealed class OptionalValues
    {
        public int? Number { get; set; }
        public Point? Point { get; set; }
        public string? Text { get; set; }
    }

    private static TomlCodec<OptionalValues> OptionalCodec(NullWritePolicy policy) => TomlCodec.ForClass<OptionalValues>()
        .Nullable("number", static x => x.Number, static (x, v) => x.Number = v, nullWritePolicy: policy)
        .NullableTable("point", static x => x.Point, static (x, v) => x.Point = v, nullWritePolicy: policy)
        .Optional("text", static x => x.Text, static (x, v) => x.Text = v, nullWritePolicy: policy).Build();

    [Theory]
    [InlineData(NullWritePolicy.Skip)]
    [InlineData(NullWritePolicy.Remove)]
    public void NullPolicyPreservesSurroundingComments(NullWritePolicy policy)
    {
        const string text = "# before\r\nnumber = 8 # number note\r\n# middle\r\ntext = 'hi' # text note\r\n[point] # point note\r\nx = 1\r\ny = 2\r\nenabled = true\r\n# after\r\n[other]\r\nkeep = 9\r\n";
        using var doc = TomlDocument.Parse(text);
        doc.Write(new OptionalValues(), OptionalCodec(policy));
        if (policy == NullWritePolicy.Skip) Assert.Equal(text, doc.ToTomlString());
        else
        {
            Assert.False(doc["number"].Exists);
            Assert.False(doc["point"].Exists);
            Assert.False(doc["text"].Exists);
            foreach (string comment in new[] { "# before", "# middle", "# after", "# number note", "# text note", "# point note" })
                Assert.Contains(comment, doc.ToTomlString());
            Assert.Equal(9, doc["other"]["keep"].Get<int>());
        }
    }

    [Theory]
    [InlineData("name = {}")]
    [InlineData("endpoints = 1")]
    [InlineData("server = 1")]
    [InlineData("limit = {}")]
    [InlineData("workers = ['bad']")]
    [InlineData("mode = 1")]
    public void WrongKindsThrowMismatchNotMissing(string toml)
    {
        using var doc = TomlDocument.Parse(toml);
        Assert.Throws<TomlTypeMismatchException>(() => doc.Read<Config>());
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("123")]
    [InlineData("+1")]
    [InlineData("-1")]
    [InlineData(" 123 ")]
    public void InvalidAndNumericEnumNamesAreRejected(string name)
    {
        using var doc = TomlDocument.Parse($"mode = '{name}'");
        Assert.Throws<TomlException>(() => doc.Read<Config>());
    }

    [Fact]
    public void EnumExactMatchPrecedesIgnoreCaseAndAliasesHaveCachedNames()
    {
        var codec = new TomlEnumCodec<Mode>();
        Assert.Equal(Mode.On, codec.Parse("On"));
        Assert.Equal(Mode.ON, codec.Parse("ON"));
        Assert.Equal(Mode.Off, codec.Parse("off"));
        Assert.Equal(Mode.Off, codec.Parse("Alias"));
        Assert.Equal(codec.Format(Mode.Off), codec.Format(Mode.Alias));
        Assert.Throws<TomlException>(() => codec.Format((Mode)999));
        var custom = TomlEnumCodec.Create((Mode.Off, "disabled"), (Mode.On, "enabled"));
        Assert.Equal(Mode.On, custom.Parse("ENABLED"));
        Assert.Equal("disabled", custom.Format(Mode.Off));
        Assert.Throws<TomlException>(() => custom.Parse("On"));
        Assert.Throws<ArgumentException>(() => TomlEnumCodec.Create((Mode.On, "123")));
    }

    [Fact]
    public void StructSettersAndNullableNestedStructHaveNoLostCopies()
    {
        using var doc = TomlDocument.Parse("[point]\nx=1\ny=20000000000\nenabled=true\n[optional]\nx=3\ny=4\nenabled=false\n[[points]]\nx=5\ny=6\nenabled=true\n");
        var value = doc.Read<PointContainer>();
        Assert.Equal(1, value.Point.X);
        Assert.Equal(20000000000L, value.Point.Y);
        Assert.True(value.Point.Enabled);
        Assert.Equal(3, value.Optional!.Value.X);
        Assert.Equal(4, value.Optional.Value.Y);
        Assert.Equal(5, value.Points[0].X);
        using var copy = TomlDocument.Create();
        copy.Write(value);
        var reread = copy.Read<PointContainer>();
        Assert.Equal(value.Point, reread.Point);
        Assert.Equal(value.Optional, reread.Optional);
        Assert.Equal(value.Points, reread.Points);
    }

    public sealed record ImmutableConfig
    {
        public required string Host { get; init; }
        public required int Port { get; init; }
        public Point? Position { get; init; }
    }
    private static readonly TomlCodec<ImmutableConfig> ImmutableCodec = TomlCodec.Create<ImmutableConfig>(
        static (in r) => new() { Host = r.String("host", defaultValue: "0.0.0.0"), Port = r.Int32("port"), Position = r.NullableTable<Point>("position") },
        static (in v) => { if (v.Host is null) throw new TomlException("Host is required."); },
        static (ref w, in v) => { w.Value("host", v.Host); w.Value("port", v.Port); w.Nullable("position", v.Position, Point.Codec); });

    [Fact]
    public void ImmutableRequiredRecordNeedsNoModifiedTargetOrSetsRequiredMembers()
    {
        using var doc = TomlDocument.Parse("port=80\n");
        var cfg = doc.Read(ImmutableCodec);
        Assert.Equal("0.0.0.0", cfg.Host);
        Assert.Equal(80, cfg.Port);
        doc["external"].Write(cfg with { Port = 443, Position = new Point { X = 4, Y = 5 } }, ImmutableCodec);
        var roundTrip = doc["external"].Read(ImmutableCodec);
        Assert.Equal(443, roundTrip.Port);
        Assert.Equal(4, roundTrip.Position!.Value.X);
    }

    public sealed class Cycle : ITomlCodecProvider<Cycle>
    {
        public int Value { get; set; }
        public Cycle? Next { get; set; }
        public static TomlCodec<Cycle> Codec { get; } = TomlCodec.ForClass<Cycle>()
            .Field("value", static x => x.Value, static (x, v) => x.Value = v)
            .OptionalTable("next", static x => x.Next, static (x, v) => x.Next = v).Build();
    }

    [Fact]
    public void CyclesAndOverdeepReadAreControlledAndAtomic()
    {
        var value = new Cycle();
        value.Next = value;
        using var doc = TomlDocument.Parse("original=1\n");
        Assert.Throws<TomlException>(() => doc.Write(value));
        Assert.Equal("original=1\n", doc.ToTomlString());
        Assert.Equal(1, doc.Version);
        var text = new StringBuilder();
        for (int i = 1; i <= 65; i++) text.Append('[').AppendJoin('.', Enumerable.Repeat("next", i)).Append("]\nvalue=1\n");
        using var deep = TomlDocument.Parse(text.ToString(), new TomlParseOptions { MaxDepth = 256 });
        Assert.Throws<TomlException>(() => deep.Read<Cycle>());
        var root = new Cycle();
        var tail = root;
        for (int i = 0; i < 64; i++) tail = tail.Next = new Cycle { Value = i };
        using var allowed = TomlDocument.Create();
        allowed.Write(root);
        Assert.Equal(2, allowed.Version);
    }

    [Fact]
    public void WriterDepthProtectsEvenAnIncompleteCustomValidator()
    {
        var value = new WriteCycle();
        value.Next = value;
        using var doc = TomlDocument.Parse("keep=1\n");
        Assert.Throws<TomlException>(() => doc.Write(value));
        Assert.Equal("keep=1\n", doc.ToTomlString());
        Assert.Equal(1, doc.Version);
    }

    public sealed class WriteCycle : ITomlCodable<WriteCycle>
    {
        public WriteCycle? Next { get; set; }
        public static WriteCycle Read(in TomlTableReader reader) => new();
        public static void Validate(in WriteCycle value) { }
        public static void Write(ref TomlTableWriter writer, in WriteCycle value) => writer.Table("next", value.Next!);
    }

    [Fact]
    public void ReadScalarStructHasNoPerCallAllocationsAfterWarmup()
    {
        using var doc = TomlDocument.Parse("x=1\ny=2\nenabled=true");
        for (int i = 0; i < 100; i++) _ = doc.Read<Point>();
        long before = GC.GetAllocatedBytesForCurrentThread();
        long sum = 0;
        for (int i = 0; i < 1000; i++) sum += doc.Read<Point>().X;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(1000, sum);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void TransactionTablesSupportNestedArraysAndNonLastElementUpdates()
    {
        using var doc = TomlDocument.Create();
        doc.Edit(static tx =>
        {
            var root = tx.Table();
            var nested = root.Table("nested");
            nested.Value("n", 1);
            root.TableArray<Child>("endpoints", [new() { Port = 1 }, new() { Port = 2 }]);
            root.Value("after", 7);
        });
        Assert.Equal(2, doc.Version);
        doc["endpoints"][0].Write(new Child { Host = "first", Port = 3 });
        Assert.Equal(3, doc["endpoints"][0]["port"].Get<int>());
        Assert.Equal(2, doc["endpoints"][1]["port"].Get<int>());
        Assert.Equal(7, doc["after"].Get<int>());
        doc.Edit(static tx =>
        {
            var root = tx.Table();
            var nested = root.Table("nested");
            var sub = nested.Table("sub");
            sub.Value("key.with.dots", "quoted");
            nested.Value("after", 9);
        });
        Assert.Equal("quoted", doc["nested"]["sub"]["key.with.dots"].Get<string>());
        Assert.Equal(9, doc["nested"]["after"].Get<int>());
    }

    [Fact]
    public void InlineTablesRetainUnknownFieldsAndCanMixAddAndRemove()
    {
        using var doc = TomlDocument.Parse("point = { x = 1, old = true, unknown = 'keep' } # outer\n");
        doc.Edit(static tx =>
        {
            var point = tx.Table("point");
            point.Value("x", 2);
            point.Remove("old");
            var inner = point.Table("inner");
            inner.Value("n", 3);
        });
        Assert.Equal(2, doc["point"]["x"].Get<int>());
        Assert.False(doc["point"]["old"].Exists);
        Assert.Equal("keep", doc["point"]["unknown"].Get<string>());
        Assert.Equal(3, doc["point"]["inner"]["n"].Get<int>());
        Assert.Contains("# outer", doc.ToTomlString());
    }

    [Fact]
    public void FieldTypeErrorsIncludeFullPath()
    {
        using var doc = TomlDocument.Parse("[server]\nport='not an integer'\n");
        var error = Assert.Throws<TomlTypeMismatchException>(() => doc.Read<Config>());
        Assert.Equal("server.port", error.Path);
    }
}
