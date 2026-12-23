using System.Diagnostics;
using System.Text;

namespace UpkBridge;

/// <summary>Checks that need no game files. All sample code here is made up.</summary>
static class SelfTest
{
    public static int Run(TextWriter o)
    {
        int failed = 0;
        string? home = Environment.GetEnvironmentVariable("UPK_BRIDGE_HOME");
        string temp = Directory.CreateTempSubdirectory("upk-bridge-").FullName;
        void Check(string what, bool ok) { o.WriteLine($"{(ok ? "ok    " : "FAILED")} {what}"); if (!ok) failed++; }
        bool Refused(Action a) { try { a(); return false; } catch (UserError) { return true; } }
        try
        {
            // 'abcd' as literals, then an overlapping copy of 8 bytes from 4 back, then the end code
            byte[] packed = [17 + 4, .. "abcd"u8, 0xEC, 0x00, 0x11, 0x00, 0x00];
            Check("LZO: literals, overlapping copy, end code", Encoding.ASCII.GetString(Lzo.Decompress(packed, 12)) == "abcdabcdabcd");
            Check("LZO: damaged data is refused", Throws(() => Lzo.Decompress([17 + 4, .. "abcd"u8, 0xFC, 0xFF, 0x11, 0, 0], 12)));

            const string sample = "class Sample extends Actor;\n\nconst LIMIT = 4;\n\nenum EKind\n{\n\teKind_One,\n\teKind_Two\n};\n\nvar int Count;\n\n"
                + "function int Twice(int N)\n{\n\tlocal int R;\n\n\tif(N > 0)\n\t{\n\t\tR = N * 2;\n\t}\n\treturn R;\n}\n\nfunction Nothing();\n\n"
                + "auto state Waiting\n{\n\tignores Tick;\n\n\tfunction bool Done(optional out int A)\n\t{\n\t\treturn A > 1;\n\t}\nBegin:\n\tSleep(1.0);\n\tstop;\n}\n\ndefaultproperties\n{\n\tCount=3\n}\n";
            string stub = Source.Stub(sample);
            Check("stub keeps declarations", new[] { "const LIMIT = 4;", "eKind_Two", "var int Count;", "function int Twice(int N)", "function Nothing();", "auto state Waiting", "ignores Tick;", "function bool Done(" }.All(stub.Contains));
            Check("stub drops code and defaults", !new[] { "N * 2", "local", "A > 1", "Sleep", "Begin:", "Count=3", "defaultproperties" }.Any(stub.Contains));
            Check("stub braces balance", stub.Count(c => c == '{') == stub.Count(c => c == '}'));
            var d = Source.Read(sample);
            Check("reads enums, constants and signatures", d.Enums["EKind"].SequenceEqual(["eKind_One", "eKind_Two"]) && d.Constants["LIMIT"] == "4" && d.Functions["Twice"] == "int(int)");

            string repo = Path.Combine(temp, "repo"), outside = Path.Combine(temp, "outside");
            Directory.CreateDirectory(repo);
            Guard.Git(repo, "init", "-q");
            Environment.SetEnvironmentVariable("UPK_BRIDGE_HOME", Path.Combine(repo, "deep", "extracts"));
            Check("extracting into a repository is refused", Refused(() => Store.Folder("x")) && !Directory.Exists(Path.Combine(repo, "deep")));
            string link = Path.Combine(temp, "link");
            if (OperatingSystem.IsWindows())     // a junction, which needs no special rights
                Process.Start(new ProcessStartInfo("cmd", $"/c mklink /J \"{link}\" \"{repo}\"") { RedirectStandardOutput = true })!.WaitForExit();
            else Directory.CreateSymbolicLink(link, repo);
            Environment.SetEnvironmentVariable("UPK_BRIDGE_HOME", Path.Combine(link, "sub", "extracts"));
            Check("extracting through a link into a repository is refused", Directory.Exists(Path.Combine(link, ".git")) && Refused(() => Store.Folder("x")));
            Directory.CreateDirectory(Path.Combine(repo, "sub"));
            Directory.Delete(link);
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("cmd", $"/c mklink /J \"{link}\" \"{Path.Combine(repo, "sub")}\"") { RedirectStandardOutput = true })!.WaitForExit();
            else Directory.CreateSymbolicLink(link, Path.Combine(repo, "sub"));
            Environment.SetEnvironmentVariable("UPK_BRIDGE_HOME", Path.Combine(link, "extracts"));
            Check("also when the link points below the repository's top", Directory.Exists(link) && Refused(() => Store.Folder("x")));
            Directory.Delete(link);
            Environment.SetEnvironmentVariable("UPK_BRIDGE_HOME", outside);
            Check("a set cannot climb out of the extract folder", Refused(() => Store.Folder("..", "elsewhere")));
            Store.Folder("Default");
            Guard.Git(outside, "init", "-q");
            File.WriteAllText(Path.Combine(outside, "Default", "A.uc"), "x");
            Check("git ignores the extract folder even after git init", Guard.Git(outside, "status", "--porcelain").Trim() == "");
            Directory.Move(Path.Combine(outside, ".git"), Path.Combine(temp, "old-git"));

            Guard.Remember([sample]);
            List<string> Blocked(string name, string text)
            {
                File.WriteAllText(Path.Combine(repo, name), text);
                Guard.Git(repo, "add", "-A");
                var hits = Guard.Scan(repo, "staged", out _, out _).Select(f => f.Path).ToList();
                Guard.Git(repo, "rm", "-q", "-f", "--cached", name);
                File.Delete(Path.Combine(repo, name));
                return hits;
            }
            Check("guard: marked file", Blocked("a.txt", Store.Notice + "\nx\n").Count == 1);
            Check("guard: copied code without the marker, restyled", Blocked("b.uc", "// my file\n" + sample.Replace("\t", "    ").Replace("(", " ( ")).Count == 1);
            Check("guard: own code passes", Blocked("c.uc", "class Mine extends Actor;\nvar int Total;\nfunction int Triple(int N)\n{\n\treturn N * 3;\n}\nfunction Go()\n{\n\tTotal = Triple(4);\n\tLog(Total);\n}\n").Count == 0);
            Check("guard: package under another name", Guard.Check("notes.dat", [0xC1, 0x83, 0x2A, 0x9E, 0, 0]) != null);

            File.WriteAllText(Path.Combine(repo, "d.uc"), Store.Notice);
            Guard.Git(repo, "add", "-A");
            Guard.Git(repo, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "-q", "-m", "x");
            Guard.Git(repo, "rm", "-q", "d.uc");
            Guard.Git(repo, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "-q", "-m", "y");
            Check("guard: code that was committed, then deleted, still blocks a push", Guard.Scan(repo, "unpushed", out _, out _).Count == 1);
        }
        finally
        {
            Environment.SetEnvironmentVariable("UPK_BRIDGE_HOME", home);
            foreach (string f in Directory.EnumerateFiles(temp, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                File.SetAttributes(f, FileAttributes.Normal);
            if (Directory.Exists(Path.Combine(temp, "link"))) Directory.Delete(Path.Combine(temp, "link"));
            Directory.Delete(temp, true);
        }
        o.WriteLine(failed == 0 ? "All checks passed." : $"{failed} failed.");
        return failed == 0 ? 0 : 1;
        static bool Throws(Action a) { try { a(); return false; } catch { return true; } }
    }
}
