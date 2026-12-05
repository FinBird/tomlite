# Source Generator Guide (`Tomlite.Generator`)

The experimental Roslyn source generator in [src/Tomlite.Generator](../src/Tomlite.Generator) is a standalone compile-time project (`IsPackable=false`) and is **not** bundled into the core `Tomlite` library. It emits static, zero-reflection `{TypeName}Tomlite` companion classes (`Read(TomlNode)` / `Write(TomlNode, T)`) that operate exclusively through Tomlite's public API.

## Referencing from Source

Add both `Tomlite` and `Tomlite.Generator` (`OutputItemType="Analyzer"`) to your consuming project:

```xml
<ItemGroup>
  <ProjectReference Include="../Tomlite/src/Tomlite/Tomlite.csproj" />
  <ProjectReference Include="../Tomlite/src/Tomlite.Generator/Tomlite.Generator.csproj"
                    OutputItemType="Analyzer"
                    ReferenceOutputAssembly="false" />
</ItemGroup>
```

The generator injects three marker attributes (`[TomlSerializable]`, `[TomlPropertyName]`, `[TomlIgnore]`) into `namespace Tomlite` at compile time—no Roslyn or reflection assemblies enter your runtime output.

## Usage & Supported Features

```csharp
using Tomlite;

public enum DeployTier { Dev, Staging, Prod }

[TomlSerializable]
public sealed class EndpointConfig
{
    [TomlPropertyName("listen_host")]
    public string Host { get; init; } = "0.0.0.0";

    public int Port { get; set; }
}

[TomlSerializable]
public sealed class AppConfig
{
    [TomlPropertyName("service_name")]
    public string ServiceName { get; set; } = "";

    public DeployTier Tier { get; set; }
    public int? MaxConcurrency { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public List<int> Ports { get; set; } = [];
    public List<EndpointConfig> Endpoints { get; set; } = [];

    [TomlIgnore]
    public string EphemeralToken { get; set; } = "";
}
```

### Supported Type Matrix

| Category | Supported CLR Shapes | Read Behavior | Write Behavior |
|---|---|---|---|
| **Scalars** | `bool`, `int`, `long`, `float`, `double`, `string` | Missing maps to CLR default | Direct assignment (`float` widened to `double`) |
| **Date / Time** | `DateOnly`, `TimeOnly`, `DateTime`, `DateTimeOffset`, `TomlLocalDate`, `TomlLocalTime`, `TomlLocalDateTime`, `TomlOffsetDateTime` | Missing maps to CLR default | Direct assignment |
| **Enums** | Accessible non-nested enums | Static string `switch` (exact + case-insensitive fallback); throws `TomlException` on invalid value | Static `switch` expression (zero reflection / zero `Enum.ToString()` boxing) |
| **Nullable Value Types** | `T?` for scalars, date/time types, enums, and `[TomlSerializable]` structs | Returns `null` when key is missing | Written only when `.HasValue` |
| **Collections** | `T[]`, `List<T>`, `IReadOnlyList<T>`, and `IReadOnlyCollection<T>` of scalars, date/time types, or enums | Returns empty array (`T[]`) or `List<T>` when missing; throws `TomlTypeMismatchException` if non-array | `SetArray(...)` (`T[]` & `List<T>` use zero-copy spans; read-only interfaces fast-path `T[]` / `List<T>` then fallback copy) |
| **Nested Objects** | Nested `[TomlSerializable]` classes & structs (multi-level) | Calls `{Nested}Tomlite.Read(childNode)` when `IsTable` | Calls `{Nested}Tomlite.Write(node["key"], value)` |
| **Arrays of Tables** | `T[]`, `List<T>`, `IReadOnlyList<T>`, and `IReadOnlyCollection<T>` of nested `[TomlSerializable]` types | Loops `[[...]]` elements calling `{Nested}Tomlite.Read(item)` | Appends each element via `AppendTable()` + `{Nested}Tomlite.Write(...)` |
| **Modifiers, C# 14 & Records** | `public` / `internal` types, `record class` / `record struct`, C# 14 `field`-backed properties, `init`-only setters, mapped `required` properties (with or without `[SetsRequiredMembers]`), `[TomlPropertyName]`, `[TomlIgnore]` | Companion matches type visibility (`public` / `internal`); keyword identifiers escaped with `@`; skips synthesized `EqualityContract` | Validates non-nullable references upfront before mutating `TomlNode` |

### Diagnostics

- **`TOML0001` (Warning)**: Public instance property is excluded from generation (e.g., unsupported type, private setter, read-only property) unless marked `[TomlIgnore]`.
- **`TOML0002` (Warning)**: Marked type shape is skipped without emitting broken code (generic, `static`, `abstract`, nested, `file`-local, missing accessible parameterless constructor, or unmapped `required` members/fields without `[SetsRequiredMembers]`).

## Extreme-Case Analysis: Hand-Written vs. `TomlCodec`/`ITomlCodable` vs. Source-Generated

See [BindingBenchmarks.cs](../benchmarks/Tomlite.Benchmarks/Binding/BindingBenchmarks.cs) for a 60+ field, 9-type nested configuration (`ExtremeServiceConfig` with 6 sub-sections, `List<ExtremeEndpointConfig>` `[[endpoints]]`, `ExtremeWorkerConfig[]` `[[workers]]`, enums, date/time types, nullable ints, and arrays/lists) benchmarked across `Small` (~3 KB), `Medium` (~15 KB), and `Large` (~130 KB) payloads comparing:

1. **Hand-Written (`HandWrittenExtremeBinder`)**: direct `TomlNode` cursor reads & sequential per-key writes.
2. **Built-in `TomlCodec<T>` / `ITomlCodable<T>`**: stack-only `TomlTableReader` + single atomic `TomlEdit` `TomlTableWriter` (core `Tomlite` library).
3. **Source-Generated (`Tomlite.Generator`)**: zero-boilerplate `[TomlSerializable]` companions (`Read` / `Write`).

Measured on **Intel Core i5-14600KF**, **32 GB RAM**, **Windows 10 (22H2)**, **.NET 10.0.15** (SDK `10.0.404`, BenchmarkDotNet `ShortRun`):

### 1. Speed & Managed Allocations

| Scenario | Hand-Written | Built-in `TomlCodec` / `ITomlCodable` | Source-Generated |
|---|---:|---:|---:|
| **Parse + Bind (`Small ~3 KB`)** | 45.2 μs / 92.3 KB | **24.1 μs / 58.6 KB** | 49.6 μs / 98.2 KB |
| **Parse + Bind (`Medium ~15 KB`)** | 355.7 μs / 352.9 KB | **93.0 μs / 187.8 KB** | 355.4 μs / 346.6 KB |
| **Parse + Bind (`Large ~130 KB`)** | 3,857 μs / 2,992 KB | **988 μs / 1,667–1,673 KB** | 4,035 μs / 2,992 KB |
| **Bind-only (`Small ~3 KB`, pre-parsed)** | 28.1 μs / 40.3 KB | **6.66 μs / 6.84 KB** | 28.7 μs / 40.1 KB |
| **Bind-only (`Medium ~15 KB`, pre-parsed)** | 305.5 μs / 188.2 KB | **32.5 μs / 29.4 KB** | 328.5 μs / 188.0 KB |
| **Bind-only (`Large ~130 KB`, pre-parsed)** | 3,118 μs / 1,558 KB | **378 μs / 237.9 KB** | 3,287 μs / 1,558 KB |
| **Write + `Preserve` (`Small ~3 KB`)** | 499.9 μs / 1,648 KB | **57.5 μs / 147.8 KB** | 507.2 μs / 1,648 KB |
| **Write + `Preserve` (`Medium ~15 KB`)** | 3,076 μs / 9,084 KB | **152.6 μs / 585.2 KB** | 3,171 μs / 9,082 KB |
| **Write + `Preserve` (`Large ~130 KB`)** | 163.5 ms / 437.8 MB | **7.53 ms / 4.71 MB** | 165.5 ms / 437.8 MB |

### 2. Boilerplate Reduction, Generated Code Bloat & NativeAOT Size

| Metric | Hand-Written | Source-Generated | Trade-Off |
|---|---|---|---|
| **Manual binding code** | **282 lines** (`HandWrittenExtremeBinder`) | **0 lines** (attributes only) | Eliminates repetitive boilerplate & key-typo bugs |
| **Emitted `.g.cs` source** | — | **9 files / 1,039 lines / 52.3 KB** (+45 lines / 1.7 KB attributes) | Compile-time only; never checked into Git |
| **NativeAOT `.exe` (`win-x64`)** | 2.00 MB (2,050.0 KB) | 2.02 MB (2,071.5 KB) | **+21.5 KB (+1.0%)** native binary delta |

### Key Takeaways

- **Choose Built-in `ITomlCodable<T>` / `TomlCodec<T>` for hot paths**: Because `TomlTableReader` bypasses cursor allocation and `TomlTableWriter` batches every table/array/key into a **single atomic `TomlEdit` commit**, it is **3.9x faster on `Parse+Bind`**, **8.3–9.4x faster on `Bind-only`**, and **20–21.7x faster with 93x less allocation on large writes** (`7.53 ms / 4.71 MB` vs `163.5 ms / 437.8 MB`).
- **Choose `Tomlite.Generator` for zero boilerplate**: Attribute-driven generation gives virtually identical speed and memory to hand-written `TomlNode` code (+0–5% on `Parse+Bind`/`Write`) with only **+21.5 KB** NativeAOT delta across 9 complex types, while automatically enforcing upfront null checks and `[TomlPropertyName]` key consistency.
- **Target generator upgrade**: Emitting `ITomlCodable<T>` / `TomlTableReader` / `TomlTableWriter` from `Tomlite.Generator` is the natural next step to combine zero boilerplate with single-transaction write speed.
