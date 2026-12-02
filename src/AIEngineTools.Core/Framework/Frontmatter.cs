using System.Text.RegularExpressions;

namespace AIEngineTools.Core.Framework;

public sealed record FrontmatterDocument(IReadOnlyDictionary<string, object> Fields, string Body, bool HasFrontmatter)
{
    public string? Get(string key) => Fields.TryGetValue(key, out var v) ? v as string ?? (v is List<string> l ? string.Join(", ", l) : v.ToString()) : null;

    public IReadOnlyList<string> GetList(string key) => Fields.TryGetValue(key, out var v) switch
    {
        false => [],
        true when v is List<string> l => l,
        true when v is string s => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        _ => [],
    };

    public bool GetBool(string key) => string.Equals(Get(key), "true", StringComparison.OrdinalIgnoreCase);
}

// Subset of YAML used by Claude Code frontmatter: scalars, quoted strings, inline lists, "- item" lists, folded ">" text.
public static partial class Frontmatter
{
    public static FrontmatterDocument Parse(string text)
    {
        var normalized = text.Replace("\r\n", "\n");
        if (!normalized.StartsWith("---\n", StringComparison.Ordinal))
        {
            return new FrontmatterDocument(new Dictionary<string, object>(), normalized, false);
        }
        var end = normalized.IndexOf("\n---", 4, StringComparison.Ordinal);
        if (end < 0)
        {
            throw new FormatException("frontmatter has no closing '---'");
        }
        var fields = new Dictionary<string, object>(StringComparer.Ordinal);
        string? listKey = null;
        string? foldKey = null;
        foreach (var raw in normalized[4..end].Split('\n'))
        {
            if (raw.Trim().Length == 0 || raw.TrimStart().StartsWith('#'))
            {
                continue;
            }
            if (foldKey is not null && (raw.StartsWith("  ", StringComparison.Ordinal) || raw.StartsWith('\t')))
            {
                fields[foldKey] = ((string)fields[foldKey] + " " + raw.Trim()).Trim();
                continue;
            }
            foldKey = null;
            var item = ListItem().Match(raw);
            if (item.Success && listKey is not null)
            {
                ((List<string>)fields[listKey]).Add(Unquote(item.Groups[1].Value));
                continue;
            }
            var kv = KeyValue().Match(raw);
            if (!kv.Success)
            {
                throw new FormatException($"invalid frontmatter line: {raw}");
            }
            var key = kv.Groups[1].Value;
            var value = kv.Groups[2].Value.Trim();
            listKey = null;
            if (value.Length == 0)
            {
                fields[key] = new List<string>();
                listKey = key;
            }
            else if (value is ">" or "|" or ">-" or "|-")
            {
                fields[key] = "";
                foldKey = key;
            }
            else if (value.StartsWith('[') && value.EndsWith(']'))
            {
                fields[key] = value[1..^1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Unquote).ToList();
            }
            else
            {
                fields[key] = Unquote(value);
            }
        }
        var bodyStart = normalized.IndexOf('\n', end + 1);
        return new FrontmatterDocument(fields, bodyStart < 0 ? "" : normalized[(bodyStart + 1)..], true);
    }

    private static string Unquote(string v)
    {
        v = v.Trim();
        return v.Length >= 2 && ((v[0] == '"' && v[^1] == '"') || (v[0] == '\'' && v[^1] == '\'')) ? v[1..^1] : v;
    }

    [GeneratedRegex(@"^\s*-\s+(.*)$")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"^([A-Za-z_][\w-]*)\s*:(.*)$")]
    private static partial Regex KeyValue();
}
