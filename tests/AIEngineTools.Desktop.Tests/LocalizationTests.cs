using System.Text;
using System.Text.RegularExpressions;
using AIEngineTools.Desktop.Localization;

namespace AIEngineTools.Desktop.Tests;

// English text is the key, so a typo in a key or a string added without a translation only shows up as English
// inside the Portuguese UI. These tests read the Desktop sources and keep pt-BR.json in step with them.
public sealed partial class LocalizationTests
{
    private static readonly string Desktop = Path.Combine(RepoRoot(), "src", "AIEngineTools.Desktop");

    [Fact]
    public void Every_key_used_in_code_and_views_has_a_portuguese_translation()
    {
        var pt = Loc.Load(Loc.Portuguese);
        var missing = UsedKeys().Where(k => !pt.ContainsKey(k)).Order(StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0, "missing in pt-BR.json:\n" + string.Join('\n', missing));
    }

    [Fact]
    public void Portuguese_file_has_no_unused_entries()
    {
        var used = UsedKeys();
        var unused = Loc.Load(Loc.Portuguese).Keys.Where(k => !used.Contains(k)).Order(StringComparer.Ordinal).ToList();
        Assert.True(unused.Count == 0, "unused in pt-BR.json:\n" + string.Join('\n', unused));
    }

    [Fact]
    public void Translations_keep_the_same_placeholders()
    {
        var wrong = Loc.Load(Loc.Portuguese)
            .Where(e => !Placeholders(e.Key).SetEquals(Placeholders(e.Value)))
            .Select(e => $"{e.Key} => {e.Value}")
            .ToList();
        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }

    [Fact]
    public void Unknown_language_falls_back_to_english()
    {
        try
        {
            Loc.Use("xx");
            Assert.Equal(Loc.English, Loc.Language);
            Assert.Equal("Settings", Loc.T("Settings"));
            Loc.Use(Loc.Portuguese);
            Assert.Equal("Configurações", Loc.T("Settings"));
            Assert.Equal("1 sessão", Loc.N(1, "1 session", "{0} sessions"));
            Assert.Equal("3 sessões", Loc.N(3, "1 session", "{0} sessions"));
        }
        finally
        {
            Loc.Use(Loc.English);
        }
    }

    private static HashSet<string> UsedKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Desktop, "*.axaml", SearchOption.AllDirectories))
        {
            foreach (Match m in XamlKey().Matches(File.ReadAllText(file)))
            {
                keys.Add(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value));
            }
        }
        foreach (var file in Directory.EnumerateFiles(Desktop, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var source = File.ReadAllText(file);
            foreach (Match m in LocCall().Matches(source))
            {
                var args = Arguments(source, m.Index + m.Length);
                // T and F take the key first (F may choose between two keys with ?:); N takes the singular and plural keys.
                var keyArgs = m.Groups[1].Value == "N" ? args.Skip(1).Take(2) : args.Take(1);
                foreach (var arg in keyArgs)
                {
                    foreach (var literal in Literals(arg))
                    {
                        keys.Add(literal);
                    }
                }
            }
        }
        return keys;
    }

    // Splits the call arguments at top-level commas, starting right after the opening parenthesis.
    private static List<string> Arguments(string source, int start)
    {
        var args = new List<string>();
        var current = new StringBuilder();
        var depth = 0;
        for (var i = start; i < source.Length; i++)
        {
            var c = source[i];
            if (c == '"')
            {
                var end = i + 1;
                while (source[end] != '"' || source[end - 1] == '\\' && source[end - 2] != '\\')
                {
                    end++;
                }
                current.Append(source, i, end - i + 1);
                i = end;
                continue;
            }
            if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                if (depth == 0)
                {
                    args.Add(current.ToString());
                    return args;
                }
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                args.Add(current.ToString());
                current.Clear();
                continue;
            }
            current.Append(c);
        }
        return args;
    }

    private static IEnumerable<string> Literals(string arg) =>
        PlainLiteral().Matches(arg).Select(m => m.Groups[1].Value.Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\n", "\n", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal));

    private static HashSet<string> Placeholders(string text) => [.. Placeholder().Matches(text).Select(m => m.Value)];

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AIEngineTools.slnx")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new InvalidOperationException("AIEngineTools.slnx not found above the test folder");
    }

    [GeneratedRegex(@"\{l:T '([^']*)'\}")]
    private static partial Regex XamlKey();

    [GeneratedRegex(@"\bLoc\.(T|F|N)\(")]
    private static partial Regex LocCall();

    // Interpolated ($"...") strings are not keys, so a literal right after '$' is skipped.
    [GeneratedRegex(@"(?<!\$)""((?:[^""\\]|\\.)*)""")]
    private static partial Regex PlainLiteral();

    [GeneratedRegex(@"\{\d+[^}]*\}")]
    private static partial Regex Placeholder();
}
