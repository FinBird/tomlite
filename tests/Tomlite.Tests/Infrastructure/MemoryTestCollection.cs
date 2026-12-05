using Xunit;

namespace Tomlite.Tests;

// Process-wide allocation counters must not include other test collections.
[CollectionDefinition("Process allocation", DisableParallelization = true)]
public class MemoryTestCollection;
