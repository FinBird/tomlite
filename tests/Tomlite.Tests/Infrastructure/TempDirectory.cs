using System;
using System.IO;

namespace Tomlite.Tests;

/// <summary>
/// Creates a unique temporary directory for a file-IO test and deletes it (best effort) on dispose.
/// Kept per-test so tests can run in parallel without sharing a target file.
/// </summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "Tomlite.Tests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    /// <summary>Combines <paramref name="relativePath"/> with the temp directory root.</summary>
    public string File(string relativePath) => System.IO.Path.Combine(Path, relativePath);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort: the OS may still hold a handle briefly on some platforms.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
