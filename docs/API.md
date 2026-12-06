# Tomlite API Reference

Complete public API reference for `Tomlite`. Tomlite centers on the **unified `TomlNode` path cursor** and a **lossless UTF-8 byte-patch editing engine** backed by full re-parse validation on commit, targeting configuration reading, in-place editing, and NativeAOT.

---

## Table of Contents

1. [Overview & Namespace](#1-overview--namespace)
2. [Common Scenarios](#2-common-scenarios)
3. [TomlDocument: Lifecycle, Loading, Rendering & Saving](#3-tomldocument-lifecycle-loading-rendering--saving)
4. [Options & Enums](#4-options--enums)
5. [TomlNode: Unified Cursor](#5-tomlnode-unified-cursor)
6. [Reading Semantics & Type Conversions](#6-reading-semantics--type-conversions)
7. [Writing, Removing, Arrays, Inline Tables & Arrays of Tables](#7-writing-removing-arrays-inline-tables--arrays-of-tables)
8. [Iterators & Enumeration](#8-iterators--enumeration)
9. [Flat Path Fast-Path API](#9-flat-path-fast-path-api)
10. [Atomic Transactions: TomlEdit](#10-atomic-transactions-tomledit)
11. [Date & Time Types](#11-date--time-types)
12. [Exceptions & Diagnostics](#12-exceptions--diagnostics)
13. [Thread Safety & Lossless Boundaries](#13-thread-safety--lossless-boundaries)
14. [Typed Reflection-Free Binding](#14-typed-reflection-free-binding)
15. [License](#15-license)

---

## 1. Overview & Namespace

- **Target Framework**: `net10.0` (`IsAotCompatible=true`, zero reflection, zero dynamic IL, zero third-party runtime dependencies).
- **TOML Specification**: Supports **TOML 1.1.0** (default) and **TOML 1.0.0** via `TomlVersion`.
- **Public Namespace**: All public types live in `Tomlite` with no child namespaces.

### Core Public Types (`TomlDocument`, Cursors, Options & Errors)

| Type | Kind | Role |
|---|---|---|
| `TomlDocument` | `class` | Document entry point: load, parse, create, flat queries, transactions, rendering, and atomic save; `IDisposable` |
| `TomlNode` | `class` | Unified path cursor for tables, inline tables, arrays, arrays of tables, scalars, and missing paths; `IEquatable<TomlNode>` |
| `TomlEdit` | `class` | Scoped atomic multi-edit transaction context (`doc.Edit(tx => ...)`) |
| `TomlParseOptions` | `class` | Target `TomlVersion` and resource limits (file size, nesting depth, token length, node count) |
| `TomlSaveOptions` | `class` | Save policy: write mode, target TOML version, conflict policy, and `FormatOptions` |
| `TomlFormatOptions` | `class` | Layout options for `TomlWriteMode.Format` (indent style/size, header/entry indent, equals alignment, array wrapping) |
| `TomlKind` | `enum` | Node kind (`None = 0` / `Missing = 0`, containers, scalars) |
| `TomlVersion` | `enum` | TOML spec version (`V1_0`, `V1_1` / `Latest`) |
| `TomlWriteMode` | `enum` | Output mode (`Preserve`, `Canonical`, `Format`) |
| `TomlConflictPolicy` | `enum` | Save conflict policy (`FailIfChanged`, `Overwrite`) |
| `TomlIndentStyle` | `enum` | Format mode indent character (`Space`, `Tab`) |
| `TomlLocalDate` | `readonly struct` | Local date (`yyyy-mm-dd`) |
| `TomlLocalTime` | `readonly struct` | Local time (nanosecond precision and leap second `60`) |
| `TomlLocalDateTime` | `readonly struct` | Local date-time without UTC offset |
| `TomlOffsetDateTime` | `readonly struct` | Date-time with UTC offset or `Z` |
| `TomlProperty` | `readonly struct` | `(string Key, TomlNode Value)` entry with tuple deconstruction |
| `TableEntryEnumerator` | `struct` | Value-type enumerator over `(Key, Value)` pairs |
| `TableKeyEnumerator` | `struct` | Value-type enumerator over `string` keys |
| `TableUtf8KeyEnumerator` | `ref struct` | Zero-string-allocation enumerator over raw UTF-8 `ReadOnlySpan<byte>` keys |
| `ArrayElementEnumerator` | `struct` | Value-type enumerator over `Array` and `ArrayOfTables` elements |
| `TomlErrorCode` | `enum` | Structured syntax/semantic error codes carried by `TomlSyntaxException` |
| `TomlException` | `class` | Base class for all Tomlite exceptions |
| `TomlSyntaxException` | `class` | UTF-8, lexical, or semantic validation error (`Code`, `ByteOffset`, 1-based `Line`/`Column`) |
| `TomlKeyNotFoundException` | `class` | Thrown on strict reads of missing keys or `TomlEdit.Set` on a missing key |
| `TomlTypeMismatchException` | `class` | Thrown when node kind does not match the requested type (or on `Int32` overflow) |
| `TomlUnsupportedEditException` | `class` | Thrown for edits outside the lossless model or `FailIfChanged` without a matching baseline |
| `TomlResourceLimitException` | `class` | Thrown when input exceeds `TomlParseOptions` limits |
| `TomlConcurrencyException` | `class` | Thrown under `FailIfChanged` when the file on disk was modified or deleted |
| `TomlSaveException` | `class` | Thrown on I/O failure, incompatible target `V1_0` syntax, or parameterless `Save()` without a baseline |

> **Internal Design Note**: Internal types such as `TomlValue`, `TomlFile`, `NodeEntry`, and `TomlKeyTable` are not part of the public API. The public surface intentionally avoids string dotted-path parsing—deep addressing uses chained `TomlNode` indexers or `params ReadOnlySpan<string>` segments so keys containing `.` or control characters are never ambiguous.

---

## 2. Common Scenarios

### Scenario A: Load, Edit Losslessly, and Save

```csharp
using Tomlite;

using var doc = TomlDocument.Load("config.toml");        // records size, mtime, and SHA-256 baseline

// Three read levels: strict / default / Try
string theme = doc["ui"]["theme"];                       // throws TomlKeyNotFoundException if missing
int width = doc["ui"]["width"].Get(960);                 // returns 960 if missing; throws on type mismatch
if (doc["network"]["keepalive"].TryGet(out int keepalive))
{
    Console.WriteLine($"keepalive = {keepalive}");
}

// Writes & removals patch only affected spans, keeping comments, indentation, and CRLF/LF intact
doc["ui"]["theme"] = "light";                            // replaces value token, preserves trailing comment
doc["cache"]["redis"]["enabled"] = true;                 // creates missing parent tables as a dotted key
doc["ports"].SetArray([8001, 8002]);                     // writes array from collection expression
doc["ui"].Remove("obsolete_key");                        // removes statement line while keeping leading comments

doc.Save();                                              // atomic replace with external change detection
```

### Scenario B: Create a New Document and Save to Disk

```csharp
using Tomlite;

using var doc = TomlDocument.Create();
doc["ui"]["theme"] = "light";
doc["cache"]["redis"]["enabled"] = true;

var server = doc["servers"].AppendTable();               // appends [[servers]] table element
server["name"] = "edge-1";
server["ports"].SetArray([8001, 8002]);

var path = Path.Combine("settings", "app.toml");
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!); // caller ensures parent dir exists

// Documents from Create/Parse have no file baseline: first save requires Overwrite
doc.SaveAtomic(path, new TomlSaveOptions { ConflictPolicy = TomlConflictPolicy.Overwrite });
// After the first save succeeds, doc tracks the file baseline and parameterless doc.Save() works
```

### Scenario C: Pattern-Matching Validation

```csharp
if (doc["ui"]["width"] is { Exists: true, Kind: TomlKind.Integer } w
    && w.Get<int>() is > 0 and <= 8192)
{
    Console.WriteLine($"valid width: {w.Get<int>()}");
}
```

### Scenario D: Atomic Multi-Key Transaction

```csharp
doc.Edit(tx =>
{
    tx.EnsureSection(["server"]);
    tx.Upsert(["server", "host"], "0.0.0.0");
    tx.Upsert(["server", "port"], 8080);
    tx.Remove(["temp_key"]);                             // any failure inside Edit rolls back all patches
});
```

---

## 3. TomlDocument: Lifecycle, Loading, Rendering & Saving

### Public Signature

```csharp
namespace Tomlite;

public sealed partial class TomlDocument : IDisposable
{
    // --- Construction & Loading ---
    public static TomlDocument Load(string path, TomlParseOptions? options = null);
    public static Task<TomlDocument> LoadAsync(string path, TomlParseOptions? options = null,
        CancellationToken cancellationToken = default);

    public static TomlDocument Parse(string toml, TomlParseOptions? options = null);
    public static TomlDocument Parse(ReadOnlySpan<byte> utf8Toml, TomlParseOptions? options = null);

    public static TomlDocument Create();

    // --- State & Root Cursor ---
    public int Version { get; }                          // starts at 1, increments on each committed edit
    public TomlNode Root { get; }
    public TomlNode this[string key] { get; set; }       // equivalent to Root[key]

    // --- Rendering ---
    public string ToTomlString(TomlWriteMode mode = TomlWriteMode.Preserve,
        TomlFormatOptions? formatOptions = null);
    public byte[] ToUtf8Bytes(TomlWriteMode mode = TomlWriteMode.Preserve,
        TomlFormatOptions? formatOptions = null);
    public void WriteTo(IBufferWriter<byte> writer,
        TomlWriteMode mode = TomlWriteMode.Preserve,
        TomlFormatOptions? formatOptions = null);

    // --- Saving ---
    public void Save(TomlSaveOptions? options = null);   // atomic write-back to baseline file
    public Task SaveAsync(TomlSaveOptions? options = null,
        CancellationToken cancellationToken = default);
    public void Save(string path, TomlSaveOptions? options = null);       // non-atomic write
    public void SaveAtomic(string path, TomlSaveOptions? options = null); // atomic write
    public Task SaveAtomicAsync(string path, TomlSaveOptions? options = null,
        CancellationToken cancellationToken = default);

    // --- Editing & Transactions ---
    public void Edit(Action<TomlEdit> editAction);
    public void EditTo(IBufferWriter<byte> writer, Action<TomlEdit> editAction);
    public void EditTo<TState>(IBufferWriter<byte> writer, in TState state, TomlEditAction<TState> editAction);
    public byte[] EditToUtf8Bytes(Action<TomlEdit> editAction);
    public byte[] EditToUtf8Bytes<TState>(in TState state, TomlEditAction<TState> editAction);
    public void Batch(Action<TomlDocument> batchAction);
    public void DiscardPendingElement();                    // discards uncommitted AppendTable element (no-op if none)

    // --- Flat Fast-Path API ---
    public T Get<T>(params ReadOnlySpan<string> keys);
    public T GetOrDefault<T>(T defaultValue, params ReadOnlySpan<string> keys);
    public bool TryGet<T>([MaybeNullWhen(false)] out T value, params ReadOnlySpan<string> keys);
    public void Set<T>(T value, params ReadOnlySpan<string> keys);
    public bool ContainsKey(params ReadOnlySpan<string> keys);
    public bool Remove(params ReadOnlySpan<string> keys);
    public void EnsureTable(params ReadOnlySpan<string> keys);
    public ReadOnlySpan<byte> GetRawUtf8(params ReadOnlySpan<string> keys);

    // --- Disposal ---
    public void Dispose();
}
```

### Construction & Lifecycle

- `Load` / `LoadAsync`: Validates non-empty path, captures `Length` and `LastWriteTimeUtc`, reads UTF-8 bytes, parses, and associates a file baseline via a weak table (so open documents do not pin extra static roots past GC). Throws `FileNotFoundException` if missing, or `TomlSyntaxException` / `TomlResourceLimitException` on invalid input.
- `Parse(ReadOnlySpan<byte>, ...)`: Checks `MaxFileSize` first, then copies the span once into an owned `byte[]`.
- `Parse(string, ...)`: Encodes directly into an owned UTF-8 `byte[]` with no extra copy.
- `Create()`: Creates an empty document (`Version == 1`, empty source buffer, no file baseline).
- `Dispose()`: Idempotent. Clears source buffers, node tables, and lookup caches under the document lock; subsequent state-dependent calls throw `ObjectDisposedException`.

### Write Modes & Version Contracts

| Mode (`TomlWriteMode`) | Layout & Comments | Value Spelling | Line Endings | Target `Version = V1_0` |
|---|---|---|---|---|
| `Preserve` (default) | Byte-identical outside edited spans | Preserved lexemes | Preserves source CRLF/LF and BOM | Throws `TomlSaveException` (with line/col) before flushing pending edits if 1.1 syntax is present |
| `Canonical` | Normalized layout: drops comments/original indent, 1 key/line, 1 blank line between sections | Scalars preserve spelling; arrays/inline tables collapse to single line | Uniform LF (no BOM) | Auto-downgrades `\xHH`/`\e` (to `\uXXXX`), second-less times (adds `:00`), and inline-table trailing commas/newlines, then re-parses to verify |
| `Format` | Keeps standalone comments, EOF comments, blank lines, and trailing comments; normalizes indentation (plus optional `AlignEquals` / `ArrayWrapWidth`, off by default) | Byte-exact value copy (preserves multiline strings/arrays/inline tables, radices, underscores) | Uniform LF (preserves UTF-8 BOM) | Does not downgrade 1.1 syntax; validates output against 1.0 and throws `TomlSaveException` if 1.1 syntax remains |

Additional notes:
- `ToTomlString(TomlWriteMode.Preserve)` flushes any pending `AppendTable` element and decodes internal source bytes directly to `string`; `ToUtf8Bytes(TomlWriteMode.Preserve)` returns a defensive `byte[]` copy; `WriteTo(IBufferWriter<byte>, ...)` writes UTF-8 bytes directly to the target buffer writer (zero defensive copy in `Preserve` mode).
- `EditTo(IBufferWriter<byte>, ...)` and `EditToUtf8Bytes(...)` stage patches via `TomlEdit` and emit the patched UTF-8 bytes without mutating the document baseline or running a second full TOML re-parse. Use `Edit(...)` when subsequent reads or edits on the same `TomlDocument` must see the changes (or when strict post-edit re-parse validation is required).
- `formatOptions` applies only when `mode == TomlWriteMode.Format` (though `Save*` validates `TomlSaveOptions.FormatOptions` upfront regardless of mode).
- `Format` is guaranteed idempotent: `Format(Format(x)) == Format(x)`. Comment-only or blank-line documents are preserved rather than emptied.

### Save Semantics, Conflict Detection & Failure Boundaries

1. **Option Validation**: Defaults are `Mode = TomlWriteMode.Preserve`, `ConflictPolicy = TomlConflictPolicy.FailIfChanged`, `Version = TomlVersion.Latest`. Undefined enum values or out-of-range `TomlFormatOptions` throw `ArgumentOutOfRangeException` before touching document state.
2. **Baseline Requirements**:
   - Parameterless `Save()` / `SaveAsync()` requires a baseline from `Load`/`LoadAsync` or a prior `Save(path)`/`SaveAtomic(path)`; otherwise throws `TomlSaveException`.
   - Path-taking `Save(path)` / `SaveAtomic(path)` / `SaveAtomicAsync(path)` under `FailIfChanged` requires an existing baseline whose normalized full path matches `path` (case-insensitive on Windows, case-sensitive on Unix); otherwise throws `TomlUnsupportedEditException`. Use `ConflictPolicy = TomlConflictPolicy.Overwrite` for first saves of `Parse`/`Create` documents or "Save As" to a different path.
   - After any successful save, the document baseline updates to the written path, stat metadata, and SHA-256 hash.
3. **No Auto-Directory Creation**: Target parent directory must exist (`Directory.CreateDirectory`), or `TomlSaveException` is thrown. If only the target file does not exist yet, it is created.
4. **Two-Stage Conflict Detection (`FailIfChanged`)**:
   - **Fast pre-check**: Compares `Length` and `LastWriteTimeUtc`; if changed or deleted, throws `TomlConcurrencyException` immediately.
   - **Authoritative SHA-256 check**: Metadata equality is insufficient (e.g., same-length overwrite in the same timestamp tick), so passing the pre-check always streams the file to verify its full **SHA-256** hash.
5. **Atomic Replace & Platform Boundaries**:
   - `Save(path)` writes directly via `File.WriteAllBytes` (non-atomic; faster, but mid-write I/O errors can leave partial data).
   - `Save()`, `SaveAsync()`, `SaveAtomic()`, and `SaveAtomicAsync()` write to a unique sibling temp file (`.{filename}.{random}.tmp`), call `Flush(flushToDisk: true)`, and atomically replace via `File.Replace(tempPath, fullPath, null)` (or `File.Move` when creating a new file). Only an explicit `PlatformNotSupportedException` from `File.Replace` triggers the `File.Move(tempPath, fullPath, overwrite: true)` fallback; other replacement errors propagate, leaving the original target untouched. Temp files are cleaned up on failure, and I/O errors are wrapped in `TomlSaveException`.
6. **Pre-Write State & Rollback Boundaries**:
   - Disposal checks, option checks, known conflict pre-checks, `Preserve` `V1_0` gates, and cancellation pre-checks run **before** `FlushPendingElement()`—failures here do not commit pending elements or increment `Version`.
   - When materialization performs real work (flushing a pending element, `Mode != Preserve`, or `Version != Latest`), a second full SHA-256 check runs immediately before disk write; a `TomlConcurrencyException` there does not roll back an already-flushed pending element.
   - Once disk I/O begins, failures, cancellations, or concurrent edits do not roll back committed in-memory document state.

---

## 4. Options & Enums

### `TomlParseOptions`

```csharp
public sealed class TomlParseOptions
{
    public static TomlParseOptions Default => new();

    public TomlVersion Version { get; init; } = TomlVersion.Latest;
    public long MaxFileSize { get; init; } = 1 * 1024 * 1024;   // 1 MiB default; negative disables limit
    public int MaxDepth { get; init; } = 64;                    // valid range 1..512
    public int MaxTokenLength { get; init; } = 256 * 1024;      // 256 KiB per token
    public int MaxNodeCount { get; init; } = 200_000;           // structural nodes + compact scalar elements
}
```

> **Depth Limits**: The parser allows `MaxDepth` up to `512`; `Canonical`/`Format` emitters support nesting up to `256`; in-memory `SetArray`/`SetInlineTable` encoding uses a recursion limit of `64` matching default parse depth.

### `TomlSaveOptions` & `TomlFormatOptions`

```csharp
public sealed class TomlSaveOptions
{
    public static TomlSaveOptions Default => new();

    public TomlWriteMode Mode { get; init; } = TomlWriteMode.Preserve;
    public TomlFormatOptions? FormatOptions { get; init; }
    public TomlConflictPolicy ConflictPolicy { get; init; } = TomlConflictPolicy.FailIfChanged;
    public TomlVersion Version { get; init; } = TomlVersion.Latest;
}

public enum TomlIndentStyle : byte
{
    Space = 0,
    Tab = 1,
}

public sealed class TomlFormatOptions
{
    public static TomlFormatOptions Default => new();

    public TomlIndentStyle IndentStyle { get; init; } = TomlIndentStyle.Space;
    public int IndentSize { get; init; } = 2;       // valid range 0..8 (ignored for Tab: 1 \t per level)
    public bool IndentTables { get; init; }         // indent [a.b] headers by segment depth - 1
    public bool IndentEntries { get; init; } = true; // indent key-value pairs inside tables
    public bool AlignEquals { get; init; }          // align '=' across contiguous single-line assignments
    public int ArrayWrapWidth { get; init; }        // >0 wraps single-line array assignments exceeding width
}
```

- **`IndentTables` + `IndentEntries`**: Header indent is `IndentTables ? max(segments - 1, 0) : 0`; entry indent is `IndentEntries ? treeDepth : (IndentTables ? max(treeDepth - 1, 0) : 0)`, keeping entries aligned with their header even when `IndentEntries = false`.
- **`AlignEquals`** (Format mode only, default `false`): Aligns `=` within each contiguous run of single-line assignments sharing the same indentation (broken by blank lines, standalone comments, multiline statements, or—when `ArrayWrapWidth > 0`—array assignments). Only inserts spaces; never strips existing whitespace; leaves single-statement runs untouched.
- **`ArrayWrapWidth`** (Format mode only, default `0` = off; negative throws `ArgumentOutOfRangeException`): Wraps single-line top-level array assignments exceeding the UTF-8 byte width into one element per line with trailing commas (valid in both TOML 1.0 and 1.1), aligning elements and closing `]` to the opening bracket column. Already-multiline arrays, empty arrays, and arrays inside inline tables are never wrapped. Both `AlignEquals` and `ArrayWrapWidth` preserve `Format(Format(x)) == Format(x)` idempotence.

### Core Enums

```csharp
public enum TomlVersion : byte { V1_0 = 10, V1_1 = 11, Latest = V1_1 }
public enum TomlWriteMode : byte { Preserve = 0, Canonical = 1, Format = 2 }
public enum TomlConflictPolicy : byte { FailIfChanged = 0, Overwrite = 1 }
public enum TomlKind : byte
{
    None = 0, Missing = 0, Table = 1, ArrayOfTables = 2,
    String = 3, Integer = 4, Float = 5, Boolean = 6,
    OffsetDateTime = 7, LocalDateTime = 8, LocalDate = 9, LocalTime = 10,
    Array = 11, InlineTable = 12,
}
```

---

## 5. TomlNode: Unified Cursor

`TomlNode` is a lightweight cursor holding a `TomlDocument` reference and an immutable `TomlNodePath`. It never caches stale node IDs—every operation resolves against the document's current baseline, giving natural read-your-own-writes behavior.

### Public Signature

```csharp
namespace Tomlite;

public sealed partial class TomlNode : IEquatable<TomlNode>
{
    // --- Inspection ---
    public bool Exists { get; }
    public TomlKind Kind { get; }                // TomlKind.Missing (0) when absent
    public int Count { get; }                    // direct key count for tables, element count for arrays; 0 for scalars/missing
    public bool IsTable { get; }                 // Table || InlineTable
    public bool IsInlineTable { get; }
    public bool IsArray { get; }                 // Array || ArrayOfTables
    public bool IsScalar { get; }                // Exists && !IsTable && !IsArray
    public ReadOnlySpan<byte> RawUtf8 { get; }   // raw value token UTF-8 bytes (empty for headers/missing)
    public ReadOnlySpan<byte> LeadingTriviaUtf8 { get; }
    public ReadOnlySpan<byte> TrailingCommentUtf8 { get; }
    public string PathText { get; }              // e.g. "servers[0].ports[1]"

    // --- Navigation ---
    public TomlNode this[string key] { get; set; }
    public TomlNode this[ReadOnlySpan<char> key] { get; set; }
    public TomlNode this[int index] { get; set; }
    public TomlNode this[Index index] { get; set; }
    public TomlNode Parent { get; }

    // --- Reading ---
    public T Get<T>();
    public T Get<T>(T defaultValue);
    public bool TryGet<T>([MaybeNullWhen(false)] out T value);
    public T GetOrDefault<T>(T defaultValue, string key);
    public string GetDateTimeRaw();

    // --- Table & Collection Operations ---
    public bool ContainsKey(string key);
    public bool Remove(string key);
    public void SetArray<T>(params ReadOnlySpan<T> values);
    public void SetInlineTable(IReadOnlyDictionary<string, object?> items);
    public TomlNode AppendTable();

    // --- Enumeration ---
    public TableEntryEnumerator GetEnumerator();
    public TableEntryEnumerator Entries { get; }
    public TableKeyEnumerator Keys { get; }
    public TableUtf8KeyEnumerator Utf8Keys { get; }
    public ArrayElementEnumerator Elements { get; }

    // --- Equality & Formatting ---
    public bool Equals(TomlNode? other);
    public override bool Equals(object? obj);
    public override int GetHashCode();
    public override string ToString();
    public static bool operator ==(TomlNode? left, TomlNode? right);
    public static bool operator !=(TomlNode? left, TomlNode? right);

    // --- Implicit Conversions (Write: BCL -> TomlNode) ---
    public static implicit operator TomlNode(string value);
    public static implicit operator TomlNode(int value);
    public static implicit operator TomlNode(long value);
    public static implicit operator TomlNode(double value);
    public static implicit operator TomlNode(bool value);
    public static implicit operator TomlNode(TomlLocalDate value);
    public static implicit operator TomlNode(TomlLocalTime value);
    public static implicit operator TomlNode(TomlLocalDateTime value);
    public static implicit operator TomlNode(TomlOffsetDateTime value);
    public static implicit operator TomlNode(DateOnly value);
    public static implicit operator TomlNode(TimeOnly value);
    public static implicit operator TomlNode(DateTime value);
    public static implicit operator TomlNode(DateTimeOffset value);

    // --- Implicit Conversions (Read: TomlNode -> BCL, strict) ---
    public static implicit operator string(TomlNode node);
    public static implicit operator int(TomlNode node);
    public static implicit operator long(TomlNode node);
    public static implicit operator double(TomlNode node);
    public static implicit operator bool(TomlNode node);
    public static implicit operator TomlLocalDate(TomlNode node);
    public static implicit operator TomlLocalTime(TomlNode node);
    public static implicit operator TomlLocalDateTime(TomlNode node);
    public static implicit operator TomlOffsetDateTime(TomlNode node);
    public static implicit operator DateOnly(TomlNode node);
    public static implicit operator TimeOnly(TomlNode node);
    public static implicit operator DateTime(TomlNode node);
    public static implicit operator DateTimeOffset(TomlNode node);
}
```

### Navigation Rules

| Operation | Normal Behavior | Edge / Error Behavior |
|---|---|---|
| `node["k"]` (get) | Returns a child cursor (`Exists == false`, `Kind == Missing` when absent) | If `node` is an element cursor (`arr[0]`) pointing to an `Array`, throws `TomlUnsupportedEditException`; if scalar or missing element, throws `InvalidOperationException` |
| `node[i]` / `node[^1]` (get) | Returns element cursor (`Array`, `ArrayOfTables`, or nested array slice) | Out-of-range index or non-array node throws `ArgumentOutOfRangeException` |
| `node.Parent` | Truncates path without parsing or flushing pending elements; `Root.Parent` returns `Root` | — |
| `node.RawUtf8` | Raw value token bytes (including quotes/brackets/braces) | Empty span for missing nodes or `[header]`/`[[header]]` tables |
| `node.ToString()` | Decoded value for scalars; `"{Kind}({Count})"` for containers | `""` for missing or `default(TomlNode)` |

### Reading Leading Trivia & Trailing Comments

```csharp
using var doc = TomlDocument.Parse("# UI theme\r\ntheme = 'dark'  # user choice");
var theme = doc["theme"];
ReadOnlySpan<byte> leading = theme.LeadingTriviaUtf8;    // "# UI theme\r\n"u8
ReadOnlySpan<byte> trailing = theme.TrailingCommentUtf8; // "# user choice"u8
```

- `LeadingTriviaUtf8` slices from after the previous line terminator (or file start) up to the start of the current statement's line (excluding UTF-8 BOM and statement indentation).
- `TrailingCommentUtf8` slices from `#` to before the line terminator (ignoring `#` inside strings, quoted keys, arrays, or inline tables).
- Supported on assignments, explicit `[table]` headers, and indexed `[[items]]` elements. Root, missing nodes, implicit/dotted intermediate tables, `ArrayOfTables` containers, array elements, and inline-table members return empty spans. Standalone EOF comments after the final statement have no owning node but are preserved by `Preserve` and `Format`.
- These properties return live slices over the current baseline, do not allocate, may flush a pending `AppendTable`, and throw `ObjectDisposedException` after disposal.

---

## 6. Reading Semantics & Type Conversions

### Three Read Levels

| Call Style | Missing Key | Type Mismatch (or `Int32` Overflow) | Disposed Document |
|---|---|---|---|
| `T v = node;` / `node.Get<T>()` | Throws `TomlKeyNotFoundException` | Throws `TomlTypeMismatchException` (`Data["Reason"] = "IntegerOverflow"`, `Data["Value"] = longValue` on `int` overflow) | Throws `ObjectDisposedException` |
| `node.Get(defaultVal)` / `parent.GetOrDefault(defaultVal, "key")` | Returns `defaultVal` | **Throws `TomlTypeMismatchException`** (prevents silent masking of bad config) | Throws `ObjectDisposedException` |
| `node.TryGet(out T value)` | Returns `false` | Returns `false` | Throws `ObjectDisposedException` |

### Numeric Widening & Trusted Decoding

- **Integer to Float**: `Get<double>()` and implicit `double` accept both `TomlKind.Float` and `TomlKind.Integer`; reading a `Float` as `int` or `long` throws `TomlTypeMismatchException`.
- **Trusted Decoding**: Because every baseline is validated by `TomlParser`, reading plain unescaped strings uses `Encoding.UTF8.GetString` directly without re-validating escapes.

### Reflection-Free Extended BCL Types (9 Types)

`Get<T>()` / `TryGet<T>()` also support these 9 types via static type branching (fully NativeAOT-safe):

| Target Type | Accepted TOML Kinds | Rules & Boundaries |
|---|---|---|
| `Guid` | `String` only | Decodes string and calls `Guid.TryParse` |
| `IPAddress`, `Version` | `String`, `Integer`, `Float` | Parsed with `CultureInfo.InvariantCulture` (typically stored as strings) |
| `Int128`, `UInt128`, `BigInteger` | `String`, `Integer`, `Float` | Integer tokens decode via 64-bit `long` first (supporting `1_000` and `0xFF`, bounded by signed 64-bit TOML integers; store larger integers as strings) |
| `decimal`, `float`, `Half` | `String`, `Integer`, `Float` | Integer tokens decode via `long`. Float tokens strip `_` for `float`/`Half` (`1_000.5`), while `decimal` uses `NumberStyles.Number` (no underscores or `e`/`E` scientific notation). Non-finite lexemes (`inf`, `+inf`, `-inf`, `nan`, `+nan`, `-nan`) round-trip to `±Infinity`/`NaN` on `float`/`Half`/`double`, and are rejected for `decimal`. Type mismatches report `Expected = Float` |

### Numeric Write Matrix

| Type | Indexer (`doc["x"] = v`) | `doc.Set<T>` / `node.SetArray<T>` | `node.SetInlineTable(dict)` |
|---|---|---|---|
| `int` / `long` / `double` | Supported | Supported | Supported |
| `float` | Supported (implicit C# widening to `double`) | Supported (exact widening to `double`) | Supported (exact widening to `double`) |
| `byte` / `sbyte` / `short` / `ushort` / `uint` | Supported (implicit C# widening to `int`) | Cast to `int`/`long` first | Supported (widened to `long`) |
| `ulong` | Cast to `long` first | Cast to `long` first | Supported if `<= long.MaxValue`; else `TomlUnsupportedEditException` |
| `decimal` / `Half` | Compile error | Throws `TomlUnsupportedEditException` | Throws `TomlUnsupportedEditException` |

> `decimal` and `Half` are intentionally rejected on writes to prevent silent precision loss when converting to IEEE 754 `double`.

---

## 7. Writing, Removing, Arrays, Inline Tables & Arrays of Tables

Every direct write via `TomlNode` or `TomlDocument` executes as a **single atomic transaction** (builds patch, applies bytes, re-parses, and publishes a new baseline).

### 7.1 Upsert & Auto-Created Parent Tables

- `doc["ui"]["theme"] = "light";`: Replaces only the value token span, preserving indentation and trailing comments.
- `doc["cache"]["redis"]["enabled"] = true;`: Inserts a dotted-key statement (e.g., `cache.redis.enabled = true`) under the deepest existing ancestor table. Throws `TomlTypeMismatchException` if an ancestor is a scalar, or `TomlUnsupportedEditException` if trying to overwrite a table with a scalar.
- **Insertion Anchors**: New keys added to `[table]` append after that table's own last statement (before child `[table.sub]` headers). New root keys insert before the leading trivia of the first `[header]`.

### 7.2 Removal (`Remove`)

- `node.Remove(key)` / `doc.Remove(params keys)`: Deletes the full statement line (including indentation, trailing comment, and line ending) while preserving leading standalone comments and blank lines; returns `false` if absent. For direct members of inline tables, only the member span and separator inside `{ ... }` are removed.
- **Supported**: Normal key-value assignments, inline-table-valued lines (`doc.Root.Remove("point")`), keys inside committed `[[aot]]` elements (`doc["servers"][0].Remove("old")`), and direct members of inline tables (including nested inline tables like `doc["a"]["b"].Remove("c")`).
- **Inline-Table Separator Rules**: Removing the first or middle member removes the member, following comma, and whitespace up to the next key; removing the last member removes the preceding comma (or preserves trailing comma in TOML 1.1 trailing-comma tables); removing the sole member preserves surrounding whitespace. Combining member deletion with appending or whole-table replacement/deletion in the same `TomlEdit` transaction throws `TomlUnsupportedEditException`.
- **Unsupported** (throws `TomlUnsupportedEditException`): Removing `[header]` / `[[header]]` table headers or deleting dotted-key members/intermediate tables inside inline tables (`a = { b.c = 1 }`).

### 7.3 Scalar & Nested Arrays

- `node.SetArray<T>(params ReadOnlySpan<T> values)`: Writes `[ ... ]` (auto-creating missing parent tables).
- `doc["arr"][i] = val` / `doc["arr"][^1] = val`: Replaces scalar elements in place, including nested array elements (`doc["matrix"][1][0] = 99`), without reformatting sibling elements or comments.

### 7.4 Inline Tables

- **In-Place Edit & Top-Level Append**: Given `point = { x = 1 }`, `doc["point"]["x"] = 2` replaces `1` in place, and `doc["point"]["z"] = 3` appends before `}` (handling empty `{}`, regular commas, TOML 1.1 trailing commas `, }`, and multiline comments). Creating missing multi-level keys inside `{ ... }` (e.g., `doc["point"]["deep"]["leaf"] = 1`) throws `TomlUnsupportedEditException`.
- **Whole Replacement (`SetInlineTable`)**:
  ```csharp
  doc["point"].SetInlineTable(new Dictionary<string, object?>
  {
      ["x"] = 10,
      ["y"] = 20,
      ["tags"] = new object?[] { "a", "b" },
      ["meta"] = new Dictionary<string, object?> { ["active"] = true }
  });
  ```
  - Recursively accepts `string`, `bool`, `int`, `long`, `float`, `double`, all integer types (`ulong <= long.MaxValue`), all 4 TOML date/time structs, `DateOnly`/`TimeOnly`/`DateTime`/`DateTimeOffset`, `IReadOnlyList<object?>`, and `IReadOnlyDictionary<string, object?>`. `null` or unsupported types throw `TomlUnsupportedEditException`.
  - Replaces scalar/array/inline-table targets in place; creates missing targets; or updates existing `[table]` / `[[aot]]` elements atomically after validating all entries upfront.

### 7.5 Arrays of Tables (`[[array_of_tables]]`) & `AppendTable()` Lifecycle

- **Addressing**:
  - `doc["servers"]` is the container (`Kind == TomlKind.ArrayOfTables`, `Count` = element count).
  - Key drilling (`doc["servers"]["name"]`) resolves to the **last** element (`doc["servers"][^1]["name"]`).
  - Indexed cursors (`doc["servers"][0]`, `doc["servers"][^1]`) support reading, replacing, adding keys to that specific element, and `Remove`.
  - **Table-cursor assignment**: `doc["servers"][0] = otherTableNode` copies direct key-value pairs from `otherTableNode` into element `0` atomically, preserving value lexemes (throws `TomlUnsupportedEditException` if source is non-table, empty, or contains child sub-table headers).
- **`AppendTable()` Staging & Flush Contract**:
  - `var srv = doc["servers"].AppendTable();` requires the path to be an existing `ArrayOfTables` or missing (throws `TomlUnsupportedEditException` if existing non-AoT, on `Root`, or inside an inline table; throws `TomlTypeMismatchException` if an ancestor is scalar/array). At most one pending element exists per document; calling `AppendTable()` again flushes the previous one first.
  - Interior index steps (e.g., `doc["outer"][0]["inner"].AppendTable()`) are only allowed when the indexed ancestor is the **latest** element in its container; otherwise `TomlUnsupportedEditException` is thrown because `[[...]]` headers attach to the latest element in TOML.
  - Relative writes on `srv` stage in memory (last write wins per relative path).
  - **Operations that trigger auto-flush**: `Exists`, `Kind`, `Count`, `RawUtf8`, `LeadingTriviaUtf8`, `TrailingCommentUtf8`, `Get`/`TryGet`/`GetOrDefault`, `ToString`, `[int]`/`[Index]`, `[key]`/`ContainsKey`/`Remove` on element cursors, enumerator first `MoveNext()`, document flat methods, `ToTomlString`, `ToUtf8Bytes`, `Edit`, `Save*`, and the next `AppendTable()`.
  - **Flush Failure**: If patching or re-parsing rejects the pending element, the document and `Version` remain unchanged and staged entries stay attached so you can fix them and retry, or call `doc.DiscardPendingElement()` to drop them.
  - **Post-Commit Behavior**: Once flushed, the `srv` cursor (and any ancestor AoT indices along its path) pins to its committed element index for reads, while writing through `srv` throws `InvalidOperationException` (re-address via `doc["servers"][^1]`).

---

## 8. Iterators & Enumeration

```csharp
foreach (var (key, node) in doc["ui"]) { }                  // TableEntryEnumerator (key + TomlNode)
foreach (string key in doc["ui"].Keys) { }                    // TableKeyEnumerator
foreach (ReadOnlySpan<byte> utf8 in doc["ui"].Utf8Keys) { }   // TableUtf8KeyEnumerator (ref struct, zero string alloc)
foreach (TomlNode elem in doc["servers"].Elements) { }        // ArrayElementEnumerator
foreach (var (key, node) in doc.Root) { }                     // Root enumeration via doc.Root
```

- **No `IEnumerable<T>`**: Enumerators are value types (`ref struct` for `Utf8Keys`) to prevent boxing. Spread into arrays when needed: `TomlNode[] items = [.. doc["servers"].Elements];`.
- **Allocations**: `Utf8Keys` allocates no `string`s; table enumerators lazily allocate a small deduplication buffer on first key (>32 keys upgrades to `HashSet<int>`) and cache decoded keys on `TomlKeyTable`.
- **Version Awareness**: First `MoveNext()` flushes any pending `AppendTable`, and enumerators re-anchor if `Version` changes externally (though mutating during enumeration is discouraged).

---

## 9. Flat Path Fast-Path API

For known paths on hot paths, `TomlDocument` provides `params ReadOnlySpan<string> keys` methods that avoid intermediate `TomlNode` allocations:

```csharp
int port = doc.GetOrDefault(8080, "server", "port");
doc.Set(9090, "server", "port");
bool hasGoogle = doc.Get<bool>("site", "google.com");     // single literal segment, no escaping needed
ReadOnlySpan<byte> raw = doc.GetRawUtf8("ui", "theme");
doc.EnsureTable("logging", "sinks");
```

- Shares `TomlPathWalker` semantics (resolves `ArrayOfTables` to last element, traverses `InlineTable`, stack-allocates UTF-8 encoding for short keys). After 16 cold lookups on a `TomlParseResult`, it lock-free publishes an immutable lookup structure for hot reads.
- **`Batch` vs `Edit`**: `doc.Batch(d => { ... })` is purely a scoping helper—each write inside still commits and re-parses immediately with **no rollback** on failure. Use `doc.Edit(tx => { ... })` for multi-key atomicity.

---

## 10. Atomic Transactions: TomlEdit

```csharp
namespace Tomlite;

public sealed class TomlEdit
{
    public void Set(ReadOnlySpan<string> path, TomlNode value);
    public void Add(ReadOnlySpan<string> path, TomlNode value);
    public void Upsert(ReadOnlySpan<string> path, TomlNode value);
    public void Remove(ReadOnlySpan<string> path);
    public void EnsureSection(ReadOnlySpan<string> path);
}
```

- **Atomic Commit**: Operations stage as non-overlapping offset-sorted patches, merge into candidate UTF-8 bytes after `editAction` returns, and commit only if `TomlParser.TryParse` succeeds. Any exception discards all patches (any pending `AppendTable` element is flushed *before* `editAction` enters and is outside the `Edit` rollback scope).
- **Callback Boundaries**: Inside `editAction`, modify this document only through the supplied `tx`. Nested `Edit`, direct node/document writes, `AppendTable`, `Save*`, and `Dispose` on the same document throw `InvalidOperationException` before changing it. Reads of the baseline and edits to other documents remain allowed.
- **Self-Contained Write Cursors**: Implicitly converted `TomlNode` values attach directly to that `TomlNode` instance and are consumed once; passing a navigation cursor or reusing a write cursor throws `InvalidOperationException`.
- **Parent Tables**: Unlike `doc["a"]["b"] = v`, `tx.Upsert` and `tx.Add` require the parent table to exist or be created earlier in the transaction via `tx.EnsureSection(...)`. Root keys inserted alongside EOF `EnsureSection` headers are automatically ordered before `[header]` sections.

### Intra-Transaction Merging Rules

For keys **already in the baseline**:

| Sequence in Same `Edit` | Result |
|---|---|
| Multiple `Set` / `Upsert` | Last write wins (single patch) |
| Multiple `Remove` | Idempotent (removed once) |
| `Remove` then `Set` / `Upsert` | Replaced with final value |
| `Set` / `Upsert` then `Remove` | Key is removed |
| `Remove` then `Add` | Throws `TomlException("Key already exists: ...")` (`Add` checks baseline) |

For keys **newly inserted** in the transaction (`Add` or `Upsert` on missing keys):

| Sequence in Same `Edit` | Result |
|---|---|
| Multiple `Upsert` | Last write wins (one line emitted) |
| Two `Add`, or `Upsert` then `Add` | Second `Add` throws `TomlException("Key already exists: ...")` |
| `Add` then `Upsert` | Last write wins (one line emitted) |
| `Add` / `Upsert` then `Remove` | Cancels staged line (any `EnsureSection` header stays) |
| `Remove` then `Add` / `Upsert` | Re-stages the new key |
| `Set` on a newly staged key | Throws `TomlKeyNotFoundException` (`Set` requires baseline presence) |

---

## 11. Date & Time Types

Four readonly value types preserve nanosecond precision, leap seconds (`Second == 60`), and `Z` vs `+00:00` offset semantics, with implicit/explicit conversions to and from BCL types:

- `TomlLocalDate` (`Year`, `Month`, `Day`, `TryParse`, `IsLeapYear`)
- `TomlLocalTime` (`Hour`, `Minute`, `Second`, `Nanosecond` `0..999_999_999`, `TryParse` defaulting to `TomlVersion.Latest` which permits `hh:mm` without seconds; pass `TomlVersion.V1_0` for strict 1.0)
- `TomlLocalDateTime` (`Date`, `Time`)
- `TomlOffsetDateTime` (`Date`, `Time`, `OffsetMinutes` where `int.MinValue` means `'Z'`, `IsUtc`)

Key behaviors:
- Fractional seconds beyond 9 digits truncate per the TOML spec; converting to BCL `TimeOnly` / `DateTime` / `DateTimeOffset` truncates to 100ns ticks (`Nanosecond / 100`).
- Leap seconds (`Second == 60`) are preserved in `TomlLocalTime`; converting to BCL types throws `ArgumentOutOfRangeException` on `Get<T>` and returns `false` on `TryGet<T>`.
- `IsUtc` is `true` only for literal `Z`/`z` (or `isUtc: true`); explicit `+00:00`/`-00:00` has `OffsetMinutes == 0` and `IsUtc == false`.
- `node.GetDateTimeRaw()` returns the exact raw date/time lexeme (preserving space separators or lowercase `t`/`z`), or throws `TomlTypeMismatchException` on non-date/time nodes.

---

## 12. Exceptions & Diagnostics

- `TomlErrorCode`: `None`, `InvalidUtf8`, `InvalidToken`, `UnexpectedToken`, `UnexpectedEof`, `InvalidEscape`, `InvalidString`, `InvalidNumber`, `InvalidDateTime`, `NumericOverflow`, `DuplicateKey`, `InvalidTableRedefinition`, `InvalidArrayTableRedefinition`, `InlineTableExtension`, `ResourceLimitExceeded`.
- Hierarchy: `TomlException` base class, with sealed subtypes `TomlSyntaxException` (`Code`, `ByteOffset`, `ByteLength`, 1-based `Line`/`Column`, `Path`), `TomlKeyNotFoundException` (`Path`), `TomlTypeMismatchException` (`Path`, `Expected`, `Actual`), `TomlUnsupportedEditException`, `TomlResourceLimitException`, `TomlConcurrencyException`, and `TomlSaveException`.

| Exception | Typical Triggers |
|---|---|
| `TomlSyntaxException` | Invalid UTF-8, syntax error, duplicate key, table redefinition, bad escape, or syntax unsupported in target `TomlVersion` |
| `TomlKeyNotFoundException` | Strict `Get<T>()` on missing key; `TomlEdit.Set` on missing key; missing prefix path in `TomlEdit.Add`/`Upsert`/`Remove` |
| `TomlTypeMismatchException` | Incompatible node kind; `Get<int>()` overflow (`Data["Reason"] == "IntegerOverflow"`); scalar along parent path |
| `TomlUnsupportedEditException` | Overwriting a table with a scalar; removing `[header]`/`[[header]]`; removing dotted-key members inside inline tables; combining inline member removal with append or whole-table edit in one transaction; deep auto-creation inside inline tables; extending regular table as `[[aot]]`; `null`/unsupported type in `SetInlineTable`; `FailIfChanged` save to a non-baseline path |
| `TomlResourceLimitException` | Input exceeds `MaxFileSize`, `MaxDepth`, `MaxTokenLength`, or `MaxNodeCount` |
| `TomlConcurrencyException` | File length, timestamp, SHA-256, or existence changed under `FailIfChanged` |
| `TomlSaveException` | Parameterless `Save()`/`SaveAsync()` without baseline; `V1_0` incompatibility in `Preserve`/`Format`; missing parent directory or disk I/O error |
| `TomlException` | `TomlEdit.Add` on existing/already-staged key; empty path or empty segment in `TomlEdit` |
| `InvalidOperationException` | Strict read/write on `default(TomlNode)`; writing through a committed `AppendTable` cursor; reusing a write cursor or passing a navigation cursor as a value |
| `ArgumentOutOfRangeException` | Out-of-bounds `[int]`/`[Index]`; `MaxDepth` outside `1..512`; undefined enum or `IndentSize` outside `0..8` |
| `ObjectDisposedException` | Calling state-dependent APIs after `Dispose()` |

---

## 13. Thread Safety & Lossless Boundaries

- **Serialized Writes**: All state-changing operations (`Edit`, indexer writes, `Set`, `SetArray`, `SetInlineTable`, `Remove`, `EnsureTable`, `AppendTable`, `FlushPendingElement`, `Save*` materialization/baseline updates, `Dispose`) synchronize on a private reentrant per-document monitor (`SyncRoot`). Never block inside `doc.Edit(...)` waiting on another thread that needs the document lock.
- **Concurrent Reads**: When no pending `AppendTable` element exists and no writer is running, concurrent reads on a stable baseline are lock-free. Name lookup adapts from UTF-8 linear scan to cached/indexed lookups per baseline without taking the document lock (key-table lazy decoding synchronizes briefly on first key decode). When a pending `AppendTable` exists, evaluating reads trigger `FlushPendingElement()` under the document lock.
- **Caller Coordination**: Synchronize externally when mixing concurrent readers and writers, performing multi-step read-modify-write logic outside a single `doc.Edit`, or mutating while `SaveAtomicAsync` performs unlocked disk I/O.
- **Cross-Thread Write Cursors**: Implicitly converted write `TomlNode` instances carry their own `TomlValue` (no `ThreadStatic`) and can be passed across threads before single consumption.
- **Lossless Boundaries**: `Preserve` retains bare/quoted key forms, whitespace, comments, blank lines, mixed/uniform CRLF/LF, and UTF-8 BOM outside edited spans. Inline tables support member updates, top-level appends, whole replacement, whole-line removal, and direct member removal; header deletion/renaming and dotted/deep auto-creation inside `{ ... }` remain unsupported.

---

## 14. Typed Reflection-Free Binding

Tomlite also ships a built-in, zero-reflection object-binding layer in `Tomlite` (`ITomlCodable<T>`, `ITomlCodecProvider<T>`, `TomlCodec`, `TomlTableReader`, `TomlTableWriter`, `TomlValueCodec<T>`, `NullWritePolicy`) exposed via:

- `TomlDocument.Read<T>()` / `TomlDocument.Read<T>(TomlCodec<T> codec)`
- `TomlDocument.Write<T>(in T value)` / `TomlDocument.Write<T>(in T value, TomlCodec<T> codec)`
- `TomlNode.Read<T>()` / `TomlNode.Read<T>(TomlCodec<T> codec)`
- `TomlNode.Write<T>(in T value)` / `TomlNode.Write<T>(in T value, TomlCodec<T> codec)`

Unlike direct per-property node writes, `Write<T>` validates the entire object graph upfront (with cycle/depth guard `TomlValidation.MaxDepth = 64`) and commits all table, array, and scalar changes in a **single atomic `TomlEdit` transaction**, preserving untouched comments and rolling back cleanly if any failure occurs.

---

## 15. License

This documentation and the `Tomlite` library are licensed under the [Apache License 2.0](../LICENSE).
