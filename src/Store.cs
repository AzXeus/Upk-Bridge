using System.Text.Json;

namespace UpkBridge;

/// <summary>
/// Where the tool writes extracted game code. Everything lands under one folder outside any git repository; writing inside a
/// repository is refused with no way to override it.
/// </summary>
static class Store
{
    /// <summary>First line of every extracted file and every printed object. The guard looks for it.</summary>
    public const string Marker = "UPK-BRIDGE-EXTRACT";
    public static readonly string Notice =
        $"// {Marker}: decompiled game code, property of its owners. For reference. Do not publish: public places get only the least a patch needs.";
    /// <summary>First line of stubs, which hold declarations and no code, and may be shared.</summary>
    public const string StubNotice = "// UPK-BRIDGE-STUB: declarations only, made from the game's packages for compiling mods against them.";

    public static string Root => Path.GetFullPath(Environment.GetEnvironmentVariable("UPK_BRIDGE_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Upk-Bridge-Extracts"));

    public static string Folder(params string[] parts)
    {
        string dir = Path.GetFullPath(Path.Combine([Root, .. parts]));
        if (dir != Root && !dir.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new UserError($"{dir} is outside the extract folder {Root}.");
        RefuseRepository(dir);
        Directory.CreateDirectory(Root);
        // If someone runs "git init" here or above later, git still ignores everything in this folder.
        string ignore = Path.Combine(Root, ".gitignore");
        if (!File.Exists(ignore)) File.WriteAllText(ignore, "*\n");
        string readme = Path.Combine(Root, "DO-NOT-UPLOAD.txt");
        if (!File.Exists(readme))
            File.WriteAllText(readme, Notice[3..] + "\nMade by Upk-Bridge from your own game install. Delete this folder at any time.\n");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void RefuseRepository(string path)
    {
        if (Repository(path) is { } repo)
            throw new UserError($"Refused: {path} is inside the git repository {repo}. Extracts are kept outside repositories so they are never added by accident. "
                + "Set UPK_BRIDGE_HOME to a folder outside any repository.");
    }

    /// <summary>The git repository a path is in (following links and junctions), or null.</summary>
    public static string? Repository(string path)
    {
        for (DirectoryInfo? d = new(Path.GetFullPath(path)); d != null; d = d.Parent)
        {
            if (Has(d)) return d.FullName;
            if (d.Exists && d.LinkTarget != null && d.ResolveLinkTarget(true) is DirectoryInfo real
                && Repository(real.FullName) is { } r) return r;
        }
        return null;

        static bool Has(DirectoryInfo d) => Path.Exists(Path.Combine(d.FullName, ".git"))
            || (File.Exists(Path.Combine(d.FullName, "HEAD")) && Directory.Exists(Path.Combine(d.FullName, "objects"))
                && Directory.Exists(Path.Combine(d.FullName, "refs")));     // a bare repository
    }

    static string ConfigFile => Path.Combine(Root, "config.json");

    public static string[] SearchFolders
    {
        get => File.Exists(ConfigFile) ? JsonSerializer.Deserialize<string[]>(File.ReadAllText(ConfigFile)) ?? [] : [];
        set { Folder(); File.WriteAllText(ConfigFile, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true })); }
    }
}

class UserError(string message) : Exception(message);
