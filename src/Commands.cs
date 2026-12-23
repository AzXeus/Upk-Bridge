using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using UELib.Core;

namespace UpkBridge;

/// <summary>What both the command line and the MCP server offer. Each returns plain text.</summary>
static class Commands
{
    public static string Info(string package)
    {
        var p = Packages.Load(package);
        return $"""
            {p.Name}: version {p.Package.Version}/{p.Package.LicenseeVersion}, build {p.Package.Build}
            source: {p.Source}
            sha256: {p.Sha256}
            {(p.Vanilla ? "unmodified Enemy Within package (known hash)" : "not a known vanilla hash: may be modified, or just not listed")}
            {(p.Compressed ? "compressed; unpacked into the extract folder" : "not compressed")}
            classes: {p.Classes.Count()}, objects: {p.Package.Exports.Count}, imports: {p.Package.Imports.Count}
            """;
    }

    public static string List(string package, string? type, string? match)
    {
        var p = Packages.Load(package);
        var pattern = match == null ? null : new Regex(match, RegexOptions.IgnoreCase);
        IEnumerable<UObject> objects = type == null ? p.Classes
            : p.Package.Objects.Where(o => (int)o > 0 && (o.Class?.Name ?? "Class").ToString().Equals(type, StringComparison.OrdinalIgnoreCase));
        var lines = objects.Select(o => o is UClass c && c.Super != null ? $"{c.Name} extends {c.Super.Name}" : o.GetPath())
            .Where(l => pattern?.IsMatch(l) ?? true).Order(StringComparer.OrdinalIgnoreCase).ToList();
        return lines.Count == 0 ? "Nothing matches." : string.Join('\n', lines);
    }

    public static string Read(string package, string path, bool stub)
    {
        var p = Packages.Load(package);
        string text = Packages.Decompile(p, Packages.FindObject(p, path));
        return stub ? Store.StubNotice + "\n" + Source.Stub(text) : Store.Notice + "\n" + text;
    }

    public static string Extract(string[] packages, bool stubs, string set)
    {
        if (!Regex.IsMatch(set, @"^[\w-]+$")) throw new UserError("A set name may only have letters, digits, _ and -.");
        var report = new StringBuilder();
        var texts = new List<string>();
        foreach (string name in packages)
        {
            var p = Packages.Load(name);
            string dir = Store.Folder(set, stubs ? "Stubs" : "Source", p.Name, "Classes");
            var problems = new List<string>();
            int n = 0;
            foreach (var c in p.Classes)
            {
                string text;
                try { text = Packages.Decompile(p, c); }
                catch (Exception e) { problems.Add($"{c.Name}: CODE class failed: {e.GetType().Name}: {e.Message}"); continue; }
                problems.AddRange(Problems(text).Distinct().Select(x => $"{c.Name}: {x}"));
                texts.Add(text);
                File.WriteAllText(Path.Combine(dir, c.Name + ".uc"), stubs ? Store.StubNotice + "\n" + Source.Stub(text) : Store.Notice + "\n" + text);
                n++;
            }
            File.WriteAllText(Path.Combine(dir, "..", "manifest.json"), JsonSerializer.Serialize(new
            { package = p.Name, source = p.Source, sha256 = p.Sha256, vanilla = p.Vanilla, kind = stubs ? "stubs" : "source", classes = n, problems },
                new JsonSerializerOptions { WriteIndented = true }));
            report.AppendLine($"{p.Name}: {n} classes{(p.Vanilla ? " (vanilla)" : " (not a known vanilla hash)")}, {problems.Count(x => x.Contains(": CODE "))} code problems, "
                + $"{problems.Count(x => x.Contains(": DEFAULT "))} unreadable default values (see manifest.json) -> {dir}");
        }
        Guard.Remember(texts);
        return report.ToString().TrimEnd();
    }

    /// <summary>The library writes its own failures into the text; surface them instead of hiding them in a file.</summary>
    static IEnumerable<string> Problems(string text)
    {
        foreach (string l in text.Split('\n'))
            if (l.Contains("Failed to format nests")) yield return "CODE some if/loop structure could not be rebuilt; read it with care";
            else if (Regex.IsMatch(l, @"__NFUN_\d+__")) yield return "CODE unknown native: " + l.Trim();
            else if (Regex.IsMatch(l, @"^\s*// F:\w+ E:")) yield return "CODE function failed: " + l.Trim();
            else if (l.Contains("/* ERROR: ")) yield return "DEFAULT value unreadable: " + l.Trim().Split('=')[0];
    }

    /// <summary>Checks hand-made or older stubs against the game. Wrong numbers compile cleanly and then misbehave.</summary>
    public static string Compare(string folder, string[] packages)
    {
        if (!Directory.Exists(folder)) throw new UserError($"No folder {folder}.");
        var o = new StringBuilder();
        int same = 0;
        foreach (string name in packages)
        {
            var p = Packages.Load(name);
            string dir = new[] { Path.Combine(folder, p.Name, "Classes"), Path.Combine(folder, "Classes"), folder }.First(Directory.Exists);
            var classes = p.Classes.ToDictionary(c => c.Name.ToString(), StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.EnumerateFiles(dir, "*.uc").Order())
            {
                string cls = Path.GetFileNameWithoutExtension(file);
                if (!classes.TryGetValue(cls, out var c)) { o.AppendLine($"CLASS    {p.Name}.{cls}: not in the game package"); continue; }
                var game = Source.Read(Packages.Decompile(p, c));
                var mine = Source.Read(File.ReadAllText(file));
                foreach (var (e, values) in mine.Enums)
                {
                    if (!game.Enums.TryGetValue(e, out var real)) { o.AppendLine($"ENUM     {cls}.{e}: not in the game class"); continue; }
                    var placed = values.Select((v, i) => (Name: v, Here: i, Game: Array.FindIndex(real, x => x.Equals(v, StringComparison.OrdinalIgnoreCase))))
                        .Where(x => !x.Name.EndsWith("_MAX", StringComparison.OrdinalIgnoreCase)).ToList();
                    var wrong = placed.Where(x => x.Game >= 0 && x.Game != x.Here).ToList();      // compiles, then misbehaves
                    var unknown = placed.Where(x => x.Game < 0).ToList();
                    int missing = real.Count(r => !values.Contains(r, StringComparer.OrdinalIgnoreCase) && !r.EndsWith("_MAX", StringComparison.OrdinalIgnoreCase));
                    if (wrong.Count + unknown.Count + missing == 0) { same++; continue; }
                    o.AppendLine($"ENUM     {cls}.{e}: {wrong.Count} with the wrong number, {unknown.Count} with a name the game lacks, {missing} missing");
                    foreach (var x in wrong.Take(5)) o.AppendLine($"           {x.Name} is {x.Here}, game has {x.Game}");
                    foreach (var x in unknown.Take(5)) o.AppendLine($"           {x.Name} ({x.Here}): the game's {x.Here} is {(x.Here < real.Length ? real[x.Here] : "nothing")}");
                }
                foreach (var (k, v) in mine.Constants)
                    if (!game.Constants.TryGetValue(k, out var real)) o.AppendLine($"CONST    {cls}.{k}: not in the game class");
                    else if (!SameValue(v, real)) o.AppendLine($"CONST    {cls}.{k}: {v}, game has {real}");
                    else same++;
                foreach (var (f, sig) in mine.Functions)
                    if (!game.Functions.TryGetValue(f, out var real)) o.AppendLine($"FUNCTION {cls}.{f}: not in the game class (it may be inherited)");
                    else if (real != sig) o.AppendLine($"FUNCTION {cls}.{f}: {sig}, game has {real}");
                    else same++;
            }
        }
        return o + $"{same} declarations match.";

        static bool SameValue(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase)
            || double.TryParse(a.TrimEnd('f', 'F'), out double x) && double.TryParse(b.TrimEnd('f', 'F'), out double y) && Math.Abs(x - y) < 1e-6;
    }

    /// <param name="asPublic">judge by the rule for public repositories, whatever this one is</param>
    /// <param name="url">for a push: where it is going</param>
    public static (string Text, bool Clean) GuardScan(string repo, string mode, bool asPublic = false, string? remote = null, string? url = null, string[]? pushing = null)
    {
        var found = Guard.Scan(repo, mode, out int files, out bool prints, remote, pushing);
        // The server is only asked when the answer matters.
        var who = found.All(f => f.Allowed) || asPublic ? Visibility.Public : url != null ? Remotes.Ask(url) : Remotes.Of(repo);
        var stopped = who == Visibility.Private ? [] : found.Where(f => !f.Allowed).ToList();
        var o = new StringBuilder();
        foreach (var f in found) o.AppendLine($"{(f.Allowed ? "ALLOWED " : who == Visibility.Private ? "PRIVATE " : "BLOCKED ")} {f.Path}: {f.Why}");
        o.Append($"Upk-Bridge guard: checked {files} {mode} files, {stopped.Count} blocked.");
        if (!prints) o.Append("\nnote: no extracted code to compare with on this PC, so only markers and packages were checked. Run: upk-bridge extract XComGame XComStrategyGame");
        if (who == Visibility.Private)
            o.Append("\nThis repository is private, so game code is allowed here. The files marked PRIVATE must not reach a public one.");
        if (stopped.Count > 0)
        {
            if (who == Visibility.Unknown) o.Append("\nCould not confirm that this repository is private, so the rule for public ones applies.");
            o.Append("\nGame code may not be published. Stubs are fine. If a patch needs some of it, cut the file down to the least that works, "
                + "have a person check it, and list it in .upk-bridge-allow.");
        }
        return (o.ToString(), stopped.Count == 0);
    }
}
