using System.Text.Json;
using System.Text.Json.Nodes;

namespace UpkBridge;

/// <summary>A Model Context Protocol server on standard input and output, so agents can call the tool directly.</summary>
static class Mcp
{
    record Tool(string Name, string Description, string Schema, Func<JsonObject, string> Run);

    static readonly Tool[] Tools =
    [
        new("package_info", "Version, hash and size of an Unreal package, and whether it is unmodified XCOM: Enemy Within.",
            Schema("package"), a => Commands.Info(Text(a, "package")!)),
        new("list_objects", "List a package's classes, or objects of one type (Function, Enum, Const, State, ...), optionally filtered by a regular expression.",
            Schema("package", "type?", "match?"), a => Commands.List(Text(a, "package")!, Text(a, "type"), Text(a, "match"))),
        new("read_object", "Decompile one object, such as a class (XGFacility_Labs) or function (XGFacility_Labs.IsResearched). The result is the game owner's code: "
            + "use it to understand the game, and never put it in a public repository or upload. With stub, only the declaration, which may be shared.",
            Schema("package", "path", "stub?:boolean"), a => Commands.Read(Text(a, "package")!, Text(a, "path")!, a["stub"]?.GetValue<bool>() ?? false)),
        new("extract", "Write every class of some packages (names separated by spaces) to the extract folder outside git, as full source or as compile stubs.",
            Schema("packages", "stubs?:boolean", "set?"), a => Commands.Extract(Words(a), a["stubs"]?.GetValue<bool>() ?? false, Text(a, "set") ?? "Default")),
        new("compare_stubs", "Compare a folder of UnrealScript stubs with the game's parent classes, enums, constants, variable types, structs and function signatures.",
            Schema("folder", "packages"), a => Commands.Compare(Text(a, "folder")!, Words(a))),
        new("check_imports", "Check that everything a compiled mod (.u) links to and calls exists in the named game packages and mods.",
            Schema("mod", "packages"), a => Commands.Imports(Text(a, "mod")!, Words(a), true)),
        new("guard_scan", "Check a git repository for game code and game packages. Private repositories get a report; in others it counts as blocked. mode: tracked (default), staged, unpushed or history. as_public: judge a private repository by the public rule, for example before opening it up.",
            Schema("repository", "mode?", "as_public?:boolean"), a => Commands.GuardScan(Text(a, "repository")!, Text(a, "mode") ?? "tracked", a["as_public"]?.GetValue<bool>() ?? false).Text),
    ];

    static string? Text(JsonObject a, string key) => a[key]?.GetValue<string>();
    static string[] Words(JsonObject a) => Text(a, "packages")!.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    static string Schema(params string[] fields)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (string f in fields)
        {
            string[] s = f.Split(':');
            string name = s[0].TrimEnd('?');
            properties[name] = new JsonObject { ["type"] = s.Length > 1 ? s[1] : "string" };
            if (!s[0].EndsWith('?')) required.Add(name);
        }
        return new JsonObject { ["type"] = "object", ["properties"] = properties, ["required"] = required }.ToJsonString();
    }

    public static void Serve(TextReader input, TextWriter output)
    {
        while (input.ReadLine() is { } line)
        {
            if (line.Trim() == "") continue;
            JsonNode? id = null;
            JsonObject reply;
            try
            {
                var request = JsonNode.Parse(line)!.AsObject();
                id = request["id"]?.DeepClone();
                if (id == null) continue;       // a notification
                reply = new JsonObject { ["result"] = Answer(request["method"]!.GetValue<string>(), request["params"] as JsonObject ?? []) };
            }
            catch (NotSupportedException e) { reply = Error(-32601, e.Message); }
            catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException) { reply = Error(-32600, "Bad request: " + e.Message); }
            reply["jsonrpc"] = "2.0";
            reply["id"] = id;
            output.WriteLine(reply.ToJsonString());
            output.Flush();
        }
        static JsonObject Error(int code, string message) => new() { ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
    }

    static JsonNode Answer(string method, JsonObject p)
    {
        switch (method)
        {
            case "initialize":
                return new JsonObject
                {
                    ["protocolVersion"] = p["protocolVersion"]?.DeepClone() ?? "2025-06-18",
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "upk-bridge", ["version"] = "0.1.0" },
                    ["instructions"] = "Reads Unreal packages (XCOM: Enemy Within). Decompiled code belongs to the game's owners: never publish it (public repositories, uploads) beyond the least a patch needs. Stubs, which hold declarations and no code, may be shared.",
                };
            case "ping": return new JsonObject();
            case "tools/list":
                return new JsonObject { ["tools"] = new JsonArray(Tools.Select(t => (JsonNode)new JsonObject
                    { ["name"] = t.Name, ["description"] = t.Description, ["inputSchema"] = JsonNode.Parse(t.Schema) }).ToArray()) };
            case "tools/call":
                string text;
                bool failed = false;
                try
                {
                    string name = p["name"]!.GetValue<string>();
                    text = (Tools.FirstOrDefault(t => t.Name == name) ?? throw new UserError($"No tool '{name}'.")).Run(p["arguments"] as JsonObject ?? []);
                }
                catch (Exception e) { text = e is UserError ? e.Message : e.ToString(); failed = true; }
                return new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = failed };
            default: throw new NotSupportedException($"No method '{method}'.");
        }
    }
}
