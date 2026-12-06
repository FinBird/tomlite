using System.Buffers.Text;
using System.Text;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Unit tests for <see cref="TomlKeyTable"/> lookup/interning correctness, hash collision
/// safety, concurrent reader lock-free/Lock semantics, and parse allocation ceilings.
/// </summary>
[Collection("Process allocation")]
public sealed class KeyTableAndAllocationRegressionTests
{
    [Fact]
    public void InternAndLookup_HandlesBoundaryKeyLengthsAndUtf8()
    {
        var table = new TomlKeyTable(initialCapacity: 8);
        string[] keys =
        [
            "",
            "a",
            "ab",
            "abc",
            "abcd",
            "abcde",
            "abcdef",
            "abcdefg",
            "abcdefgh",
            "abcdefghi",
            "0123456789abcdef",
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
            "键",
            "🚀_emoji_key_测试",
            "mixed_ASCII_and_中文_with_longer_suffix_past_32_bytes"
        ];

        int[] ids = new int[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(keys[i]);
            ids[i] = table.Intern(utf8);
            Assert.Equal(i, ids[i]);
            Assert.Equal(ids[i], table.Intern(utf8));
        }

        Assert.Equal(keys.Length, table.Count);

        for (int i = 0; i < keys.Length; i++)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(keys[i]);
            Assert.Equal(ids[i], table.TryGetId(utf8));
            Assert.Equal(ids[i], table.TryGetId(keys[i]));
            Assert.Equal(keys[i], table.GetName(ids[i]));
            Assert.True(table.GetSpan(ids[i]).SequenceEqual(utf8));
        }

        Assert.Equal(-1, table.TryGetId("missing"u8));
        Assert.Equal(-1, table.TryGetId("missing"));
        Assert.Equal(-1, table.TryGetId("\uD800"));
    }

    [Fact]
    public void Intern_DistinguishesExact32BitHashCollisionsAndGrowsPast2000Keys()
    {
        (byte[] first, byte[] second) = FindHashCollision();
        Assert.False(first.AsSpan().SequenceEqual(second));
        Assert.Equal(TomlKeyTable.HashBytes(first), TomlKeyTable.HashBytes(second));

        var table = new TomlKeyTable();
        int idFirst = table.Intern(first);
        int idSecond = table.Intern(second);

        Assert.NotEqual(idFirst, idSecond);
        Assert.Equal(idFirst, table.Intern(first));
        Assert.Equal(idSecond, table.Intern(second));
        Assert.Equal(idFirst, table.TryGetId(first));
        Assert.Equal(idSecond, table.TryGetId(second));

        string[] bulk = new string[2_500];
        for (int i = 0; i < bulk.Length; i++)
        {
            bulk[i] = $"growth_key_{i:D4}";
            int id = table.Intern(Encoding.UTF8.GetBytes(bulk[i]));
            Assert.Equal(i + 2, id);
        }

        Assert.Equal(2_502, table.Count);
        Assert.Equal(idFirst, table.TryGetId(Encoding.UTF8.GetString(first)));
        Assert.Equal(idSecond, table.TryGetId(Encoding.UTF8.GetString(second)));

        for (int i = 0; i < bulk.Length; i += 37)
        {
            Assert.Equal(i + 2, table.TryGetId(bulk[i]));
            Assert.Equal(bulk[i], table.GetName(i + 2));
        }
    }

    [Fact]
    public async Task ConcurrentReaders_PreserveIdsAndCachedNamesWithoutRaces()
    {
        const int keyCount = 2_048;
        var table = new TomlKeyTable(initialCapacity: keyCount);
        var docBuilder = new StringBuilder(keyCount * 20);
        string[] keys = new string[keyCount];
        int[] expectedIds = new int[keyCount];

        for (int i = 0; i < keyCount; i++)
        {
            keys[i] = $"conc_{i:D4}";
            expectedIds[i] = table.Intern(Encoding.UTF8.GetBytes(keys[i]));
            docBuilder.Append(keys[i]).Append(" = ").Append(i).Append('\n');
        }

        using var doc = TomlDocument.Parse(docBuilder.ToString());
        using var startGate = new ManualResetEventSlim(false);
        Task[] tasks = new Task[8];

        for (int t = 0; t < tasks.Length; t++)
        {
            int worker = t;
            tasks[t] = Task.Run(() =>
            {
                startGate.Wait();
                for (int pass = 0; pass < 3; pass++)
                {
                    for (int i = worker; i < keyCount; i += tasks.Length)
                    {
                        string key = keys[i];
                        Assert.Equal(expectedIds[i], table.TryGetId(key));
                        Assert.Equal(key, table.GetName(expectedIds[i]));
                        Assert.Equal(i, doc[key].Get<long>());
                    }
                }
            });
        }

        startGate.Set();
        await Task.WhenAll(tasks);
    }

    [Fact]
    public void ParseAllocation_SmallConfigAndEscapedStringsStayWithinCeiling()
    {
        byte[] smallConfig =
            """
            title = "Tomlite Sample Config"
            version = 42
            enabled = true
            ratio = 3.14159

            [server]
            host = "127.0.0.1"
            port = 8080
            workers = 16
            tls = false

            [database]
            dsn = "postgres://localhost:5432/app"
            pool_size = 32
            timeout_ms = 2500

            [[routes]]
            path = "/health"
            method = "GET"

            [[routes]]
            path = "/items"
            method = "POST"
            """u8.ToArray();

        var escapedBuilder = new StringBuilder(130_000);
        for (int i = 0; i < 1_650; i++)
        {
            escapedBuilder.Append("item_").Append(i)
                .Append(" = \"line\\n\\t\\\"").Append(i)
                .Append("\\\\end_").Append(i % 97).Append("\"\n");
        }
        byte[] escapedStrings = Encoding.UTF8.GetBytes(escapedBuilder.ToString());

        for (int w = 0; w < 8; w++)
        {
            using var d1 = TomlDocument.Parse(smallConfig);
            using var d2 = TomlDocument.Parse(escapedStrings);
        }

        long smallMinAlloc = MeasureMinAllocatedBytes(smallConfig, runs: 8);
        long escapedMinAlloc = MeasureMinAllocatedBytes(escapedStrings, runs: 5);

        Assert.True(
            smallMinAlloc <= 16 * 1024,
            $"small_config Parse allocated {smallMinAlloc:N0} bytes (expected <= 16,384).");
        Assert.True(
            escapedMinAlloc <= 1_024 * 1024,
            $"escaped_strings (1,650 entries) Parse allocated {escapedMinAlloc:N0} bytes (expected <= 1,048,576).");

        static long MeasureMinAllocatedBytes(byte[] utf8, int runs)
        {
            long min = long.MaxValue;
            for (int i = 0; i < runs; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                using var doc = TomlDocument.Parse(utf8);
                long delta = GC.GetAllocatedBytesForCurrentThread() - before;
                if (delta < min) min = delta;
            }
            return min;
        }
    }

    [Fact]
    public void InternSourceSlice_DeduplicatesZeroCopySlicesAndArenaKeys()
    {
        byte[] source = "alpha = 1\nbeta = 2\n\"alpha\" = 3\n\"es\\nc\" = 4\n"u8.ToArray();
        var table = new TomlKeyTable(source, initialCapacity: 4);

        int idAlpha = table.InternSourceSlice(0, 5);
        int idBeta = table.InternSourceSlice(10, 4);
        int idAlphaQuoted = table.InternSourceSlice(20, 5);
        int idEscaped = table.Intern("es\nc"u8);

        Assert.Equal(idAlpha, idAlphaQuoted);
        Assert.Equal(0, idAlpha);
        Assert.Equal(1, idBeta);
        Assert.Equal(2, idEscaped);
        Assert.Equal(3, table.Count);

        Assert.Equal(idAlpha, table.Intern("alpha"u8));
        Assert.Equal(idEscaped, table.TryGetId("es\nc"));
        Assert.Equal("alpha", table.GetName(idAlpha));
        Assert.Equal("es\nc", table.GetName(idEscaped));
        Assert.True(table.GetSpan(idAlpha).SequenceEqual("alpha"u8));
        Assert.True(table.GetSpan(idEscaped).SequenceEqual("es\nc"u8));
    }

    [Fact]
    public void TomlChildIndex_HandlesRootZeroKeyGrowthAndEnsureCapacity()
    {
        var empty = new TomlChildIndex();
        Assert.False(empty.TryGetValue(0, 0, out _));
        Assert.False(empty.TryGetValue(-1, -1, out _));
        Assert.Equal(0, empty.EnsureCapacity(0));

        empty.Set(0, 0, 7);
        Assert.True(empty.TryGetValue(0, 0, out int rootVal));
        Assert.Equal(7, rootVal);
        Assert.True(empty.TryGetValue(TomlParseResult.MakeKey(0, 0), out rootVal));
        Assert.Equal(7, rootVal);

        // Overwrite updates existing slot cleanly (array-of-tables latest child semantics).
        empty.Set(0, 0, 9);
        Assert.Equal(1, empty.Count);
        Assert.True(empty.TryGetValue(0, 0, out rootVal));
        Assert.Equal(9, rootVal);

        var grown = new TomlChildIndex(initialCapacity: 8);
        for (int i = 1; i <= 500; i++)
        {
            grown.Set(i / 4, i, i * 10);
        }
        Assert.Equal(500, grown.Count);
        Assert.True(grown.EnsureCapacity(0) >= 512);
        for (int i = 1; i <= 500; i++)
        {
            Assert.True(grown.TryGetValue(i / 4, i, out int resolved));
            Assert.Equal(i * 10, resolved);
        }
    }

    [Fact]
    public void EscapeFreeFlags_TrackStringEscapesAcrossDocumentAndScalarArrays()
    {
        const string input =
            "plain_basic = \"hello world\"\n" +
            "escaped_basic = \"hello\\nworld\"\n" +
            "plain_lit = 'lit\\path'\n" +
            "plain_multi = \"\"\"\nline one\nline two\"\"\"\n" +
            "escaped_multi = \"\"\"\nline\\none\nline two\"\"\"\n" +
            "arr = [\"ok\", \"bad\\t\", 'raw\\\\s']\n";

        using var doc = TomlDocument.Parse(input);
        var root = doc.Root;

        static TomlNodeFlags FlagsOf(TomlDocument d, params string[] path)
        {
            int nodeId = 0;
            foreach (string seg in path)
            {
                int nameId = d.Keys.TryGetId(seg);
                Assert.True(nameId >= 0);
                Assert.True(d.TryGetChildDirect(nodeId, nameId, out nodeId));
            }
            return d.GetNode(nodeId).Flags;
        }

        Assert.True((FlagsOf(doc, "plain_basic") & TomlNodeFlags.EscapeFree) != 0);
        Assert.True((FlagsOf(doc, "escaped_basic") & TomlNodeFlags.EscapeFree) == 0);
        Assert.True((FlagsOf(doc, "plain_lit") & TomlNodeFlags.EscapeFree) != 0);
        Assert.True((FlagsOf(doc, "plain_multi") & TomlNodeFlags.EscapeFree) != 0);
        Assert.True((FlagsOf(doc, "escaped_multi") & TomlNodeFlags.EscapeFree) == 0);

        Assert.Equal("hello world", root["plain_basic"].Get<string>());
        Assert.Equal("hello\nworld", root["escaped_basic"].Get<string>());
        Assert.Equal("lit\\path", root["plain_lit"].Get<string>());
        Assert.Equal("line one\nline two", root["plain_multi"].Get<string>());
        Assert.Equal("line\none\nline two", root["escaped_multi"].Get<string>());

        int arrId = doc.ChildIndex.TryGetValue(0, doc.Keys.TryGetId("arr"), out int foundArr) ? foundArr : -1;
        Assert.True(arrId >= 0);
        int e0 = doc.GetArrayElementNode(arrId, 0);
        int e1 = doc.GetArrayElementNode(arrId, 1);
        int e2 = doc.GetArrayElementNode(arrId, 2);

        Assert.True((doc.GetNode(e0).Flags & TomlNodeFlags.EscapeFree) != 0);
        Assert.True((doc.GetNode(e1).Flags & TomlNodeFlags.EscapeFree) == 0);
        Assert.True((doc.GetNode(e2).Flags & TomlNodeFlags.EscapeFree) != 0);

        Assert.Equal("ok", root["arr"][0].Get<string>());
        Assert.Equal("bad\t", root["arr"][1].Get<string>());
        Assert.Equal("raw\\\\s", root["arr"][2].Get<string>());
    }

    private static (byte[] First, byte[] Second) FindHashCollision()
    {
        var seen = new Dictionary<int, int>(16_384);
        Span<byte> buf = stackalloc byte[16];
        "k"u8.CopyTo(buf);

        for (int i = 0; i < 400_000; i++)
        {
            Utf8Formatter.TryFormat(i, buf[1..], out int written);
            int hash = TomlKeyTable.HashBytes(buf[..(1 + written)]);
            if (seen.TryGetValue(hash, out int prior) && prior != i)
            {
                return (Encoding.UTF8.GetBytes($"k{prior}"), Encoding.UTF8.GetBytes($"k{i}"));
            }
            seen.TryAdd(hash, i);
        }

        throw new Xunit.Sdk.XunitException("Failed to find a 32-bit HashBytes collision within 400,000 samples.");
    }
}
