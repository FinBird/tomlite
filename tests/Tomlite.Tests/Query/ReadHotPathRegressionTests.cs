using System.Net;
using System.Text;
using Tomlite;
using Xunit;

namespace Tomlite.Tests;

/// <summary>
/// Read hot-path regressions.
///
/// Pending AppendTable identity: a staging cursor (and every child cursor captured from
/// it) keeps addressing the element IT staged, before and after the flush that commits
/// it — never "whatever element happens to be newest now". Reads surface real values or
/// explicit exceptions; writes through a committed staging cursor throw the documented
/// InvalidOperationException; nothing silently resolves to a wrong element or Table(0).
///
/// Flat reads: <c>Get/TryGet/GetOrDefault/ContainsKey/GetRawUtf8</c> validate the
/// caller's segment span in place (identical exceptions), resolve without copying the
/// path into an array, and build rendered path text only on exception sites — successful
/// hot queries allocate nothing (verified with GC.GetAllocatedBytesForCurrentThread
/// deltas after warmup, run twice so a one-time JIT tier-up cannot fake a failure).
/// </summary>
[Collection("Process allocation")]
public class ReadHotPathRegressionTests
{
    // ==================================================================
    // Pending AppendTable: live identity of old staging cursors
    // ==================================================================

    [Fact]
    public void StagingElement_ChildCursor_ReportsRealKindAndText_AfterFlush()
    {
        using var doc = TomlDocument.Parse("");
        var entry = doc["servers"].AppendTable();
        entry["name"] = "alpha";

        _ = doc.Root.Count; // arbitrary read flushes the pending element

        var child = entry["name"]; // child of the OLD staging cursor, after commit
        Assert.Equal("alpha", child.Get<string>());
        Assert.Equal(TomlKind.String, child.Kind);
        Assert.Equal("alpha", child.ToString());
        Assert.True(child.Exists);
    }

    [Fact]
    public void StagingElement_ChildCursorCapturedBeforeFlush_KeepsIdentity()
    {
        using var doc = TomlDocument.Parse("");
        var entry = doc["servers"].AppendTable();
        var name = entry["name"];          // captured while still pending
        var tls = entry["tls"]["enabled"]; // nested staged path, captured pre-flush
        entry["name"] = "alpha";
        entry["tls"]["enabled"] = true;    // staged nested write

        _ = doc.Root.Count; // flush

        Assert.Equal("alpha", name.Get<string>());
        Assert.Equal(TomlKind.String, name.Kind);
        Assert.Equal("alpha", name.ToString());
        Assert.True(tls.Get<bool>());
        Assert.True(tls.Exists);
    }

    [Fact]
    public void StagingElement_ReportsLiveElementState()
    {
        using var doc = TomlDocument.Parse("");
        var entry = doc["servers"].AppendTable();
        entry["name"] = "alpha";
        entry["port"] = 8000;

        Assert.Equal(TomlKind.Table, entry.Kind);      // flushes and resolves the element
        Assert.Equal(2, entry.Count);
        Assert.True(entry.Exists);
        Assert.Equal("Table(2)", entry.ToString());
        Assert.Equal("alpha", entry["name"].Get<string>());
        Assert.Equal(8000, entry["port"].Get<int>());
    }

    [Fact]
    public void StagingElement_NotHijackedBySecondAppend()
    {
        using var doc = TomlDocument.Parse("");
        var first = doc["servers"].AppendTable();
        first["name"] = "alpha";

        _ = doc.Root.Count; // commit element 0

        var second = doc["servers"].AppendTable();
        second["name"] = "beta";
        _ = doc.Root.Count; // commit element 1

        // The old cursor is pinned to ITS element (index 0), not "the newest one".
        Assert.Equal("alpha", first["name"].Get<string>());
        Assert.Equal(TomlKind.String, first["name"].Kind);
        Assert.Equal("alpha", first["name"].ToString());
        Assert.Equal(1, first.Count);
        Assert.Equal("Table(1)", first.ToString());
        Assert.Equal("beta", second["name"].Get<string>());
        Assert.Equal("alpha", doc["servers"][0]["name"].Get<string>());
        Assert.Equal("beta", doc["servers"][1]["name"].Get<string>());
    }

    [Fact]
    public void StagingElement_ChildCapturedBeforeFlush_NotHijackedBySecondAppend()
    {
        using var doc = TomlDocument.Parse("");
        var first = doc["servers"].AppendTable();
        var name = first["name"];
        first["name"] = "alpha";
        _ = doc.Root.Count;

        doc["servers"].AppendTable()["name"] = "beta";
        _ = doc.Root.Count;

        Assert.Equal("alpha", name.Get<string>());
        Assert.Equal(TomlKind.String, name.Kind);
    }

    [Fact]
    public void StagingElement_IdentitySurvivesSeveralAppends()
    {
        using var doc = TomlDocument.Parse("");
        var first = doc["srv"].AppendTable();
        first["id"] = 1;
        _ = doc.Root.Count;

        for (int i = 2; i <= 5; i++)
        {
            var e = doc["srv"].AppendTable();
            e["id"] = i;
            _ = doc.Root.Count;
        }

        Assert.Equal(1, first["id"].Get<int>());
        Assert.Equal(5, doc["srv"].Count);
        Assert.Equal(5, doc["srv"][4]["id"].Get<int>());
    }

    [Fact]
    public void StagingElement_NestedContainerPath_KeepsIdentity()
    {
        using var doc = TomlDocument.Parse("[a]\n");
        var entry = doc["a"]["pool"].AppendTable();
        entry["name"] = "alpha";
        _ = doc.Root.Count;

        doc["a"]["pool"].AppendTable()["name"] = "beta";
        _ = doc.Root.Count;

        Assert.Equal("alpha", entry["name"].Get<string>());
        Assert.Equal("beta", doc["a"]["pool"][1]["name"].Get<string>());
    }

    [Fact]
    public void StagingElement_MissingChild_ThrowsKeyNotFound_NotSilentWrongValue()
    {
        using var doc = TomlDocument.Parse("");
        var entry = doc["servers"].AppendTable();
        entry["name"] = "alpha";
        _ = doc.Root.Count;

        Assert.Throws<TomlKeyNotFoundException>(() => entry["missing"].Get<string>());
        Assert.False(entry["missing"].Exists);
        Assert.False(entry["missing"].TryGet(out string? _));
    }

    [Fact]
    public void StagingElement_RewriteAfterCommit_ThrowsInvalidOperationException()
    {
        using var doc = TomlDocument.Parse("");
        var entry = doc["servers"].AppendTable();
        entry["name"] = "alpha";
        _ = doc.Root.Count;

        var ex = Assert.Throws<InvalidOperationException>(() => entry["extra"] = 1);
        Assert.Contains("already committed", ex.Message);
        // The staged element content is untouched.
        Assert.Equal("alpha", doc["servers"][0]["name"].Get<string>());
    }

    [Fact]
    public void StagingElement_FlushThroughSaveBytes_KeepsIdentity()
    {
        using var doc = TomlDocument.Parse("");
        var entry = doc["servers"].AppendTable();
        var name = entry["name"];
        entry["name"] = "alpha";

        _ = doc.ToUtf8Bytes(TomlWriteMode.Preserve); // save path flushes the pending element

        Assert.Equal("alpha", name.Get<string>());
        Assert.Contains("[[servers]]", Encoding.UTF8.GetString(doc.ToUtf8Bytes(TomlWriteMode.Preserve)));
    }

    [Fact]
    public void StagingElement_EntryLevelReads_WorkThroughOldCursor()
    {
        using var doc = TomlDocument.Parse("");
        var entry = doc["servers"].AppendTable();
        entry["name"] = "alpha";
        _ = doc.Root.Count;

        // Element-level reads through the old staging cursor resolve the committed table.
        Assert.True(entry.ContainsKey("name"));
        Assert.False(entry.ContainsKey("missing"));
        Assert.Equal("alpha", entry["name"].Get<string>());
        Assert.Equal(TomlKind.Table, entry.Kind);

        int keyCount = 0;
        foreach (var _ in entry.Keys)
        {
            keyCount++;
        }
        Assert.Equal(1, keyCount);
    }

    // ==================================================================
    // Flat reads: types, exceptions, zero-copy success path
    // ==================================================================

    [Fact]
    public void Flat_Get_NativeTypesAndParsableTargets()
    {
        using var doc = TomlDocument.Parse(
            "i = 42\nl = 9223372036854775807\nd = 3.5\nb = true\ns = \"hi\"\n" +
            "date = 1979-05-27\nldt = 1979-05-27T07:32:00\nodt = 1979-05-27T07:32:00Z\ntime = 07:32:00\n" +
            "g = \"123e4567-e89b-12d3-a456-426614174000\"\nip = \"127.0.0.1\"\nver = \"1.2.3\"\nm = 123.456\n" +
            "[deep.table]\nleaf = 9\n");

        Assert.Equal(42, doc.Get<int>("i"));
        Assert.Equal(long.MaxValue, doc.Get<long>("l"));
        Assert.Equal(3.5, doc.Get<double>("d"));
        Assert.True(doc.Get<bool>("b"));
        Assert.Equal("hi", doc.Get<string>("s"));
        Assert.Equal(new TomlLocalDate(1979, 5, 27), doc.Get<TomlLocalDate>("date"));
        Assert.Equal(new DateOnly(1979, 5, 27), doc.Get<DateOnly>("date"));
        Assert.Equal(
            new TomlLocalDateTime(new TomlLocalDate(1979, 5, 27), new TomlLocalTime(7, 32, 0)),
            doc.Get<TomlLocalDateTime>("ldt"));
        Assert.Equal(new DateTime(1979, 5, 27, 7, 32, 0), doc.Get<DateTime>("ldt"));
        Assert.Equal(
            new TomlOffsetDateTime(new TomlLocalDate(1979, 5, 27), new TomlLocalTime(7, 32, 0), 0, isUtc: true),
            doc.Get<TomlOffsetDateTime>("odt"));
        Assert.Equal(new DateTimeOffset(1979, 5, 27, 7, 32, 0, TimeSpan.Zero), doc.Get<DateTimeOffset>("odt"));
        Assert.Equal(new TomlLocalTime(7, 32, 0), doc.Get<TomlLocalTime>("time"));
        Assert.Equal(new TimeOnly(7, 32, 0), doc.Get<TimeOnly>("time"));
        Assert.Equal(Guid.Parse("123e4567-e89b-12d3-a456-426614174000"), doc.Get<Guid>("g"));
        Assert.Equal(IPAddress.Loopback, doc.Get<IPAddress>("ip"));
        Assert.Equal(new Version(1, 2, 3), doc.Get<Version>("ver"));
        Assert.Equal(123.456m, doc.Get<decimal>("m"));

        // Multi-segment paths traverse nested tables.
        Assert.Equal(9, doc.Get<int>("deep", "table", "leaf"));
    }

    [Fact]
    public void Flat_TryGet_And_GetOrDefault_ReportMissingAndTypeErrors()
    {
        using var doc = TomlDocument.Parse("i = 42\ns = \"hi\"\n");

        Assert.True(doc.TryGet(out int i, "i"));
        Assert.Equal(42, i);
        Assert.False(doc.TryGet(out string? _, "i"));        // wrong type -> false
        Assert.False(doc.TryGet(out int _, "missing"));      // missing -> false

        Assert.Equal(-1, doc.GetOrDefault(-1, "missing"));
        Assert.Equal(42, doc.GetOrDefault(-1, "i"));
        Assert.Throws<TomlTypeMismatchException>(() => doc.GetOrDefault(-1, "s")); // wrong type still throws

        Assert.True(doc.ContainsKey("i"));
        Assert.False(doc.ContainsKey("missing"));
        // Raw token text: quotes/escapes included for strings.
        Assert.Equal("\"hi\"", Encoding.UTF8.GetString(doc.GetRawUtf8("s")));
        Assert.Equal(0, doc.GetRawUtf8("missing").Length);
    }

    [Fact]
    public void Flat_Validation_ExceptionTypesAreUnchanged()
    {
        using var doc = TomlDocument.Parse("i = 42\n");

        string[] nullSegment = { "a", null! };

        Assert.Throws<ArgumentException>(() => doc.Get<int>());                    // empty path
        Assert.Throws<ArgumentException>(() => doc.TryGet(out int _, ""));         // empty segment
        Assert.Throws<ArgumentNullException>(() => doc.Get<int>(nullSegment));     // null segment
        Assert.Throws<ArgumentException>(() => doc.GetOrDefault(-1, ""));
        Assert.Throws<ArgumentNullException>(() => doc.ContainsKey(nullSegment));
        Assert.Throws<ArgumentException>(() => doc.GetRawUtf8());
        Assert.Throws<ArgumentNullException>(() => doc.TryGet(out int _, nullSegment));
    }

    [Fact]
    public void Flat_Missing_ThrowsKeyNotFoundWithTypeMismatchOnWrongKind()
    {
        using var doc = TomlDocument.Parse("s = \"hi\"\narr = [1, 2]\n");

        var missing = Assert.Throws<TomlKeyNotFoundException>(() => doc.Get<int>("nope"));
        Assert.Contains("nope", missing.Message);
        Assert.Throws<TomlTypeMismatchException>(() => doc.Get<int>("s"));
        Assert.Throws<TomlTypeMismatchException>(() => doc.Get<string>("arr"));
    }

    [Fact]
    public void Flat_IntegerOverflow_StrictThrowsAnnotated_TryReportsFalse()
    {
        using var doc = TomlDocument.Parse("big = 9223372036854775807\n");

        var overflow = Assert.Throws<TomlTypeMismatchException>(() => doc.Get<int>("big"));
        Assert.Equal("IntegerOverflow", overflow.Data["Reason"]);
        Assert.Equal(long.MaxValue, overflow.Data["Value"]);
        Assert.False(doc.TryGet(out int _, "big"));
    }

    // ==================================================================
    // ToString: single resolution, kind-dispatched rendering
    // ==================================================================

    [Fact]
    public void ToString_KindDispatchedRendering()
    {
        using var doc = TomlDocument.Parse(
            "s = \"hi\"\nn = 123\nf = 1.5\nb = true\ndate = 1979-05-27\narr = [1, 2]\nit = {x = 1}\n" +
            "[tbl]\nk = 1\n");

        Assert.Equal("hi", doc["s"].ToString());                 // string: decoded, no quotes
        Assert.Equal("123", doc["n"].ToString());                // integer: raw token
        Assert.Equal("1.5", doc["f"].ToString());
        Assert.Equal("true", doc["b"].ToString());
        Assert.Equal("1979-05-27", doc["date"].ToString());      // date: raw, lossless
        Assert.Equal("Array(2)", doc["arr"].ToString());
        Assert.Equal("InlineTable(1)", doc["it"].ToString());
        Assert.Equal("Table(1)", doc["tbl"].ToString());
        Assert.Equal(string.Empty, doc["missing"].ToString());   // missing: empty

        // Element kinds inside scalar arrays classify from the token.
        Assert.Equal("1", doc["arr"][0].ToString());
        Assert.Equal("2", doc["arr"][1].ToString());

        // Disposed document surfaces ObjectDisposedException, not empty output.
        doc.Dispose();
        Assert.Throws<ObjectDisposedException>(() => doc["s"].ToString());
    }

    [Fact]
    public void ToString_MatchesKindAndCount_Composition()
    {
        using var doc = TomlDocument.Parse("[tbl]\nk = 1\n\n[tbl.sub]\nx = 1\n");

        var node = doc["tbl"];
        Assert.Equal($"{node.Kind}({node.Count})", node.ToString());
        var sub = doc["tbl"]["sub"];
        Assert.Equal($"{sub.Kind}({sub.Count})", sub.ToString());
    }

    // ==================================================================
    // Allocation: successful hot queries do not copy the path array
    // ==================================================================

    private static long Measure(Action action, int iterations)
    {
        action(); // ensure the code path is fully warmed (JIT, name lookup cache)
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iterations; i++)
        {
            action();
        }
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    /// <summary>Runs the measurement twice; a one-off JIT/PGO tier-up must not fail the assert.</summary>
    private static void AssertZeroAllocation(Action action, int iterations = 1000)
    {
        long first = Measure(action, iterations);
        long second = Measure(action, iterations);
        Assert.True(Math.Min(first, second) == 0,
            $"Expected zero allocations on the success path, observed {first} then {second} bytes over {iterations} calls.");
    }

    [Fact]
    public void Flat_HotQueries_AllocateNothing()
    {
        using var doc = TomlDocument.Parse(
            "a = 1\nb = \"text\"\ntbl = { x = 1, y = 2 }\n[deep]\ntable = { leaf = 7 }\n");

        string[] deepPath = { "deep", "table", "leaf" };
        string[] shortPath = { "a" };

        // Warmup far past the name-lookup cache threshold so the dictionary is built
        // before measuring; segments reuse a pre-built array (params spans over an
        // existing array never allocate at the call site).
        for (int i = 0; i < 200; i++)
        {
            doc.TryGet(out long _, "deep", "table", "leaf");
            doc.Get<long>("a");
        }

        AssertZeroAllocation(() => doc.TryGet<long>(out _, deepPath));
        AssertZeroAllocation(() => doc.Get<long>(deepPath));
        AssertZeroAllocation(() => doc.ContainsKey(deepPath));
        AssertZeroAllocation(() => _ = doc.GetRawUtf8(shortPath).Length);
        AssertZeroAllocation(() => doc.GetOrDefault(0L, deepPath));
        AssertZeroAllocation(() => doc.GetOrDefault(0L, "missing")); // missing -> default
        // Navigation cursors (doc.Root["a"]["b"]) deliberately allocate a fresh cursor
        // object per step — documented public contract, not part of the flat read path.
    }

    [Fact]
    public void Flat_GetString_StillAllocatesTheDecodedValue()
    {
        // Positive control: the measured loop must observe real work, guarding against
        // a broken measurement setup reporting false zeros.
        using var doc = TomlDocument.Parse("b = \"text\"\n");
        string[] path = { "b" };
        for (int i = 0; i < 200; i++)
        {
            doc.Get<string>("b");
        }

        long allocated = Measure(() => Assert.Equal("text", doc.Get<string>(path)), 100);
        Assert.True(allocated > 0, "Get<string> decodes into a new string; zero bytes means the measurement is broken.");
    }

    // ==================================================================
    // Sub-span array element scanning (F17): single-target access and
    // counting run one zero-allocation pass instead of materializing
    // the full element list.
    // ==================================================================

    /// <summary>Asserts (start, length) of token[index] with byte-exact expectations.</summary>
    private static void ExpectSpan(ReadOnlySpan<byte> token, int index, int start, int length)
    {
        Assert.True(TomlNodeArrays.TryScanArrayElementSpan(token, index, out int s, out int l),
            $"Element {index} of '{Encoding.UTF8.GetString(token)}' should resolve.");
        Assert.Equal((start, length), (s, l));
    }

    private static void ExpectMissing(ReadOnlySpan<byte> token, int index)
        => Assert.False(TomlNodeArrays.TryScanArrayElementSpan(token, index, out int _, out int _),
            $"Element {index} of '{Encoding.UTF8.GetString(token)}' should not resolve.");

    private static void ExpectCount(ReadOnlySpan<byte> token, int count)
        => Assert.Equal(count, TomlNodeArrays.CountArrayElements(token));

    [Fact]
    public void SubSpanElementScan_SpansAndCount_FollowScannerTokenRules()
    {
        // Byte-exact expectations pin the token rules the scan shares with the parser-side
        // scanner: quoted strings skip their separators, nested brackets/braces stay one
        // element, comments end at the newline, empty elements are skipped, and a token
        // that is not an array is one trimmed element.
        ExpectSpan("[[1, 2], [3, 4]]"u8, 0, 1, 6);   // nested elements keep their brackets
        ExpectSpan("[[1, 2], [3, 4]]"u8, 1, 9, 6);
        ExpectMissing("[[1, 2], [3, 4]]"u8, 2);
        ExpectCount("[[1, 2], [3, 4]]"u8, 2);

        ExpectSpan("[1, 2, 3]"u8, 2, 7, 1);
        ExpectCount("[1, 2, 3]"u8, 3);

        ExpectCount("[ ]"u8, 0);
        ExpectMissing("[ ]"u8, 0);
        ExpectCount("[]"u8, 0);

        ExpectCount("[1, 2, ]"u8, 2);                // trailing comma adds no element
        ExpectSpan("[1, 2, ]"u8, 1, 4, 1);

        ExpectSpan("[ \"a,b\", 'c]d' ]"u8, 0, 2, 5); // separators inside strings stay literal
        ExpectSpan("[ \"a,b\", 'c]d' ]"u8, 1, 9, 5);
        ExpectCount("[ \"a,b\", 'c]d' ]"u8, 2);

        ExpectSpan("[\"a]b\", 2]"u8, 0, 1, 5);      // ']' inside a basic string stays literal
        ExpectSpan("[\"a]b\", 2]"u8, 1, 8, 1);
        ExpectCount("[\"a]b\", 2]"u8, 2);

        ExpectSpan("[1 # c\n, 2]"u8, 0, 1, 1);       // comment ends at the newline
        ExpectSpan("[1 # c\n, 2]"u8, 1, 9, 1);
        ExpectCount("[1 # c\n, 2]"u8, 2);

        ExpectSpan("[{a = 1}, [2]]"u8, 0, 1, 7);     // inline table / nested array: one element
        ExpectSpan("[{a = 1}, [2]]"u8, 1, 10, 3);
        ExpectCount("[{a = 1}, [2]]"u8, 2);

        ExpectSpan("[[[1]]]"u8, 0, 1, 5);
        ExpectCount("[[[1]]]"u8, 1);

        ExpectSpan("[1,,2]"u8, 1, 4, 1);             // empty element skipped, indices stay tight
        ExpectCount("[1,,2]"u8, 2);

        ExpectSpan("[1, 2"u8, 1, 4, 1);              // unterminated: final element committed at end of text
        ExpectCount("[1, 2"u8, 2);

        ExpectSpan(" 1, 2 "u8, 0, 1, 4);             // non-array token: one trimmed element
        ExpectCount(" 1, 2 "u8, 1);

        ExpectCount(""u8, 0);
        ExpectCount("   "u8, 0);
        ExpectMissing(""u8, 0);

        // Negative indexes never resolve (callers guard, the helper defends too).
        Assert.False(TomlNodeArrays.TryScanArrayElementSpan("[1, 2]"u8, -1, out int _, out int _));
    }

    [Fact]
    public void SubSpanElementScan_SingleTargetAndCount_AllocateNothing()
    {
        byte[] token = "[[1, 2], [3, 4]]"u8.ToArray();

        // The old scan materialized the full element list on every single-target access
        // (~88 bytes per call for this token: List object + backing array); the single-pass
        // helpers must allocate nothing. Tested at the helper level because end-to-end
        // cursor reads of parsed arrays resolve through the parser element index and never
        // reach the scan (see the test below).
        AssertZeroAllocation(() => TomlNodeArrays.TryScanArrayElementSpan(token, 0, out int _, out int _));
        AssertZeroAllocation(() => TomlNodeArrays.TryScanArrayElementSpan(token, 1, out int _, out int _));
        AssertZeroAllocation(() => TomlNodeArrays.TryScanArrayElementSpan(token, 5, out int _, out int _)); // not found: one full pass
        AssertZeroAllocation(() => _ = TomlNodeArrays.CountArrayElements(token));
    }

    [Fact]
    public void NestedArrayElementCursorReads_AllocateNothing()
    {
        // End-to-end guard for the same read. Parsed arrays carry the parser element
        // index (nested arrays are real nodes, scalars live in the compact store), so a
        // pre-created element cursor re-resolves its full path per read without any text
        // scan; this pins that resolution path itself as allocation-free.
        using var doc = TomlDocument.Parse("arr = [[1, 2], [3, 4]]\n");
        var element = doc["arr"][0][1];
        Assert.Equal(TomlKind.Integer, element.Kind);
        Assert.Equal(2L, element.Get<long>());

        for (int i = 0; i < 200; i++)
        {
            _ = element.Kind;
        }

        AssertZeroAllocation(() => _ = element.Kind);
        AssertZeroAllocation(() => _ = element.Get<long>());
    }
}
