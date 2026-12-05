using Tomlite;

var directory = Directory.CreateTempSubdirectory("tomlite-example-");
try
{
    string path = Path.Combine(directory.FullName, "app.toml");
    File.WriteAllText(path, "port = 8080 # listening port\n");

    using var doc = TomlDocument.Load(path);
    doc["port"] = 9090;
    doc.Save(); // The parameterless overload uses atomic save and the loaded baseline.

    using (var saved = TomlDocument.Load(path))
    {
        if (saved["port"].Get<int>() != 9090 || !saved.ToTomlString().Contains("# listening port", StringComparison.Ordinal))
            throw new InvalidOperationException("The saved value or comment was lost.");
    }

    // Simulate another editor changing the file after our successful save.
    const string external = "port = 7070 # another editor\n";
    File.WriteAllText(path, external);
    doc["port"] = 6060;
    try
    {
        doc.Save();
        throw new InvalidOperationException("An external modification was not detected.");
    }
    catch (TomlConcurrencyException)
    {
        if (File.ReadAllText(path) != external)
            throw new InvalidOperationException("The conflicting save overwrote the external file.");
        Console.WriteLine("External change detected; the file was not overwritten.");
    }

    // A parsed document has no disk baseline: first save requires explicit overwrite.
    string createdPath = Path.Combine(directory.FullName, "new.toml");
    using var created = TomlDocument.Parse("enabled = true\n");
    created.SaveAtomic(createdPath, new TomlSaveOptions { ConflictPolicy = TomlConflictPolicy.Overwrite });
    using var loaded = TomlDocument.Load(createdPath);
    if (!loaded["enabled"].Get<bool>())
        throw new InvalidOperationException("The new file did not round trip.");

    Console.WriteLine("FILE EDITING PASS");
}
finally
{
    directory.Delete(recursive: true);
}
