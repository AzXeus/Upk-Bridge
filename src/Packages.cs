using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using UELib;
using UELib.Core;

namespace UpkBridge;

/// <summary>Finds, unpacks and loads packages. Source files are only ever opened for reading.</summary>
static class Packages
{
    const uint Tag = 0x9E2A83C1;

    /// <summary>SHA-256 of unmodified Enemy Within packages (GOG and Steam have the same files).</summary>
    static readonly Dictionary<string, string> Vanilla = new()
    {
        ["425d5ff240f308d11a3cf5666a65770cf1e41d6cacd878650590480a6233d533"] = "Engine",
        ["9970d701c43da7a4d366c09e4f8fc507f09fea206807df3e20f752946304df2b"] = "XComGame",
        ["0a194773aff097363244fdaa113daf52f61a487d15996a49ca1c7ae8568ef993"] = "XComStrategyGame",
    };

    public record Loaded(string Name, string Source, string Sha256, bool Vanilla, bool Compressed, UnrealPackage Package)
    {
        public IEnumerable<UClass> Classes => Package.Objects.OfType<UClass>().Where(c => (int)c > 0 && c.Name != "None");
    }

    static readonly Dictionary<string, Loaded> Cache = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// Byte code names native functions and operators by number. The library takes this table while it loads a package,
    /// so all packages share one that is filled, from the game's own packages, before the first decompile.
    /// </summary>
    static readonly NativesTablePackage Natives = new() { NativeTableList = [], NativeTokenMap = [] };

    /// <summary>Installers keep originals under names such as "(LW Backup) XComGame.upk"; the package is still XComGame.</summary>
    public static string CleanName(string file) => Regex.Replace(Path.GetFileNameWithoutExtension(file), @"^\(.*?\)\s*", "");

    public static string Find(string nameOrPath)
    {
        if (File.Exists(nameOrPath)) return Path.GetFullPath(nameOrPath);
        foreach (string dir in Store.SearchFolders.Where(Directory.Exists))
            foreach (string ext in new[] { ".upk", ".u" })
                if (Directory.EnumerateFiles(dir, "*" + nameOrPath + ext)
                        .FirstOrDefault(f => CleanName(f).Equals(nameOrPath, StringComparison.OrdinalIgnoreCase)) is { } hit)
                    return hit;
        throw new UserError($"No package '{nameOrPath}'. Give a path, or set the folders to look in: upk-bridge search <folder> [<folder> ...]");
    }

    public static Loaded Load(string nameOrPath)
    {
        string source = Find(nameOrPath);
        if (Cache.TryGetValue(source, out var hit)) return hit;

        byte[] data = File.ReadAllBytes(source);
        string sha = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(), name = CleanName(source), file = source;
        bool compressed = data.Length > 16 && BinaryPrimitives.ReadUInt32LittleEndian(data) == Tag
            && BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4)) is 0x20000 or 0x10000;
        if (compressed)
        {
            file = Path.Combine(Store.Folder("Packages", sha[..12]), name + ".upk");
            if (!File.Exists(file)) File.WriteAllBytes(file, Unpack(data));
        }
        var stream = new UPackageStream(file, FileMode.Open, FileAccess.Read);
        var package = new UnrealPackage(stream) { NTLPackage = Natives };
        package.Deserialize(stream);
        if (package.Summary.CompressedChunks is { Count: > 0 })
            throw new UserError($"{name} is compressed in chunks, which this tool does not unpack yet.");
        package.InitializePackage(UnrealPackage.InitFlags.All);
        var loaded = new Loaded(name, source, sha, Vanilla.GetValueOrDefault(sha) == name, compressed, package);
        return Cache[source] = loaded;
    }

    /// <summary>A package compressed as a whole: tag, block size, two totals, a table of block sizes, then LZO blocks.</summary>
    public static byte[] Unpack(byte[] data)
    {
        int Int(int at) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
        int block = Int(4), total = Int(12), blocks = (total + block - 1) / block, at = 16 + blocks * 8;
        var output = new byte[total];
        for (int i = 0, done = 0; i < blocks; i++)
        {
            int packed = Int(16 + i * 8), size = Int(20 + i * 8);
            Lzo.Decompress(data.AsSpan(at, packed), size).CopyTo(output, done);
            at += packed;
            done += size;
        }
        return output;
    }

    static void FillNatives(Loaded target)
    {
        if (Natives.NativeTokenMap.Count > 0) return;
        var from = new List<Loaded>();
        foreach (string name in new[] { "Core", "Engine", "GameFramework", "XComGame" })
            try { from.Add(Load(name)); }
            catch (UserError) { Console.Error.WriteLine($"note: {name} not found; some operators may show as __NFUN_ numbers."); }
        from.Add(target);
        foreach (var f in from.SelectMany(p => p.Package.Objects.OfType<UFunction>()).Where(f => (int)f > 0 && f.NativeToken > 0))
            Natives.NativeTokenMap.TryAdd(f.NativeToken, new NativeTableItem(f));
        Natives.NativeTableList = [.. Natives.NativeTokenMap.Values];
    }

    public static string Decompile(Loaded p, UObject o)
    {
        FillNatives(p);
        return o.Decompile().Replace("\r\n", "\n").TrimEnd() + "\n";
    }

    public static UObject FindObject(Loaded p, string path)
    {
        string[] parts = path.Split('.');
        if (parts.Length > 1 && parts[0].Equals(p.Name, StringComparison.OrdinalIgnoreCase)) parts = parts[1..];
        var matches = p.Package.Objects.Where(o => (int)o > 0 && Matches(o, parts)).ToList();
        return matches.FirstOrDefault(o => o is UClass) ?? matches.FirstOrDefault()
            ?? throw new UserError($"No object '{path}' in {p.Name}. Try: upk-bridge list {p.Name} --match {parts[^1]}");

        static bool Matches(UObject? o, string[] parts)
        {
            for (int i = parts.Length - 1; i >= 0; i--, o = o.Outer)
                if (o == null || !string.Equals(o.Name, parts[i], StringComparison.OrdinalIgnoreCase)) return false;
            return o == null || parts.Length > 1 || o is not null;
        }
    }
}
