using System.Text;
using System.Text.RegularExpressions;

namespace UpkBridge;

/// <summary>Works on UnrealScript text: makes compile stubs, and reads declarations so two versions can be compared.</summary>
static class Source
{
    static readonly Regex Callable = new(@"^\s*(?!//)[^=;{}]*?\b(function|event|delegate|(?:pre|post)?operator(?:\(\d+\))?)\s+(?<rest>[^(]*?)\(", RegexOptions.Compiled);
    static readonly Regex StateLine = new(@"^(?:auto\s+|simulated\s+)*state\s*(\(\))?\s*\w+", RegexOptions.Compiled);

    /// <summary>
    /// Keeps what the compiler needs (class line, constants, enums, structs, variables, signatures, states) and drops
    /// function bodies, state code, replication and default values.
    /// </summary>
    public static string Stub(string text)
    {
        // A state without functions is printed with its first line of code on the brace line; give the brace its own.
        string[] lines = Regex.Replace(text.Replace("\r\n", "\n"), @"^([ \t]*\{)[ \t]*(?=[^\s}])", "$1\n", RegexOptions.Multiline).Split('\n');
        var o = new StringBuilder();
        bool inState = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i], trimmed = line.Trim();
            string indent = line[..(line.Length - line.TrimStart().Length)];
            bool block = i + 1 < lines.Length && lines[i + 1].TrimEnd() == indent + "{";
            if (trimmed.StartsWith("//")) continue;
            if (trimmed is "defaultproperties" or "replication" or "structdefaultproperties" or "structcpptext" or "cpptext" && block)
            {
                i = End(i + 1, indent);
                continue;
            }
            if (Callable.Match(line) is { Success: true } m)
            {
                if (!block) { o.Append(line).Append('\n'); continue; }
                bool returns = m.Groups["rest"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length > 1;
                o.Append(line).Append('\n').Append(indent).Append("{\n");
                if (returns) o.Append(indent).Append("\treturn ReturnValue;\n");
                o.Append(indent).Append("}\n");
                i = End(i + 1, indent);
                continue;
            }
            if (!inState && indent == "" && StateLine.IsMatch(line) && block)
            {
                o.Append(line).Append("\n{\n");
                inState = true;
                i++;
                continue;
            }
            if (inState && line.TrimEnd() is "}" or "};") { inState = false; o.Append("}\n"); continue; }
            if (inState && !trimmed.StartsWith("ignores ")) continue;       // labels and state code
            if (trimmed == "" && (o.Length == 0 || o[^1] == '\n' && o.Length > 1 && o[^2] == '\n')) continue;
            o.Append(line).Append('\n');
        }
        return o.ToString().TrimEnd() + "\n";

        int End(int open, string indent)
        {
            for (int j = open + 1; j < lines.Length; j++)
                if (lines[j].StartsWith(indent + "}")) return j;
            return lines.Length;
        }
    }

    public record Declarations(Dictionary<string, string[]> Enums, Dictionary<string, string> Constants, Dictionary<string, string> Functions,
        Dictionary<string, string> Variables, Dictionary<string, Dictionary<string, string>> Structs);

    public static Declarations Read(string text)
    {
        var I = StringComparer.OrdinalIgnoreCase;
        var d = new Declarations(new(I), new(I), new(I), new(I), new(I));
        text = Regex.Replace(Regex.Replace(text, @"/\*.*?\*/", " ", RegexOptions.Singleline), @"//[^\n]*", "");
        foreach (Match m in Regex.Matches(text, @"\benum\s+(\w+)\s*(?:<[^>]*>)?\s*\{([^}]*)\}", RegexOptions.IgnoreCase))
            d.Enums[m.Groups[1].Value] = Regex.Replace(m.Groups[2].Value, "<[^>]*>", "").Split(',')
                .Select(v => v.Trim()).Where(v => v != "").ToArray();
        foreach (Match m in Regex.Matches(text, @"^\s*const\s+(\w+)\s*=\s*([^;]+);", RegexOptions.IgnoreCase | RegexOptions.Multiline))
            d.Constants[m.Groups[1].Value] = Regex.Replace(m.Groups[2].Value, @"\s", "").Trim('"');
        text = ReadStructs(WithoutStates(text), d);
        ReadVariables(text, d.Variables);
        foreach (Match m in Regex.Matches(text, @"\b(?:function|event|delegate)\s+(?:(?<type>[\w.]+(?:\s*<[^()]*?>)?)\s+)?(?<name>\w+)\s*\(", RegexOptions.IgnoreCase))
        {
            int open = m.Index + m.Length, depth = 1, end = open;
            for (; end < text.Length && depth > 0; end++) depth += text[end] == '(' ? 1 : text[end] == ')' ? -1 : 0;
            d.Functions.TryAdd(m.Groups["name"].Value,
                $"{Squash(m.Groups["type"].Value)}({string.Join(",", Parameters(text[open..(end - 1)]))})");
        }
        return d;
    }

    /// <summary>Takes the structs out of the text, so what is left holds only the class's own variables.</summary>
    static string ReadStructs(string text, Declarations d)
    {
        while (Regex.Match(text, @"^[ \t]*struct\s+(?:\w+\s+)*?(?<name>\w+)(?:\s+extends\s+[\w.]+)?\s*\{", RegexOptions.Multiline | RegexOptions.IgnoreCase) is { Success: true } m)
        {
            int depth = 1, end = m.Index + m.Length;
            for (; end < text.Length && depth > 0; end++) depth += text[end] == '{' ? 1 : text[end] == '}' ? -1 : 0;
            var members = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ReadVariables(text[(m.Index + m.Length)..end], members);
            d.Structs.TryAdd(m.Groups["name"].Value, members);
            text = text.Remove(m.Index, end - m.Index);
        }
        return text;
    }

    static void ReadVariables(string text, Dictionary<string, string> into)
    {
        string[] skip = ["public", "private", "protected", "privatewrite", "protectedwrite", "config", "globalconfig", "localized", "const", "transient",
            "native", "export", "editinline", "editinlineuse", "editconst", "noimport", "noclear", "noexport", "duplicatetransient", "nontransactional",
            "repnotify", "input", "init", "component", "interp", "databinding", "editoronly", "notforconsole", "editfixedsize", "editinlinenotify", "crosslevelpassive",
            "crosslevelactive", "serializetext", "archetype", "deprecated", "repretry", "allowabstract", "edithide", "edittextbox", "instanced"];
        foreach (Match m in Regex.Matches(text, @"^[ \t]*var\s*(?:\([^)]*\))?\s*(?<rest>[^;{]+);", RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            string rest = Regex.Replace(Regex.Replace(m.Groups["rest"].Value, @"\s*([<>])\s*", "$1"), @"\s*(\[[^\]]*\])", "$1");
            int split = TypeEnd(rest = SkipWords(rest));
            string type = Squash(Regex.Replace(rest[..split], @"<(?:config|globalconfig|init|export|editinline)\s+", "<", RegexOptions.IgnoreCase));
            foreach (string name in rest[split..].Split(','))
                if (Regex.Match(name.Trim(), @"^(\w+)(\[(\w+)\])?$") is { Success: true } n)
                    into.TryAdd(n.Groups[1].Value, type + (n.Groups[2].Success ? $"[{n.Groups[3].Value}]" : ""));
        }

        string SkipWords(string t)
        {
            while (Regex.Match(t, @"^(\w+)(?:\{[^}]*\})?\s+") is { Success: true } w && skip.Contains(w.Groups[1].Value.ToLowerInvariant())) t = t[w.Length..];
            return t;
        }

        static int TypeEnd(string t)
        {
            int depth = 0, i = 0;
            for (; i < t.Length; i++)
            {
                depth += t[i] == '<' ? 1 : t[i] == '>' ? -1 : 0;
                if (depth == 0 && (t[i] == '>' || char.IsWhiteSpace(t[i]))) return t[i] == '>' ? i + 1 : i;
            }
            return i;
        }
    }

    static string WithoutStates(string text)
    {
        while (Regex.Match(text, @"^[ \t]*(?:auto\s+|simulated\s+)*state\s*(?:\(\))?\s*\w+[^;{]*\{", RegexOptions.Multiline | RegexOptions.IgnoreCase) is { Success: true } m)
        {
            int depth = 1, end = m.Index + m.Length;
            for (; end < text.Length && depth > 0; end++) depth += text[end] == '{' ? 1 : text[end] == '}' ? -1 : 0;
            text = text.Remove(m.Index, end - m.Index);
        }
        return text;
    }

    /// <summary>Type, "out" and "optional" of each parameter: what a caller's compiled code depends on.</summary>
    static IEnumerable<string> Parameters(string list)
    {
        int depth = 0, start = 0;
        for (int i = 0; i <= list.Length; i++)
        {
            char c = i < list.Length ? list[i] : ',';
            depth += c is '(' or '<' ? 1 : c is ')' or '>' ? -1 : 0;
            if (c != ',' || (depth > 0 && i < list.Length)) continue;
            string p = Regex.Replace(list[start..i].Split('=')[0], @"\s*([<>])\s*", "$1").Replace(">", "> ").Trim();
            start = i + 1;
            if (p == "") continue;
            string[] w = p.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            string[] skip = ["optional", "out", "coerce", "const", "skip", "init", "export", "editinline", "noinit", "native", "component"];
            string type = Squash(string.Join(" ", w[..^1].Where(x => !skip.Contains(x.ToLowerInvariant()))));
            yield return (w.Contains("optional", StringComparer.OrdinalIgnoreCase) ? "optional " : "")
                + (w.Contains("out", StringComparer.OrdinalIgnoreCase) ? "out " : "") + type;
        }
    }

    static string Squash(string type)
    {
        type = Regex.Replace(Regex.Replace(type, @"\s", ""), @"\b\w+\.", "").ToLowerInvariant();
        return type.StartsWith("class<") && type == "class<object>" ? "class" : type;
    }

    /// <summary>Lines reduced to code only, so spacing, comments and brace style don't hide a copy.</summary>
    public static List<string> CodeLines(string text) => text.Split('\n')
        .Select(l => Regex.Replace(Regex.Replace(l, "//.*", ""), @"\s", "").ToLowerInvariant())
        .Where(l => l.Length >= 8).ToList();
}
