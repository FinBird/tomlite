using System.Collections.Concurrent;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Write-path synchronization: mutating operations are serialized internally by the
/// document monitor, so concurrent writers no longer corrupt state. Application-level
/// read-modify-write sequences still need caller coordination (documented contract).
/// </summary>
public class ThreadSafetyTests
{
    [Fact]
    public void ConcurrentRootKeyWriters_AllWritesLand()
    {
        using var doc = TomlDocument.Parse("base = 0\n");
        const int writers = 8;
        const int keysPerWriter = 25;

        Parallel.For(0, writers, w =>
        {
            for (int i = 0; i < keysPerWriter; i++)
            {
                doc[$"w{w}_k{i}"] = w * 1000 + i;
            }
        });

        // Version starts at 1 and increments once per committed write; every key is unique,
        // so exactly writers * keysPerWriter commits must have landed.
        Assert.Equal(1 + writers * keysPerWriter, doc.Version);
        for (int w = 0; w < writers; w++)
        {
            for (int i = 0; i < keysPerWriter; i++)
            {
                Assert.Equal(w * 1000 + i, doc.Get<int>($"w{w}_k{i}"));
            }
        }
    }

    [Fact]
    public void ConcurrentMixedWriters_DocumentStaysValid()
    {
        using var doc = TomlDocument.Parse("[t]\nx = 1\n\n[[arr]]\nname = \"a\"\n");

        // The element cursor must be constructed BEFORE the writers start: this[int]
        // resolves lock-free, and the documented read-write coordination contract
        // (docs/API.md) puts uncoordinated reads during concurrent writes on the
        // caller. Key-path construction (doc["t"]) is pure path and needs no such
        // hoisting; each write below re-resolves under the document monitor.
        var arrElement = doc["arr"][0];

        var errors = new ConcurrentQueue<Exception>();

        Parallel.For(0, 6, w =>
        {
            try
            {
                for (int i = 0; i < 20; i++)
                {
                    switch (w % 3)
                    {
                        case 0:
                            doc[$"flat_{w}_{i}"] = i;
                            break;
                        case 1:
                            doc["t"][$"x_{w}_{i}"] = (long)i;
                            break;
                        default:
                            arrElement[$"m_{w}_{i}"] = i;   // anchored inserts into the element
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                errors.Enqueue(ex);
            }
        });

        Assert.True(errors.IsEmpty, $"unexpected failures: {string.Join("; ", errors)}");

        // The document must still be a fully valid TOML document with every write present.
        byte[] canonical = doc.ToUtf8Bytes(TomlWriteMode.Canonical);
        using var reloaded = TomlDocument.Parse(canonical);
        for (int w = 0; w < 6; w++)
        {
            for (int i = 0; i < 20; i++)
            {
                switch (w % 3)
                {
                    case 0:
                        Assert.True(reloaded.ContainsKey($"flat_{w}_{i}"));
                        break;
                    case 1:
                        Assert.True(reloaded["t"].ContainsKey($"x_{w}_{i}"));
                        break;
                    default:
                        Assert.True(reloaded["arr"][0].ContainsKey($"m_{w}_{i}"));
                        break;
                }
            }
        }
    }

    [Fact]
    public void ReaderFlush_DoesNotRaceWithPendingStaging()
    {
        using var doc = TomlDocument.Parse("base = 0\n");

        // Stage the FULL element first (still pending), then let concurrent readers hit
        // the flush path: they serialize on the monitor and observe the whole element.
        var element = doc["servers"].AppendTable();
        for (int i = 0; i < 10; i++)
        {
            element[$"k{i}"] = i;
        }

        int seen = 0;
        Parallel.For(0, 8, _ =>
        {
            // Container Count = element count (1); the element's own key count is 10.
            if (doc["servers"].Count == 1 && doc["servers"][^1].Count == 10)
            {
                Interlocked.Increment(ref seen);
            }
        });

        Assert.Equal(1, doc["servers"].Count);
        Assert.Equal(10, doc["servers"][^1].Count);
        Assert.Equal(8, seen);
    }

    [Fact]
    public void ReaderFlush_FailedCommitRemainsVisibleToAllReaders()
    {
        using var doc = TomlDocument.Parse("base = 0\n", new TomlParseOptions { MaxNodeCount = 5 });
        var element = doc["servers"].AppendTable();
        for (int i = 0; i < 10; i++)
            element[$"k{i}"] = i;

        Parallel.For(0, 32, _ =>
            Assert.Throws<TomlResourceLimitException>(() => doc["servers"].Count));

        doc.DiscardPendingElement();
        Assert.Equal(0L, doc["base"].Get<long>());
    }

    [Fact]
    public void ConcurrentSaveAtomic_ToDistinctPaths_WritesExactBytes()
    {
        using var doc = TomlDocument.Parse("# kept\n[a]\n  x = 1\n");
        byte[] expected = doc.ToUtf8Bytes(TomlWriteMode.Preserve);

        string dir = Path.Combine(Path.GetTempPath(), $"tomlite-thr-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var options = new TomlSaveOptions { ConflictPolicy = TomlConflictPolicy.Overwrite };
            Parallel.For(0, 4, i =>
            {
                doc.SaveAtomic(Path.Combine(dir, $"out{i}.toml"), options);
            });

            for (int i = 0; i < 4; i++)
            {
                TestUtil.AssertBytesEqual(expected, File.ReadAllBytes(Path.Combine(dir, $"out{i}.toml")));
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task DisposeDuringConcurrentEdits_OnlyThrowsDisposed()
    {
        var doc = TomlDocument.Parse("base = 0\n");
        var unexpected = new ConcurrentQueue<Exception>();

        var writer = Task.Run(() =>
        {
            for (int i = 0; i < 200; i++)
            {
                try
                {
                    doc[$"k{i}"] = i;
                }
                catch (ObjectDisposedException)
                {
                    return; // legitimate once Dispose wins the race
                }
                catch (Exception ex)
                {
                    unexpected.Enqueue(ex);
                    return;
                }
            }
        });

        Thread.Sleep(5);
        doc.Dispose();
        await writer;

        Assert.True(unexpected.IsEmpty, $"unexpected failures: {string.Join("; ", unexpected)}");
        doc.Dispose(); // idempotent
    }
}
