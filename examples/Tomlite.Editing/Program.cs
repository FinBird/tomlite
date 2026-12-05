using Tomlite;

using var doc = TomlDocument.Parse("""
    # Service configuration
    [server]
    port = 8080 # listening port
    enabled = true
    """);

var server = doc["server"];
doc.Edit(tx =>
{
    tx.Set(["server", "port"], 9090);
    tx.Set(["server", "enabled"], false);
    tx.EnsureSection(["logging"]);
    tx.Upsert(["logging", "level"], "debug");
});

// The path cursor resolves against the newly committed document.
if (server["port"].Get<int>() != 9090 || doc["logging"]["level"].Get<string>() != "debug")
    throw new InvalidOperationException("The transaction was not committed.");

string baseline = doc.ToTomlString();
try
{
    doc.Edit(tx =>
    {
        tx.Set(["server", "port"], 1234);
        throw new ArgumentException("Reject this configuration.");
    });
    throw new InvalidOperationException("The callback should have failed.");
}
catch (ArgumentException)
{
    if (doc.ToTomlString() != baseline)
        throw new InvalidOperationException("The failed transaction changed the document.");
}

foreach (var mode in new[] { TomlWriteMode.Preserve, TomlWriteMode.Canonical, TomlWriteMode.Format })
{
    string output = doc.ToTomlString(mode);
    using var reparsed = TomlDocument.Parse(output);
    if (reparsed["server"]["port"].Get<int>() != 9090 || reparsed["server"]["enabled"].Get<bool>())
        throw new InvalidOperationException($"{mode} changed the configuration.");
    if (mode != TomlWriteMode.Canonical && !output.Contains("# listening port", StringComparison.Ordinal))
        throw new InvalidOperationException($"{mode} lost the comment.");
    Console.WriteLine($"--- {mode} ---\n{output}");
}

Console.WriteLine("EDITING PASS");
