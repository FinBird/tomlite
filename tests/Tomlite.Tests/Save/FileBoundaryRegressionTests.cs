using Xunit;

namespace Tomlite.Tests;

[Collection("Process allocation")]
public class FileBoundaryRegressionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Load_RejectsOversizedFilesBeforeAllocatingTheirContents(bool async)
    {
        using var temp = new TempDirectory();
        string path = temp.File("large.toml");
        using (var file = File.Create(path)) file.SetLength(16 * 1024 * 1024);
        var options = new TomlParseOptions { MaxFileSize = 1024 };
        long before = GC.GetTotalAllocatedBytes(precise: true);
        if (async)
            await Assert.ThrowsAsync<TomlResourceLimitException>(() => TomlDocument.LoadAsync(path, options));
        else
            Assert.Throws<TomlResourceLimitException>(() => TomlDocument.Load(path, options));
        long allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        Assert.True(allocated < 1024 * 1024, $"Allocated {allocated} bytes for an input limited to 1024 bytes.");
    }

    [Fact]
    public async Task LoadAsync_PinsTheOriginalPathAcrossWorkingDirectoryChanges()
    {
        using var temp = new TempDirectory();
        string a = temp.File("A");
        string b = temp.File("B");
        Directory.CreateDirectory(a);
        Directory.CreateDirectory(b);
        string first = Path.Combine(a, "config.toml");
        string second = Path.Combine(b, "config.toml");
        string source = "x = 1\n#" + new string(' ', 4 * 1024 * 1024);
        File.WriteAllText(first, source);
        File.WriteAllText(second, source);
        var stamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(first, stamp);
        File.SetLastWriteTimeUtc(second, stamp);
        string originalDirectory = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = a;
            // On macOS, setting CurrentDirectory canonicalizes /var -> /private/var; capture what LoadAsync resolves against.
            string expectedPinned = Path.GetFullPath("config.toml");
            var loading = TomlDocument.LoadAsync("config.toml", new() { MaxFileSize = -1 });
            Environment.CurrentDirectory = b;
            using var doc = await loading;
            Assert.True(TomlFileBaselineStore.TryGet(doc, out var baseline));
            Assert.Equal(expectedPinned, baseline.Path);
            doc["x"] = 99L;
            await doc.SaveAsync();
            Assert.Equal("x = 99", File.ReadLines(first).First());
            Assert.Equal("x = 1", File.ReadLines(second).First());
        }
        finally
        {
            Environment.CurrentDirectory = originalDirectory;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task AtomicSave_SupportsLongTargetNames(int entryPoint)
    {
        using var temp = new TempDirectory();
        string path = temp.File(new string('a', 235) + ".toml");
        File.WriteAllText(path, "x = 1\n");
        using var doc = TomlDocument.Load(path);
        doc["x"] = 2L;
        switch (entryPoint)
        {
            case 0: doc.Save(); break;
            case 1: await doc.SaveAsync(); break;
            case 2: doc.SaveAtomic(path); break;
            case 3: await doc.SaveAtomicAsync(path); break;
        }
        Assert.Equal("x = 2\n", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(temp.Path));
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 6, 6)]
    [InlineData(2, 6, 6)]
    [InlineData(2, 6, -1)]
    [InlineData(10, 6, 10)]
    [InlineData(6, 6, 6)]
    [InlineData(1, 600, 600)]
    public async Task BoundedReads_HandleGrowthShrinkageShortReadsAndExactLimits(int initialLength, int actualLength, long limit)
    {
        byte[] content = Enumerable.Range(0, actualLength).Select(i => (byte)i).ToArray();
        using var sync = new SnapshotLengthStream(content, initialLength);
        Assert.Equal(content, TomlFile.ReadBytes(sync, limit));
        using var async = new SnapshotLengthStream(content, initialLength);
        Assert.Equal(content, await TomlFile.ReadBytesAsync(async, limit, CancellationToken.None));
    }

    [Theory]
    [InlineData(0, 1, 0, 1)]
    [InlineData(2, 1025, 1024, 1025)]
    [InlineData(1025, 1025, 1024, 0)]
    public async Task BoundedReads_RejectOversizedSnapshotsAndGrowth(int initialLength, int actualLength, long limit, long expectedRead)
    {
        byte[] content = new byte[actualLength];
        using var sync = new SnapshotLengthStream(content, initialLength);
        Assert.Throws<TomlResourceLimitException>(() => TomlFile.ReadBytes(sync, limit));
        Assert.Equal(expectedRead, sync.Position);
        using var async = new SnapshotLengthStream(content, initialLength);
        await Assert.ThrowsAsync<TomlResourceLimitException>(() => TomlFile.ReadBytesAsync(async, limit, CancellationToken.None));
        Assert.Equal(expectedRead, async.Position);
    }

    [Fact]
    public async Task BoundedReadAsync_ObservesCancellationBetweenReads()
    {
        using var cancellation = new CancellationTokenSource();
        using var stream = new SnapshotLengthStream(new byte[16], 16) { CancelAfterRead = cancellation };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TomlFile.ReadBytesAsync(stream, 16, cancellation.Token));
        Assert.Equal(3L, stream.Position);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void SaveInsideEdit_IsRejectedWithoutChangingFileOrBaseline(int entryPoint)
    {
        using var temp = new TempDirectory();
        string path = temp.File("config.toml");
        const string source = "x = 1\n";
        File.WriteAllText(path, source);
        using var doc = TomlDocument.Load(path);
        Assert.True(TomlFileBaselineStore.TryGet(doc, out var baseline));
        int version = doc.Version;
        doc.Edit(tx =>
        {
            tx.Set(["x"], 2L);
            Assert.Throws<InvalidOperationException>(() =>
            {
                switch (entryPoint)
                {
                    case 0: doc.Save(); break;
                    case 1: doc.Save(path); break;
                    case 2: doc.SaveAtomic(path); break;
                    case 3: doc.SaveAsync().GetAwaiter().GetResult(); break;
                    case 4: doc.SaveAtomicAsync(path).GetAwaiter().GetResult(); break;
                }
            });
            Assert.Equal(source, File.ReadAllText(path));
            Assert.Equal(version, doc.Version);
            Assert.True(TomlFileBaselineStore.TryGet(doc, out var after));
            Assert.Same(baseline, after);
        });
        Assert.Equal(2L, doc["x"].Get<long>());
        doc.Save();
        Assert.Equal("x = 2\n", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(temp.Path));
    }

    // A fixed length snapshot plus short reads makes growth/shrinkage deterministic,
    // without relying on filesystem timing or weakening production file sharing.
    private sealed class SnapshotLengthStream(byte[] content, long initialLength) : MemoryStream(content)
    {
        public CancellationTokenSource? CancelAfterRead { get; init; }
        public override long Length => initialLength;

        public override int Read(Span<byte> buffer)
        {
            int read = base.Read(buffer[..Math.Min(buffer.Length, 3)]);
            CancelAfterRead?.Cancel();
            return read;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }
    }

    [Fact]
    public async Task Load_RespectsZeroDisabledAndExactLimitsAndCancellation()
    {
        using var temp = new TempDirectory();
        string path = temp.File("config.toml");
        File.WriteAllBytes(path, []);
        using (var empty = TomlDocument.Load(path, new() { MaxFileSize = 0 }))
            Assert.Equal("", empty.ToTomlString());
        File.WriteAllText(path, "x = 1\n");
        using (var exact = await TomlDocument.LoadAsync(path, new() { MaxFileSize = 6 }))
            Assert.Equal(1L, exact["x"].Get<long>());
        using (var unlimited = TomlDocument.Load(path, new() { MaxFileSize = -1 }))
            Assert.Equal(1L, unlimited["x"].Get<long>());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TomlDocument.LoadAsync(path, cancellationToken: cancellation.Token));
    }
}
