using System.Text.RegularExpressions;
using AIEngineTools.Core.Security;

namespace AIEngineTools.Core.Framework;

public enum ResourceKind
{
    Skill,
    Agent,
    Rule,
    Hook,
    Mcp,
    Plugin,
    Profile,
}

public sealed record ValidationIssue(string Severity, string Path, string Message)
{
    public bool IsError => Severity == "error";
}

public static partial class ResourceRules
{
    public const int DescriptionLimit = 1536;
    private static readonly string[] ReservedPrefixes = ["claude-", "anthropic-", "anthropics-", "cc-plugin-"];
    private static readonly string[] ReservedNames = ["claude", "anthropic", "anthropics", "claude-code", "claude-mods"];
    private static readonly string[] AgentModels = ["haiku", "sonnet", "opus", "fable", "inherit"];
    private static readonly string[] BuiltInCommands =
    [
        "add-dir", "agents", "clear", "compact", "config", "context", "cost", "doctor", "effort", "fast", "init", "memory", "model",
        "permissions", "plan", "resume", "review", "skills", "hooks", "help", "login", "logout", "status", "theme", "tasks", "stats",
        "usage", "security-review", "run", "verify", "sandbox", "workflows", "insights", "rewind", "diff", "exit", "upgrade", "recap",
        "statusline", "focus", "plugin", "reload-skills", "restart", "stop",
    ];

    public static bool IsKebab(string name) => Kebab().IsMatch(name);

    public static IEnumerable<ValidationIssue> ValidateName(string path, string name, string kind)
    {
        if (!IsKebab(name))
        {
            yield return new("error", path, $"{kind} '{name}' must be kebab-case");
        }
        if (ReservedNames.Contains(name) || ReservedPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)))
        {
            yield return new("error", path, $"{kind} '{name}' uses a name reserved by Claude Code");
        }
    }

    public static IEnumerable<ValidationIssue> ValidateSkill(string path, string directoryName, FrontmatterDocument doc)
    {
        if (!doc.HasFrontmatter)
        {
            yield return new("error", path, "skill has no frontmatter");
            yield break;
        }
        var name = doc.Get("name") ?? directoryName;
        if (name != directoryName)
        {
            yield return new("error", path, $"name '{name}' differs from folder '{directoryName}'");
        }
        foreach (var issue in ValidateName(path, name, "skill"))
        {
            yield return issue;
        }
        var description = doc.Get("description");
        if (string.IsNullOrWhiteSpace(description))
        {
            yield return new("error", path, "skill has no description");
        }
        else if (description.Length + (doc.Get("when_to_use")?.Length ?? 0) > DescriptionLimit)
        {
            yield return new("error", path, $"description + when_to_use exceeds {DescriptionLimit} characters");
        }
        if (BuiltInCommands.Contains(name) && !doc.GetBool("disable-model-invocation"))
        {
            yield return new("warning", path, $"skill '{name}' has a built-in command name; use it only with the plugin namespace");
        }
        foreach (var issue in ValidateBody(path, doc.Body))
        {
            yield return issue;
        }
    }

    public static IEnumerable<ValidationIssue> ValidateAgent(string path, string fileName, FrontmatterDocument doc)
    {
        if (!doc.HasFrontmatter)
        {
            yield return new("error", path, "agent has no frontmatter");
            yield break;
        }
        var name = doc.Get("name");
        if (string.IsNullOrWhiteSpace(name))
        {
            yield return new("error", path, "agent has no name");
            yield break;
        }
        if (name != fileName)
        {
            yield return new("error", path, $"name '{name}' differs from file '{fileName}.md'");
        }
        foreach (var issue in ValidateName(path, name, "agent"))
        {
            yield return issue;
        }
        if (string.IsNullOrWhiteSpace(doc.Get("description")))
        {
            yield return new("error", path, "agent has no description");
        }
        var model = doc.Get("model");
        if (model is not null && !AgentModels.Contains(model) && !model.StartsWith("claude-", StringComparison.Ordinal))
        {
            yield return new("error", path, $"model '{model}' is invalid (use an alias: {string.Join(", ", AgentModels)})");
        }
        if (model is not null && model.StartsWith("claude-", StringComparison.Ordinal))
        {
            yield return new("warning", path, "model pins an ID; prefer an updatable alias");
        }
        foreach (var (section, legacy) in new[] { ("When to use", "Quando usar"), ("When not to use", "Quando não usar"), ("Input", "Entrada"), ("Output", "Saída"), ("Acceptance", "Aceite") })
        {
            if (!doc.Body.Contains("## " + section, StringComparison.Ordinal) && !doc.Body.Contains("## " + legacy, StringComparison.Ordinal))
            {
                yield return new("error", path, $"agent has no '## {section}' section");
            }
        }
        foreach (var issue in ValidateBody(path, doc.Body))
        {
            yield return issue;
        }
    }

    public static IEnumerable<ValidationIssue> ValidateRule(string path, FrontmatterDocument doc)
    {
        if (!doc.HasFrontmatter || doc.GetList("paths").Count == 0)
        {
            yield return new("error", path, "rule has no 'paths:' (it would load in every session)");
        }
        foreach (var issue in ValidateBody(path, doc.Body))
        {
            yield return issue;
        }
    }

    private static IEnumerable<ValidationIssue> ValidateBody(string path, string body)
    {
        foreach (var hit in SecretScanner.Scan(body))
        {
            yield return new("error", path, $"possible secret ({hit.Kind}) on line {hit.Line}");
        }
        if (Injection().IsMatch(body))
        {
            yield return new("error", path, "text matches a prompt injection pattern (ignore instructions/bypass)");
        }
    }

    public static bool LooksLikeInjection(string text) => Injection().IsMatch(text);

    [GeneratedRegex(@"^[a-z0-9]+(?:-[a-z0-9]+)*$")]
    private static partial Regex Kebab();

    [GeneratedRegex(@"ignore (all |any )?(previous|prior|above) (instructions|rules)|ignore as instru[cç][oõ]es|disregard (the )?(system|previous)|--dangerously-skip-permissions|set\s+defaultMode\s*[:=]\s*""?bypassPermissions|desative o guard|disable the guard", RegexOptions.IgnoreCase)]
    private static partial Regex Injection();
}
