using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using UELib;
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
                string text = File.ReadAllText(file);
                var mine = Source.Read(text);
                if (Regex.Match(text, @"^\s*class\s+\w+\s+extends\s+(?:\w+\.)?(\w+)", RegexOptions.Multiline | RegexOptions.IgnoreCase) is { Success: true } parent && c.Super != null)
                    if (parent.Groups[1].Value.Equals(c.Super.Name.ToString(), StringComparison.OrdinalIgnoreCase)) same++;
                    else o.AppendLine($"CLASS    {cls}: extends {parent.Groups[1].Value}, game has {c.Super.Name}");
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
                foreach (var (v, type) in mine.Variables)
                    if (!game.Variables.TryGetValue(v, out var real)) o.AppendLine($"VARIABLE {cls}.{v}: not in the game class{Where(c, v)}");
                    else if (!SameType(type, real)) o.AppendLine($"VARIABLE {cls}.{v}: {type}, game has {real}");
                    else same++;
                foreach (var (st, members) in mine.Structs)
                {
                    if (!game.Structs.TryGetValue(st, out var real)) { o.AppendLine($"STRUCT   {cls}.{st}: not in the game class"); continue; }
                    var wrong = members.Where(m => !real.TryGetValue(m.Key, out var t) || !SameType(m.Value, t))
                        .Select(m => $"{m.Key} is {m.Value}, game has {real.GetValueOrDefault(m.Key, "no such member")}").ToList();
                    var absent = real.Keys.Where(k => !members.ContainsKey(k)).ToList();
                    bool moved = wrong.Count + absent.Count == 0 && !members.Keys.SequenceEqual(real.Keys, StringComparer.OrdinalIgnoreCase);
                    if (wrong.Count + absent.Count == 0 && !moved) { same++; continue; }
                    o.AppendLine($"STRUCT   {cls}.{st}: {string.Join("; ", wrong.Concat(absent.Count > 0 ? [$"missing {string.Join(", ", absent)}"] : []).Concat(moved ? ["members in another order"] : []))}");
                }
                foreach (var (f, sig) in mine.Functions)
                    if (!game.Functions.TryGetValue(f, out var real)) o.AppendLine($"FUNCTION {cls}.{f}: not in the game class (it may be inherited)");
                    else if (real != sig) o.AppendLine($"FUNCTION {cls}.{f}: {sig}, game has {real}");
                    else same++;
            }
        }
        return o + $"{same} declarations match.";

        // An array size may be written as a constant or an enum's last name on one side and a number on the other.
        static bool SameType(string a, string b) => a == b || Regex.Match(a, @"^(.*)\[(.*)\]$") is { Success: true } x && Regex.Match(b, @"^(.*)\[(.*)\]$") is { Success: true } y
            && x.Groups[1].Value == y.Groups[1].Value && !(int.TryParse(x.Groups[2].Value, out int i) && int.TryParse(y.Groups[2].Value, out int j) && i != j);
        // Compiled code names the class that declares a variable, so a variable moved to a child class is not found in the game.
        static string Where(UClass c, string name)
        {
            for (var up = c.Super as UClass; up != null; up = up.Super as UClass)
                if (up.EnumerateFields<UProperty>().Any(f => f.Name.ToString().Equals(name, StringComparison.OrdinalIgnoreCase))) return $"; it belongs in {up.Name}";
            return "";
        }
        static bool SameValue(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase)
            || double.TryParse(a.TrimEnd('f', 'F'), out double x) && double.TryParse(b.TrimEnd('f', 'F'), out double y) && Math.Abs(x - y) < 1e-6;
    }

    /// <summary>
    /// What a compiled mod needs from the game. An import names the class that declares a member, so a member that a stub
    /// puts in the wrong class, or with the wrong type, compiles and is then not found in the game.
    /// </summary>
    public static string Imports(string mod, string[] packages, bool calls)
    {
        var p = Packages.Load(mod);
        var games = packages.Select(Packages.Load).ToDictionary(g => g.Name, StringComparer.OrdinalIgnoreCase);
        var known = games.ToDictionary(g => g.Key, g => g.Value.Package.Exports.GroupBy(PathOf, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => ClassOf(x.First()), StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        var o = new StringBuilder();
        int found = 0, builtIn = 0;
        var others = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in p.Package.Imports)
        {
            string path = PathOf(i), type = i.ClassName.ToString(), root = path.Split('.')[0];
            if (type == "Package") continue;
            if (!known.TryGetValue(root, out var exports)) { others.Add(root); continue; }
            // Classes such as Core.IntProperty are part of the engine program, not of any package.
            if (type == "Class" && root.Equals("Core", StringComparison.OrdinalIgnoreCase) && !exports.ContainsKey(path[(root.Length + 1)..])) { builtIn++; continue; }
            if (!exports.TryGetValue(path[(root.Length + 1)..], out string? real)) o.AppendLine($"IMPORT   {type} {path}: not in the game");
            else if (!real.Equals(type, StringComparison.OrdinalIgnoreCase)) o.AppendLine($"IMPORT   {path}: {type}, game has {real}");
            else found++;
        }
        if (calls)
        {
            // Most calls are looked up by name when they run, so the name has to exist somewhere.
            var names = games.Values.Append(p).SelectMany(g => g.Package.Exports).Where(e => ClassOf(e) == "Function").Select(e => e.ObjectName.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string name in p.Package.Objects.OfType<UStruct>().Where(s => (int)s > 0).SelectMany(Called).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
                if (!names.Contains(name)) o.AppendLine($"CALL     {name}: no such function in {p.Name} or the named packages");
        }
        return o + $"{p.Name}: {found} imports are in the game, {builtIn} are built into the engine" + (others.Count > 0 ? $"; not checked: {string.Join(", ", others)}." : ".");

        static string PathOf(UObjectTableItem item)
        {
            string path = item.ObjectName.ToString();
            for (var up = item.Outer; up != null; up = up.Outer) path = up.ObjectName + "." + path;
            return path;
        }
        static string ClassOf(UExportTableItem e) => e.Class == null ? "Class" : e.Class.ObjectName.ToString();
        static IEnumerable<string> Called(UStruct s)
        {
            if (s.ByteCodeManager == null) return [];
            try { s.ByteCodeManager.Deserialize(); } catch (Exception) { return ["(unreadable code in " + s.GetPath() + ")"]; }
            return s.ByteCodeManager.DeserializedTokens.Select(t => t switch
            {
                UStruct.UByteCodeDecompiler.VirtualFunctionToken v => v.FunctionName.ToString(),
                UStruct.UByteCodeDecompiler.GlobalFunctionToken g => g.FunctionName.ToString(),
                UStruct.UByteCodeDecompiler.FinalFunctionToken f => f.Function?.Name.ToString() ?? "",
                _ => ""
            }).Where(n => n != "");
        }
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
