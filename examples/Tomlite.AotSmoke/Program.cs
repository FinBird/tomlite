using Tomlite;

// ---------------------------------------------------------------
// NativeAOT smoke: parse UTF-8 config with comments, edit, save,
// reload — full lossless round trip with zero reflection.
// ---------------------------------------------------------------

var dir = Path.Combine(AppContext.BaseDirectory, "aotsmoke-data");
Directory.CreateDirectory(dir);
var path = Path.Combine(dir, "settings.toml");
File.WriteAllText(path,
    "# Tomlite 用户配置\r\n" +
    "schema_version = 1\r\n" +
    "\r\n" +
    "[ui]\r\n" +
    "theme = \"dark\"        # 用户主题\r\n" +
    "window_width = 960\r\n");

using (var doc = TomlDocument.Load(path))
{
    Console.WriteLine($"theme  = {doc["ui"]["theme"].Get("?")}");
    Console.WriteLine($"width  = {doc["ui"]["window_width"].Get(-1)}");

    doc["ui"]["theme"] = "light";
    doc["ui"]["show_fps"] = true;
    doc.Save(); // atomic (temp file + replace, conflict detection)
}

// Reload and verify.
using (var reloaded = TomlDocument.Load(path))
{
    var theme = reloaded["ui"]["theme"];
    bool ok = theme.Get<string>() == "light"
           && reloaded["ui"]["show_fps"].Get<bool>()
           && theme.TrailingCommentUtf8.SequenceEqual("# 用户主题"u8)
           && reloaded["schema_version"].LeadingTriviaUtf8.SequenceEqual("# Tomlite 用户配置\r\n"u8);
    Console.WriteLine($"verify = {ok}");
    Console.WriteLine(ok ? "AOT SMOKE PASS" : "AOT SMOKE FAIL");
    return ok ? 0 : 2;
}
