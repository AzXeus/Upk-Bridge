using System.Text;
using UpkBridge;

const string Usage = """
    upk-bridge: read Unreal packages (XCOM: Enemy Within) without letting game code be published

      search <folder> [<folder> ...]         set the folders package names are looked up in, first match wins
      info <package>                         version, hash, vanilla or not
      list <package> [--type Function] [--match <regex>]
      read <package> <Class[.Member]> [--stub]
      extract <package> ... [--stubs] [--set <name>]    write to the extract folder (outside git)
      compare <stub folder> <package> ...    parent classes, enums, constants, variables, structs and signatures against the game
      imports <mod.u> <package> ... [--calls]  whether what a compiled mod links to (and calls) is in the game
      guard tracked|staged|unpushed|history [<repo>] [--public]
                                             look for game code; it is blocked unless the repository is private
                                             (--public: judge by the public rule anyway, before opening one up)
      guard install [<repo>]                 check every commit and push from now on
      serve                                  run as an MCP server for agents
      selftest                               check the tool without any game files

    <package> is a path, or a name such as XComGame once "search" is set.
    """;

// The library prints package headers to the console. Keep standard output for results only.
var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
Console.SetOut(TextWriter.Null);
UELib.Services.LibServices.LogService = new QuietLog();

try
{
    var rest = args.Skip(1).ToList();
    bool Flag(string name) => rest.Remove(name);
    string? Option(string name)
    {
        int i = rest.IndexOf(name);
        if (i < 0) return null;
        if (i + 1 >= rest.Count) throw new UserError($"{name} needs a value.");
        string v = rest[i + 1];
        rest.RemoveRange(i, 2);
        return v;
    }
    string Need(int i, string what) => i < rest.Count ? rest[i] : throw new UserError($"Missing {what}.\n\n{Usage}");

    switch (args.FirstOrDefault())
    {
        case "search":
            if (rest.Count > 0) Store.SearchFolders = rest.Select(Path.GetFullPath).ToArray();
            output.WriteLine($"Extract folder: {Store.Root}\nSearch folders:\n  " + string.Join("\n  ", Store.SearchFolders));
            return 0;
        case "info": output.WriteLine(Commands.Info(Need(0, "a package"))); return 0;
        case "list":
            string? type = Option("--type"), match = Option("--match");
            output.WriteLine(Commands.List(Need(0, "a package"), type, match));
            return 0;
        case "read":
            bool stub = Flag("--stub");
            output.Write(Commands.Read(Need(0, "a package"), Need(1, "an object"), stub));
            return 0;
        case "extract":
            bool stubs = Flag("--stubs");
            string set = Option("--set") ?? "Default";
            Need(0, "a package");
            output.WriteLine(Commands.Extract([.. rest], stubs, set));
            return 0;
        case "compare": Need(1, "a package"); output.WriteLine(Commands.Compare(rest[0], [.. rest.Skip(1)])); return 0;
        case "imports":
            bool calls = Flag("--calls");
            Need(1, "a game package");
            output.WriteLine(Commands.Imports(rest[0], [.. rest.Skip(1)], calls));
            return 0;
        case "guard":
            bool asPublic = Flag("--public");
            if (Need(0, "a scan") == "push")      // from the pre-push hook: remote name, address, and refs on standard input
            {
                string[] sending = Console.In.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Split(' ')[1]).Where(id => id.Trim('0') != "").Distinct().ToArray();
                var (report, fine) = Commands.GuardScan(Directory.GetCurrentDirectory(), "push", false, Need(1, "a remote"), Need(2, "an address"), sending);
                (fine ? output : Console.Error).WriteLine(report);
                return fine ? 0 : 1;
            }
            string repo = rest.Count > 1 ? rest[1] : Directory.GetCurrentDirectory();
            if (rest[0] == "install") { output.WriteLine(Guard.Install(repo)); return 0; }
            var (text, clean) = Commands.GuardScan(repo, rest[0], asPublic);
            (clean ? output : Console.Error).WriteLine(text);
            return clean ? 0 : 1;
        case "serve":
            Mcp.Serve(new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)), output);
            return 0;
        case "selftest": return SelfTest.Run(output);
        default: output.WriteLine(Usage); return args.Length == 0 || args[0] is "help" or "--help" ? 0 : 2;
    }
}
catch (UserError e)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}

/// <summary>
/// The library reports hundreds of harmless asset defaults it cannot read. What matters ends up in the text it returns,
/// and "extract" lists that in manifest.json. Set UPK_BRIDGE_VERBOSE to see everything.
/// </summary>
class QuietLog : UELib.Services.ILogService
{
    readonly bool verbose = Environment.GetEnvironmentVariable("UPK_BRIDGE_VERBOSE") != null;
    void Show(string text) { if (verbose) Console.Error.WriteLine(text); }
    public void Log(string text) => Show(text);
    public void Log(string format, params object?[] arg) => Show(string.Format(format, arg));
    public void SilentException(Exception exception) => Show(exception.ToString());
    public void SilentAssert(bool assert, string message) { if (!assert) Show(message); }
}
