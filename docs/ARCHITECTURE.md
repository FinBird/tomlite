# Architecture

Tomlite does not deserialize a TOML file into mutable object trees and re-serialize from scratch. Instead, it owns a validated UTF-8 source buffer, a compact node index over that buffer, and lightweight path cursors (`TomlNode`). Edits are staged as byte patches and only committed after the candidate UTF-8 document passes a full re-parse.

All public types live in the single `Tomlite` namespace. The subdirectories under `src/Tomlite` organize implementation responsibilities rather than separate assemblies.

## Repository Layout

| Location | Responsibility |
|---|---|
| [src/Tomlite](../src/Tomlite) | Core runtime library targeting `net10.0` with zero third-party runtime dependencies |
| [Core](../src/Tomlite/Core) | Options, versions, date/time structs, exceptions, error codes, and shared UTF-8 helpers |
| [Parsing](../src/Tomlite/Parsing) | UTF-8/lexical validation, statement parsing, and table/key semantic builder |
| [Model](../src/Tomlite/Model) | Document ownership, segmented node/key/array buffers, path cursors, readers, and enumerators |
| [Binding](../src/Tomlite/Binding) | Static reflection-free object binding (`ITomlCodable<T>`, `ITomlCodecProvider<T>`, `TomlCodec`, `TomlTableReader`/`TomlTableWriter`) |
| [Editing](../src/Tomlite/Editing) | Transaction staging, target conflict resolution, patch sorting, merging, and re-parse validation |
| [Writing](../src/Tomlite/Writing) | Scalar/collection encoders, `Canonical` and `Format` emitters, and shared statement traversal |
| [IO](../src/Tomlite/IO) | File loading, baseline tracking (`ConditionalWeakTable`), conflict detection, and sync/async saves |
| [src/Tomlite.Generator](../src/Tomlite.Generator) | Experimental compile-time Roslyn incremental generator (`IsPackable=false`) |
| [tests](../tests) | Unit tests, functional/SharpFuzz harness, and official `toml-test` protocol adapters |
| [examples](../examples) | QuickStart, transaction/mode editing, file saving, and NativeAOT smoke sample |
| [benchmarks](../benchmarks) | Standalone BenchmarkDotNet suite (`Tomlite.Benchmarks`), excluded from `tomlite.slnx` |
| `artifacts` | Local build/verification/fuzz/benchmark outputs (gitignored) |

`TomlDocument`, `TomlNode`, and `TomlEdit` are split across partial files by responsibility (for example, `TomlDocument` public query APIs live in `Model/` while file saving lives in `IO/`).

## Data Model & Ownership

[TomlDocument.Core.cs](../src/Tomlite/Model/TomlDocument.Core.cs) owns the current UTF-8 source `byte[]`, `TomlParseResult`, `TomlParseOptions`, and monotonic `Version`, implementing `IDisposable`:

- `Parse(ReadOnlySpan<byte>)` copies the input once to take sole ownership.
- `Parse(string)` and `Load` take ownership directly of the newly allocated UTF-8 buffer without a second copy.
- Committing an edit swaps the entire source buffer and parsed index atomically rather than mutating old buffers in place.

[NodeEntry.cs](../src/Tomlite/Model/NodeEntry.cs) stores flat node metadata (parent/child/sibling indices, `TomlKind`, key ID, and UTF-8 byte spans for key, value, statement, line ending, and leading trivia):

- All spans are absolute UTF-8 **byte** offsets into the full source buffer (accounting for any leading UTF-8 BOM).
- Statement spans cover the line indentation and trailing inline comment, excluding the line terminator; value spans cover only the value token.
- Leading trivia spans cover blank lines and standalone `#` comments after the preceding line terminator up to the start of the current statement's line (distinct from statement indentation).
- Intermediate tables introduced by dotted keys may share a leaf statement span and therefore do not represent independent deletable lines.

[TomlParseResult.cs](../src/Tomlite/Model/TomlParseResult.cs) combines a `SegmentedBuffer<NodeEntry>`, `TomlKeyTable`, `(parentId, nameId)` child lookup structures, and compact `TomlArrayIndex` storage for scalar array elements (recording sparse sibling overrides only across structural boundaries). Decoded key strings are cached per `TomlParseResult` baseline and never reused across commits.

`RawUtf8`, `LeadingTriviaUtf8`, and `TrailingCommentUtf8` return read-only slices into the current source buffer; they do not update after subsequent edits and must not be used after `Dispose()`.

## Core Pipelines

### 1. Load & Parse

```text
TomlDocument.Load / LoadAsync
  -> TomlFile.Open / OpenAsync (read bytes + capture length/mtime/SHA-256 baseline)
  -> TomlDocument.ParseOwned

TomlDocument.Parse
  -> ParseOwned
  -> TomlParser.Parse / ParseCore
  -> TomlLexer (UTF-8, strings, numbers, dates/times)
  -> StatementParser (assignments, [table] / [[aot]] headers, value state machine)
  -> TomlSemanticBuilder (duplicate keys, table redefinitions, node hierarchy)
  -> TomlParseResult (finalized child and array indexes)
```

[TomlParser.cs](../src/Tomlite/Parsing/TomlParser.cs) drives lexical scanning and statement structure, while [TomlSemanticBuilder.cs](../src/Tomlite/Parsing/TomlSemanticBuilder.cs) enforces TOML table/key rules. Resource limits (`MaxFileSize`, `MaxDepth`, `MaxTokenLength`, `MaxNodeCount`) are enforced incrementally during parsing.

### 2. Query & Cursors

```text
TomlDocument.Root / indexer -> TomlNode + TomlNodePath
  -> flush pending AppendTable (if any) on evaluation
  -> TomlPathWalker / child index / array index
  -> TomlNodeReader / TomlValueDecoder -> typed value
```

[TomlNodePath.cs](../src/Tomlite/Model/TomlNodePath.cs) is an immutable linked chain of key and index steps. Because `TomlNode` stores a path rather than a cached node ID, cursors remain valid across edits and always reflect the latest committed baseline (path re-lookup, never full re-parsing). Drilling into an `ArrayOfTables` by key resolves to its last element; explicit indexing (`[0]`, `[^1]`) pins a specific element.

### 3. Editing & Commit

```text
Indexer write / Set / Remove / Edit
  -> TomlEdit stages mutations (direct writes run as single-op transactions)
  -> BuildSortedPatches (merge same-target edits, resolve insertion/overlap order)
  -> TomlPatchWriter.Apply (validate non-overlapping spans and materialize candidate bytes)
  -> TomlParser.TryParse (full re-parse under the document's TomlParseOptions)
  -> CommitNewBaseline (swap source bytes + indexes, increment Version)
```

See [TomlDocument.Editing.cs](../src/Tomlite/Model/TomlDocument.Editing.cs) and [TomlPatchWriter.cs](../src/Tomlite/Editing/TomlPatchWriter.cs). Inside `doc.Edit(...)`, mutations must go through the supplied `TomlEdit`; re-entrant `Edit`, direct node/document writes, `AppendTable`, `Save*`, or `Dispose` on the same document throw `InvalidOperationException`. If any exception occurs inside `Edit` or during re-parse validation, all patches are discarded and the document remains unchanged. Full re-parsing both guarantees index consistency and allows `TomlNodeReader` to fast-path validated strings without redundant validation.

`AppendTable()` stages at most one pending element per document. Evaluation, rendering, saving, or starting another transaction flushes it first; a pre-existing pending flush before `Edit(...)` occurs outside the transaction's rollback boundary. Once committed, the original pending cursor locks onto its committed element index for reads and rejects further writes.

### 4. Rendering & Saving

```text
ToTomlString / ToUtf8Bytes / Save*
  -> pending flush + materialize output by TomlWriteMode:
       Preserve  -> current source bytes (defensive copy for ToUtf8Bytes)
       Canonical -> TomlCanonicalEmitter
       Format    -> TomlFormatEmitter
  -> Save*: conflict check -> write / atomic replace -> update file baseline
```

Both `TomlCanonicalEmitter` and `TomlFormatEmitter` share [TomlStatementEmitter.cs](../src/Tomlite/Writing/TomlStatementEmitter.cs) so table assignments always precede child headers, preserving TOML key ownership. When targeting `TomlVersion.V1_0`, `Canonical` downgrades supported 1.1 syntax (e.g., `\xHH`/`\e`, second-less times, inline table trailing commas/newlines), whereas `Preserve` and `Format` validate and throw `TomlSaveException` if 1.1 constructs remain.

[TomlFile.cs](../src/Tomlite/IO/TomlFile.cs) associates documents with disk baselines via a weak table, and [TomlDocument.Save.cs](../src/Tomlite/IO/TomlDocument.Save.cs) executes saves. Under `FailIfChanged`, known conflicts fail before materializing output, and when materialization performs real work, a full SHA-256 re-check runs immediately before replacing the file. Atomic saves write and flush (`flushToDisk: true`) a sibling temp file before `File.Replace` (falling back to `File.Move(..., overwrite: true)` only when `File.Replace` throws `PlatformNotSupportedException`).

## Concurrency & Design Boundaries

- **Per-Document Serialization**: A private reentrant monitor (`SyncRoot`) serializes writes, pending flushes, baseline updates, and `Dispose()`. `Edit` callbacks run under this lock and must not block on threads waiting for the same document.
- **Concurrent Reads**: When no pending `AppendTable` element exists and no writer is active, concurrent reads against a stable baseline are lock-free. Once a pending element exists, evaluating reads trigger `FlushPendingElement()` under the document lock.
- **Caller Coordination**: Concurrent read/write access, application-level read-modify-write sequences, and edits arriving during the disk I/O window of `SaveAtomicAsync` require caller-level synchronization.
- **Intentional Editing Limits**: Deleting or renaming `[table]`/`[[array]]` headers, deleting dotted-key members inside inline tables (`a = { b.c = 1 }`), and auto-creating multi-level missing keys inside inline table braces throw `TomlUnsupportedEditException`.
- **Save Boundaries**: Missing parent directories are not created automatically, and documents created via `Create()` or `Parse()` require `ConflictPolicy = TomlConflictPolicy.Overwrite` for their first save.

## Source Generator Boundaries

[TomlSerializableGenerator](../src/Tomlite.Generator/TomlSerializableGenerator.cs) injects `[TomlSerializable]`, `[TomlPropertyName]`, and `[TomlIgnore]` at compile time, extracts an equatable model in [TomliteModelExtraction.cs](../src/Tomlite.Generator/TomliteModelExtraction.cs), and emits a `{TypeName}Tomlite` static companion (`Read`/`Write`) in [TomliteEmitter.cs](../src/Tomlite.Generator/TomliteEmitter.cs).

- Uses only public `TomlNode` APIs (zero reflection, zero `Enum.ToString()`/reflection parsing, zero Roslyn dependency in `Tomlite`).
- Supports `bool`, `int`, `long`, `float`, `double`, `string`, all 8 TOML/BCL date-time types (`DateOnly`, `TimeOnly`, `DateTime`, `DateTimeOffset`, `TomlLocalDate`, `TomlLocalTime`, `TomlLocalDateTime`, `TomlOffsetDateTime`), accessible non-nested `enum` types (static `switch` mapping), nullable value types (`T?`), nested `[TomlSerializable]` classes/structs, and 1D arrays (`T[]`) or `List<T>` of those types (nested collections map to `[[array_of_tables]]`).
- Supports `init`-only setters, `[SetsRequiredMembers]` constructors with `required` properties, `[TomlPropertyName("key")]` overrides, `[TomlIgnore]`, `public`/`internal` companion visibility, and C# keyword identifier escaping (`@`) while preserving unescaped TOML key names.
- Emits `TOML0001` warnings for excluded properties and `TOML0002` warnings for unsupported type shapes (`generic`, `static`, `abstract`, nested, `file`-local, missing accessible parameterless constructor, or `required` members without `[SetsRequiredMembers]`).
- Emits collision-free hex-encoded hint names (`{Hex(MetadataName)}.Tomlite.g.cs`) and validates post-generation compilation inside `Tomlite.Generator.Tests`.
- Remains an experimental standalone project (`IsPackable=false`); generated `Write` validates non-nullable reference properties and string-collection elements upfront before sequential property writes (nullable `T?` / annotated nullable references are skipped when `null`; missing non-nullable strings read as `null` and must be supplied before writing). `Write` is not an atomic `TomlEdit` transaction. See [Source Generator Guide](GENERATOR.md).
