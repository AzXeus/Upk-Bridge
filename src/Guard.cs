using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Hashing;
using System.Text;
using System.Text.RegularExpressions;

namespace UpkBridge;

/// <summary>
/// Finds game code and game packages in a git repository, before they are published. Stubs (declarations without code)
/// are fine anywhere. Code is blocked unless the repository is private; there it is only reported.
/// </summary>
static class Guard
{
    /// <summary>This many code lines in a row that also appear in extracted game code count as a copy.</summary>
    const int Window = 6;
    /// <summary>Repository file listing paths that were checked by a person, one pattern per line (* and ?).</summary>
    const string AllowFile = ".upk-bridge-allow";

    static string Fingerprints => Path.Combine(Store.Root, "code-fingerprints.bin");

    static IEnumerable<(int Line, ulong Hash)> Windows(List<string> code)
    {
        for (int i = 0; i + Window <= code.Count; i++)
            if (code.Skip(i).Take(Window).Distinct().Count() >= Window - 1)
                yield return (i, XxHash64.HashToUInt64(Encoding.UTF8.GetBytes(string.Join('\n', code.Skip(i).Take(Window)))));
    }

    /// <summary>
    /// Remembers extracted code as one-way hashes, so copies are recognised even with the marker removed.
    /// What a class's stub also has is left out: declarations may be shared, code may not.
    /// </summary>
    public static void Remember(IEnumerable<string> sources)
    {
        var known = Known();
        foreach (string text in sources)
        {
            var framework = Windows(Source.CodeLines(Source.Stub(text))).Select(w => w.Hash).ToHashSet();
            known.UnionWith(Windows(Source.CodeLines(text)).Select(w => w.Hash).Where(h => !framework.Contains(h)));
        }
        Store.Folder();
        using var w = new BinaryWriter(File.Create(Fingerprints));
        foreach (ulong h in known) w.Write(h);
    }

    static HashSet<ulong> Known()
    {
        if (!File.Exists(Fingerprints)) return [];
        byte[] b = File.ReadAllBytes(Fingerprints);
        var set = new HashSet<ulong>(b.Length / 8);
        for (int i = 0; i + 8 <= b.Length; i += 8) set.Add(BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(i)));
        return set;
    }

    /// <param name="Allowed">listed in the allow file, so a person has answered for it</param>
    public record Finding(string Path, string Why, bool Allowed);

    /// <param name="mode">
    /// "tracked" (all files in the index), "staged", "unpushed" (every version not on a remote yet), "history" (every
    /// version there is), or "push" (what is about to go to <paramref name="remote"/>)
    /// </param>
    /// <param name="pushing">for "push": the commits git says it will send</param>
    public static List<Finding> Scan(string repo, string mode, out int files, out bool fingerprints, string? remote = null, string[]? pushing = null)
    {
        var known = Known();
        fingerprints = known.Count > 0;
        IEnumerable<(string Id, string Path)> blobs = mode switch
        {
            "tracked" => Git(repo, "ls-files", "-s", "-z").Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Where(l => !l.StartsWith("160000")).Select(l => (l.Split(' ')[1], l[(l.IndexOf('\t') + 1)..])),
            "staged" => Staged(),
            "unpushed" => Objects("HEAD", "--branches", "--tags", "--not", "--remotes"),
            "history" => Objects("HEAD", "--branches", "--tags", "--remotes"),
            // Only what this remote already has is skipped. Being on another remote, perhaps a private one, is no excuse.
            "push" => pushing is not { Length: > 0 } ? [] : Remotes.Names(repo).Contains(remote)
                ? Objects([.. pushing, "--not", $"--remotes={remote}"]) : Objects(pushing),
            _ => throw new UserError($"Unknown scan '{mode}'. Use tracked, staged, unpushed or history."),
        };
        var allow = AllowList();
        var found = new List<Finding>();
        var list = blobs.Where(b => b.Path != "").ToList();
        files = 0;
        foreach (var ((_, path), data) in list.Zip(Contents(repo, list.Select(b => b.Id))))
        {
            if (data == null) continue;     // a folder
            files++;
            if (Check(path, data, known) is { } why) found.Add(new(path, why, allow.Any(a => a.IsMatch(path))));
        }
        return found;

        IEnumerable<(string, string)> Objects(params string[] range) => Git(repo, ["rev-list", "--objects", .. range]).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(l => l.Contains(' ')).Select(l => (l[..l.IndexOf(' ')], l[(l.IndexOf(' ') + 1)..]));

        IEnumerable<(string, string)> Staged()
        {
            string[] f = Git(repo, "diff", "--cached", "--raw", "-z", "--no-renames", "--abbrev=40", "--diff-filter=AMT").Split('\0', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i + 1 < f.Length; i += 2) yield return (f[i].Split(' ')[3], f[i + 1]);
        }

        List<Regex> AllowList()
        {
            // From the index, not the disk, so a pattern only counts once it is staged where others can see it.
            string text;
            try { text = Git(repo, "show", ":" + AllowFile); } catch (UserError) { return []; }
            return text.Split('\n').Select(l => l.Trim()).Where(l => l != "" && !l.StartsWith('#'))
                .Select(l => new Regex("^" + Regex.Escape(l).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase)).ToList();
        }
    }

    public static string? Check(string path, byte[] data, HashSet<ulong>? known = null)
    {
        if (data.Length > 4 && BinaryPrimitives.ReadUInt32LittleEndian(data) == 0x9E2A83C1)
            return "is an Unreal package";
        if (Path.GetExtension(path).ToLowerInvariant() is ".upk" or ".uncompressed_size" or ".tfc")
            return "is a game package file";
        if (data.AsSpan(0, Math.Min(data.Length, 8000)).IndexOf((byte)0) >= 0 && !(data.Length > 1 && data[0] is 0xFF or 0xFE))
            return null;    // some other binary file
        string text = data.Length > 1 && data[0] == 0xFF && data[1] == 0xFE ? Encoding.Unicode.GetString(data) : Encoding.UTF8.GetString(data);
        if (Regex.IsMatch(text, @"^\s*//\s*" + Store.Marker, RegexOptions.Multiline))
            return "has the Upk-Bridge extract marker";
        if (known is { Count: > 0 })
        {
            var code = Source.CodeLines(text);
            var copied = new HashSet<int>();
            foreach (var (line, hash) in Windows(code))
                if (known.Contains(hash)) copied.UnionWith(Enumerable.Range(line, Window));
            if (copied.Count > 0)
                return $"matches game code: {copied.Count} of {code.Count} code lines, starting \"{Shorten(code[copied.Min()])}\"";
        }
        return null;
        static string Shorten(string s) => s.Length <= 50 ? s : s[..50] + "...";
    }

    public static string Install(string repo)
    {
        string dll = Path.Combine(AppContext.BaseDirectory, "upk-bridge.dll").Replace('\\', '/');
        string hooks = Path.GetFullPath(Path.Combine(repo, Git(repo, "rev-parse", "--git-path", "hooks").Trim()));
        Directory.CreateDirectory(hooks);
        var done = new List<string>();
        foreach (var (hook, mode) in new[] { ("pre-commit", "staged"), ("pre-push", "push \"$1\" \"$2\"") })
        {
            string file = Path.Combine(hooks, hook);
            if (File.Exists(file) && !File.ReadAllText(file).Contains("Upk-Bridge guard"))
                throw new UserError($"{file} already exists and is not ours. Add this line to it yourself:\n  dotnet \"{dll}\" guard {mode} || exit 1");
            File.WriteAllText(file, $"""
                #!/bin/sh
                # Upk-Bridge guard: stops game code and game packages from being published.
                tool="{dll}"
                if [ ! -f "$tool" ]; then
                    echo "Upk-Bridge guard: $tool is missing. Rebuild Upk-Bridge, or remove this hook ($0)." >&2
                    exit 1
                fi
                exec dotnet "$tool" guard {mode}

                """.Replace("\r\n", "\n"));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, (UnixFileMode)0b111_101_101);
            done.Add(file);
        }
        return "Installed " + string.Join(" and ", done);
    }

    static ProcessStartInfo GitCommand(string repo, string[] args)
    {
        var p = new ProcessStartInfo("git") { WorkingDirectory = repo, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
        p.ArgumentList.Add("-c");
        p.ArgumentList.Add("core.quotepath=off");
        foreach (string a in args) p.ArgumentList.Add(a);
        return p;
    }

    public static string Git(string repo, params string[] args)
    {
        using var p = Process.Start(GitCommand(repo, args))!;
        var error = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0 ? output : throw new UserError("git: " + error.Result.Trim());
    }

    /// <summary>Reads many objects through one "git cat-file --batch"; null for anything that is not a file.</summary>
    static List<byte[]?> Contents(string repo, IEnumerable<string> ids)
    {
        var info = GitCommand(repo, ["cat-file", "--batch"]);
        info.RedirectStandardInput = true;
        info.RedirectStandardError = false;
        using var p = Process.Start(info)!;
        var stream = new BufferedStream(p.StandardOutput.BaseStream, 1 << 16);
        var result = new List<byte[]?>();
        foreach (string id in ids)
        {
            p.StandardInput.Write(id + "\n");
            p.StandardInput.Flush();
            var head = new StringBuilder();
            for (int c; (c = stream.ReadByte()) != '\n';) head.Append(c >= 0 ? (char)c : throw new UserError("git cat-file stopped early."));
            string[] h = head.ToString().Split(' ');
            if (h.Length != 3) throw new UserError("git cat-file: " + head);
            var data = new byte[int.Parse(h[2])];
            stream.ReadExactly(data);
            stream.ReadByte();
            result.Add(h[1] == "blob" ? data : null);
        }
        p.StandardInput.Close();
        p.WaitForExit();
        return result;
    }
}
