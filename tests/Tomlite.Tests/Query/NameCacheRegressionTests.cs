using System.Text;
using Xunit;

namespace Tomlite.Tests;

public class NameCacheRegressionTests
{
    [Fact]
    public void RepeatedLookupInALargeKeyTableDoesNotMaterializeEveryName()
    {
        var source = new StringBuilder("root = 1\n");
        for (int i = 0; i < 6_000; i++) source.Append('k').Append(i).Append("=1\n");
        string text = source.ToString();
        string[] path = ["root"];

        using (var warmup = TomlDocument.Parse(text)) _ = ReadRepeatedly(warmup, path);
        using var doc = TomlDocument.Parse(text);
        long start = GC.GetAllocatedBytesForCurrentThread();
        long sum = ReadRepeatedly(doc, path);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;

        Assert.Equal(64L, sum);
        // The exact cache layout may change, but warming one key must not allocate
        // a second full name table (over 380 KiB here in the previous implementation).
        Assert.True(allocated < 32 * 1024, $"Warming one key allocated {allocated:N0} bytes.");

        static long ReadRepeatedly(TomlDocument doc, string[] path)
        {
            long result = 0;
            for (int i = 0; i < 64; i++) result += doc.Get<long>(path);
            return result;
        }
    }

    [Fact]
    public void ConcurrentReadersPreserveOrdinalResultsWhileLargeKeyTableWarms()
    {
        var source = new StringBuilder("hot = 1\n\"\\uFFFD\" = 2\n");
        string[] names = new string[384];
        for (int i = 0; i < names.Length; i++)
        {
            names[i] = $"k{i}";
            source.Append(names[i]).Append(" = ").Append(i + 3).Append('\n');
        }

        using var doc = TomlDocument.Parse(source.ToString());
        for (int i = 0; i < 64; i++) Assert.Equal(1L, doc.Get<long>("hot"));
        Assert.False(doc.ContainsKey("\uD800"));
        Assert.False(doc.ContainsKey("HOT"));
        Assert.Equal(2L, doc.Get<long>("\uFFFD"));

        // More distinct names than the small cache can hold, with concurrent reads
        // while the complete index is being published.
        Parallel.For(0, 8, reader =>
        {
            for (int pass = 0; pass < 4; pass++)
            {
                for (int i = reader; i < names.Length; i += 8)
                {
                    Assert.Equal(i + 3L, doc.Get<long>(names[i]));
                }
                Assert.False(doc.ContainsKey("\uD800"));
                Assert.Equal(2L, doc.Get<long>("\uFFFD"));
                Assert.Equal(1L, doc.Get<long>("hot"));
            }
        });

        doc.Dispose();
        Assert.Throws<ObjectDisposedException>(() => doc.ContainsKey("hot"));
    }
}
