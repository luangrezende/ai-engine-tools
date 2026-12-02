using System.Text.RegularExpressions;
using AIEngineTools.Application.Framework;
using AIEngineTools.Application.Sync;

namespace AIEngineTools.Application.Insights;

public sealed record ResourceChange(string Version, DateTimeOffset At, string Change);

public static class ResourceHistory
{
    // Compares the content signature of the resource (a file, or every file under a skill folder) between consecutive releases.
    public static IReadOnlyList<ResourceChange> For(IReadOnlyList<ReleaseManifest> releases, string frameworkRelative, bool folder)
    {
        string Signature(ReleaseManifest r) => string.Join('\n', r.Files
            .Where(kv => folder ? kv.Key.StartsWith(frameworkRelative + "/", StringComparison.Ordinal) : kv.Key == frameworkRelative)
            .OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value));
        var list = new List<ResourceChange>();
        string? previous = null;
        foreach (var r in releases.OrderBy(r => Core.Text.SemVer.Parse(r.Version)))
        {
            var current = Signature(r);
            if (current != previous && !(previous is null && current.Length == 0))
            {
                list.Add(new ResourceChange(r.Version, r.CreatedAt, previous is null ? "introduced" : current.Length == 0 ? "removed" : "changed"));
            }
            previous = current;
        }
        list.Reverse();
        return list;
    }
}

public sealed record SimilarPair(string A, string B, double Score);

public static class AgentRedundancy
{
    private static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
    {
        "para", "como", "quando", "uso", "com", "uma", "que", "dos", "das", "nos", "nas", "pelo", "pela", "sobre", "sempre", "qualquer", "também", "mais", "mudança",
        "this", "that", "with", "when", "from", "agent", "the", "and", "for", "use", "only", "read", "project", "projects", "code", "rules", "returns", "findings", "edits", "usar", "projeto", "código", "devolve", "achados", "não", "edita", "somente", "leitura", "projetos", "regras",
    };

    public static IReadOnlyList<SimilarPair> Find(IEnumerable<AgentInfo> agents, double threshold = 0.3)
    {
        var tokens = agents.Select(a => (a.Name, Set: Tokenize(a.Description))).ToList();
        var pairs = new List<SimilarPair>();
        for (var i = 0; i < tokens.Count; i++)
        {
            for (var j = i + 1; j < tokens.Count; j++)
            {
                var score = Jaccard(tokens[i].Set, tokens[j].Set);
                if (score >= threshold)
                {
                    pairs.Add(new SimilarPair(tokens[i].Name, tokens[j].Name, Math.Round(score, 2)));
                }
            }
        }
        return pairs.OrderByDescending(p => p.Score).ToList();
    }

    public static HashSet<string> Tokenize(string text) =>
        Regex.Matches(text.ToLowerInvariant(), @"[\p{L}][\p{L}\d\-]{3,}").Select(m => m.Value).Where(w => !Stop.Contains(w)).ToHashSet(StringComparer.Ordinal);

    public static double Jaccard(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 || b.Count == 0)
        {
            return 0;
        }
        return (double)a.Intersect(b).Count() / a.Union(b).Count();
    }
}

public sealed record RuleConflict(string A, string B, string Kind, string Detail);

public static partial class RuleConflicts
{
    public const string LikelyContradiction = "likely contradiction";
    public const string Precedence = "Precedence in Claude Code: project instructions (CLAUDE.md and project rules) beat the rule synced by the profile, which beats the user's global one (~/.claude). On a contradiction the model does not pick by rule: adjust or remove one of them.";

    private static readonly string[] Negations = ["nunca", "não ", "evite", "proibido", "sem ", "never", "avoid", "do not", "don't", "must not", "without", "forbidden"];
    private static readonly string[] Affirmations = ["sempre", "use ", "prefira", "exija", "always", "prefer", "require"];

    public static IReadOnlyList<RuleConflict> Find(IEnumerable<RuleInfo> rules)
    {
        var list = rules.Select(r => (Rule: r, Lines: SafeLines(r.Path))).ToList();
        var conflicts = new List<RuleConflict>();
        for (var i = 0; i < list.Count; i++)
        {
            for (var j = i + 1; j < list.Count; j++)
            {
                var shared = list[i].Rule.Paths.Where(a => list[j].Rule.Paths.Any(b => Overlaps(a, b))).Distinct().ToList();
                if (shared.Count == 0)
                {
                    continue;
                }
                var contradiction = Contradiction(list[i].Lines, list[j].Lines);
                conflicts.Add(contradiction is null
                    ? new RuleConflict(list[i].Rule.Name, list[j].Rule.Name, "possible conflict", "overlapping paths: " + string.Join(", ", shared))
                    : new RuleConflict(list[i].Rule.Name, list[j].Rule.Name, LikelyContradiction, $"{contradiction}; paths: {string.Join(", ", shared)}"));
            }
        }
        return conflicts.OrderByDescending(c => c.Kind == LikelyContradiction).ToList();
    }

    public static bool Overlaps(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal))
        {
            return true;
        }
        var ea = Extension().Match(a);
        var eb = Extension().Match(b);
        return ea.Success && eb.Success && ea.Groups[1].Value == eb.Groups[1].Value;
    }

    private static string? Contradiction(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        foreach (var (x, y) in new[] { (a, b), (b, a) })
        {
            foreach (var negative in x.Where(l => Negations.Any(n => l.Contains(n, StringComparison.OrdinalIgnoreCase))))
            {
                foreach (var term in Terms().Matches(negative).Select(m => m.Groups[1].Value).Distinct())
                {
                    var positive = y.FirstOrDefault(l => l.Contains('`' + term + '`', StringComparison.Ordinal)
                        && Affirmations.Any(n => l.Contains(n, StringComparison.OrdinalIgnoreCase)) && !Negations.Any(n => l.Contains(n, StringComparison.OrdinalIgnoreCase)));
                    if (positive is not null)
                    {
                        return $"`{term}`: \"{Short(negative)}\" x \"{Short(positive)}\"";
                    }
                }
            }
        }
        return null;
    }

    private static string Short(string line)
    {
        var text = line.Trim().TrimStart('-', ' ');
        return text.Length > 80 ? text[..80] + "…" : text;
    }

    private static List<string> SafeLines(string path)
    {
        try
        {
            return File.ReadAllText(path).Replace("\r\n", "\n").Split('\n').Where(l => l.TrimStart().StartsWith('-')).ToList();
        }
        catch (IOException)
        {
            return [];
        }
    }

    [GeneratedRegex(@"\*\.([A-Za-z0-9]+)$")]
    private static partial Regex Extension();

    [GeneratedRegex(@"`([^`\s]{2,40})`")]
    private static partial Regex Terms();
}

public static class TextDiff
{
    // Line diff with context; "+" added, "-" removed, "…" skipped unchanged lines.
    public static IReadOnlyList<string> Lines(string oldText, string newText, int context = 2)
    {
        var a = oldText.Replace("\r\n", "\n").Split('\n');
        var b = newText.Replace("\r\n", "\n").Split('\n');
        var table = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
        {
            for (var j = b.Length - 1; j >= 0; j--)
            {
                table[i, j] = a[i] == b[j] ? table[i + 1, j + 1] + 1 : Math.Max(table[i + 1, j], table[i, j + 1]);
            }
        }
        var all = new List<(char Op, string Text)>();
        int x = 0, y = 0;
        while (x < a.Length && y < b.Length)
        {
            if (a[x] == b[y])
            {
                all.Add((' ', a[x]));
                x++;
                y++;
            }
            else if (table[x + 1, y] >= table[x, y + 1])
            {
                all.Add(('-', a[x++]));
            }
            else
            {
                all.Add(('+', b[y++]));
            }
        }
        while (x < a.Length)
        {
            all.Add(('-', a[x++]));
        }
        while (y < b.Length)
        {
            all.Add(('+', b[y++]));
        }
        var keep = new bool[all.Count];
        for (var i = 0; i < all.Count; i++)
        {
            if (all[i].Op == ' ')
            {
                continue;
            }
            for (var k = Math.Max(0, i - context); k <= Math.Min(all.Count - 1, i + context); k++)
            {
                keep[k] = true;
            }
        }
        var result = new List<string>();
        var gap = false;
        for (var i = 0; i < all.Count; i++)
        {
            if (!keep[i])
            {
                gap = result.Count > 0;
                continue;
            }
            if (gap)
            {
                result.Add("…");
                gap = false;
            }
            result.Add($"{all[i].Op} {all[i].Text}");
        }
        return result;
    }
}

public static class RuleVersions
{
    // Old side: the rule inside the release the project has installed; falls back to the copy synced in the project.
    public static (string? Old, string Source) InstalledText(ReleaseService releases, string projectDir, string ruleName, string? installedVersion)
    {
        var version = installedVersion ?? ProjectInstaller.ReadManifest(projectDir)?.Version;
        if (version is not null)
        {
            var inRelease = Path.Combine(releases.ReleaseDir(version), "framework", "rules", ruleName + ".md");
            if (File.Exists(inRelease))
            {
                return (File.ReadAllText(inRelease), $"release {version}");
            }
        }
        var local = Path.Combine(projectDir, ".claude", "rules", "ai-engine", ruleName + ".md");
        return File.Exists(local) ? (File.ReadAllText(local), "copy in the project") : (null, "not installed");
    }
}
