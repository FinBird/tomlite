using Tomlite;

using var doc = TomlDocument.Parse("""
    # Application settings
    title = "My app"
    retries = 3

    [server]
    port = 8080 # listening port
    """);

string title = doc["title"];
int port = doc["server"]["port"].Get<int>();
int timeout = doc["server"]["timeout"].Get(30);
Console.WriteLine($"{title}: port={port}, timeout(default)={timeout}");

if (doc["server"]["host"].TryGet(out string? host))
    Console.WriteLine($"host={host}");

// This replaces only the value, keeping the inline comment.
doc["server"]["port"] = 9090;
string output = doc.ToTomlString();
if (doc["server"]["port"].Get<int>() != 9090 || !output.Contains("# listening port", StringComparison.Ordinal))
    throw new InvalidOperationException("The value or its comment was lost.");

Console.WriteLine(output);
Console.WriteLine("QUICKSTART PASS");
