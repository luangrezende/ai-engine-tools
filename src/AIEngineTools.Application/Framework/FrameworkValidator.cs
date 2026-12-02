using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AIEngineTools.Core.Framework;

namespace AIEngineTools.Application.Framework;

public sealed record ValidationReport(IReadOnlyList<ValidationIssue> Issues)
{
    public bool Ok => !Issues.Any(i => i.IsError);
    public int Errors => Issues.Count(i => i.IsError);
    public int Warnings => Issues.Count(i => !i.IsError);
}

// Deterministic gate for every framework change: nothing reaches a release without passing here.
public static partial class FrameworkValidator
{
    public static ValidationReport Validate(string frameworkRoot, string expectedVersion)
    {
        var catalog = new FrameworkCatalog(frameworkRoot);
        var issues = new List<ValidationIssue>();
        string Rel(string p) => Files.Posix(Path.GetRelativePath(frameworkRoot, p));

        foreach (var file in catalog.TextFiles())
        {
            if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !FrameworkCatalog.IsJson(file, out var error))
            {
                issues.Add(new("error", Rel(file), $"invalid JSON: {error}"));
            }
            foreach (var hit in FrameworkCatalog.SecretsIn(file))
            {
                issues.Add(new("error", Rel(file), $"possible secret ({hit.Kind}) on line {hit.Line}"));
            }
        }
        if (issues.Any(i => i.IsError && i.Message.StartsWith("invalid JSON", StringComparison.Ordinal)))
        {
            return new ValidationReport(issues);
        }

        var marketplace = Json.ReadNode(catalog.MarketplaceFile);
        if (marketplace is null)
        {
            issues.Add(new("error", ".claude-plugin/marketplace.json", "marketplace missing"));
            return new ValidationReport(issues);
        }
        foreach (var key in new[] { "name", "owner", "plugins" })
        {
            if (marketplace[key] is null)
            {
                issues.Add(new("error", ".claude-plugin/marketplace.json", $"missing required field: {key}"));
            }
        }
        var marketName = marketplace["name"]?.GetValue<string>() ?? "";
        issues.AddRange(ResourceRules.ValidateName(".claude-plugin/marketplace.json", marketName, "marketplace"));

        var plugins = new List<PluginInfo>();
        foreach (var entry in marketplace["plugins"]?.AsArray() ?? [])
        {
            var name = entry?["name"]?.GetValue<string>() ?? "";
            var source = entry?["source"]?.GetValue<string>() ?? "";
            if (!source.StartsWith("./", StringComparison.Ordinal) || source.Contains("..", StringComparison.Ordinal))
            {
                issues.Add(new("error", ".claude-plugin/marketplace.json", $"plugin {name}: source must be relative './...' without '..'"));
                continue;
            }
            var dir = Path.GetFullPath(Path.Combine(frameworkRoot, source));
            var manifestPath = Path.Combine(dir, ".claude-plugin", "plugin.json");
            var manifest = Json.ReadNode(manifestPath);
            if (manifest is null)
            {
                issues.Add(new("error", Rel(dir), "plugin has no .claude-plugin/plugin.json"));
                continue;
            }
            if (manifest["name"]?.GetValue<string>() != name)
            {
                issues.Add(new("error", Rel(manifestPath), $"plugin name differs from the entry '{name}'"));
            }
            if (manifest["version"]?.GetValue<string>() != expectedVersion)
            {
                issues.Add(new("error", Rel(manifestPath), $"plugin version differs from VERSION ({expectedVersion})"));
            }
            issues.AddRange(ResourceRules.ValidateName(Rel(manifestPath), name, "plugin"));
            plugins.Add(new PluginInfo(name, expectedVersion, "", dir, null));
        }

        var skillNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var agentNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var plugin in plugins)
        {
            var skillsDir = Path.Combine(plugin.Directory, "skills");
            if (Directory.Exists(skillsDir))
            {
                foreach (var dir in Directory.EnumerateDirectories(skillsDir))
                {
                    var file = Path.Combine(dir, "SKILL.md");
                    if (!File.Exists(file))
                    {
                        issues.Add(new("error", Rel(dir), "skill folder has no SKILL.md"));
                        continue;
                    }
                    issues.AddRange(Safe(Rel(file), () => ResourceRules.ValidateSkill(Rel(file), Path.GetFileName(dir), Frontmatter.Parse(File.ReadAllText(file)))));
                    if (!skillNames.TryAdd(Path.GetFileName(dir), plugin.Name))
                    {
                        issues.Add(new("error", Rel(file), $"duplicate skill: '{Path.GetFileName(dir)}' also in {skillNames[Path.GetFileName(dir)]}"));
                    }
                }
            }
            var agentsDir = Path.Combine(plugin.Directory, "agents");
            if (Directory.Exists(agentsDir))
            {
                foreach (var file in Directory.EnumerateFiles(agentsDir, "*.md"))
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    issues.AddRange(Safe(Rel(file), () => ResourceRules.ValidateAgent(Rel(file), name, Frontmatter.Parse(File.ReadAllText(file)))));
                    if (!agentNames.TryAdd(name, plugin.Name))
                    {
                        issues.Add(new("error", Rel(file), $"duplicate agent: '{name}' also in {agentNames[name]}"));
                    }
                }
            }
            var hooksFile = Path.Combine(plugin.Directory, "hooks", "hooks.json");
            if (File.Exists(hooksFile))
            {
                ValidateHooks(hooksFile, plugin.Directory, Rel(hooksFile), issues);
            }
        }

        foreach (var rule in Directory.Exists(Path.Combine(frameworkRoot, "rules")) ? Directory.EnumerateFiles(Path.Combine(frameworkRoot, "rules"), "*.md") : [])
        {
            issues.AddRange(Safe(Rel(rule), () => ResourceRules.ValidateRule(Rel(rule), Frontmatter.Parse(File.ReadAllText(rule)))));
        }

        var mcpIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mcp in catalog.Mcp())
        {
            if (!mcpIds.Add(mcp.Id))
            {
                issues.Add(new("error", "mcp/catalog.json", $"duplicate MCP: {mcp.Id}"));
            }
            foreach (var (field, value) in new[] { ("source", mcp.Source), ("license", mcp.License), ("version", mcp.Version), ("status", mcp.Status), ("risk", mcp.Risk) })
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    issues.Add(new("error", "mcp/catalog.json", $"MCP {mcp.Id} has no {field}"));
                }
            }
            if (mcp.Status == "approved" && mcp.Version is "latest" or "")
            {
                issues.Add(new("error", "mcp/catalog.json", $"MCP {mcp.Id} approved without a pinned version"));
            }
            if (mcp.Template is not null)
            {
                var template = Path.Combine(frameworkRoot, mcp.Template);
                if (!File.Exists(template))
                {
                    issues.Add(new("error", "mcp/catalog.json", $"template does not exist: {mcp.Template}"));
                }
                else if (File.ReadAllText(template).Contains("@latest", StringComparison.Ordinal))
                {
                    issues.Add(new("error", Rel(template), "template uses @latest (pin the version)"));
                }
            }
        }

        var profiles = catalog.Profiles();
        var rules = catalog.Rules().Select(r => r.Name).ToHashSet();
        foreach (var profile in profiles.Values)
        {
            foreach (var p in profile.Plugins.Where(p => plugins.All(x => x.Name != p)))
            {
                issues.Add(new("error", $"profiles/{profile.Name}.json", $"plugin does not exist: {p}"));
            }
            foreach (var r in profile.Rules.Where(r => !rules.Contains(r)))
            {
                issues.Add(new("error", $"profiles/{profile.Name}.json", $"rule does not exist: rules/{r}.md"));
            }
            foreach (var m in profile.Mcp.Where(m => !mcpIds.Contains(m)))
            {
                issues.Add(new("error", $"profiles/{profile.Name}.json", $"MCP not in the catalog: {m}"));
            }
        }
        try
        {
            ProfileResolver.Resolve(profiles.Keys, profiles);
        }
        catch (InvalidOperationException e)
        {
            issues.Add(new("error", "profiles", e.Message));
        }

        ValidateRouting(frameworkRoot, agentNames.Keys.ToHashSet(), skillNames.Keys.ToHashSet(), issues);
        ValidateLinks(frameworkRoot, issues);
        return new ValidationReport(issues);
    }

    private static IEnumerable<ValidationIssue> Safe(string path, Func<IEnumerable<ValidationIssue>> body)
    {
        try
        {
            return body().ToList();
        }
        catch (FormatException e)
        {
            return [new ValidationIssue("error", path, e.Message)];
        }
    }

    private static readonly string[] KnownEvents =
    [
        "SessionStart", "Setup", "UserPromptSubmit", "UserPromptExpansion", "PreToolUse", "PermissionRequest", "PermissionDenied", "PostToolUse",
        "PostToolUseFailure", "PostToolBatch", "Notification", "SubagentStart", "SubagentStop", "TaskCreated", "TaskCompleted", "Stop", "StopFailure",
        "TeammateIdle", "InstructionsLoaded", "ConfigChange", "CwdChanged", "FileChanged", "WorktreeCreate", "WorktreeRemove", "PreCompact", "PostCompact", "SessionEnd",
    ];

    private static void ValidateHooks(string file, string pluginDir, string rel, List<ValidationIssue> issues)
    {
        var node = Json.ReadNode(file);
        if (node?["hooks"] is not JsonObject events)
        {
            issues.Add(new("error", rel, "hooks.json needs a top-level 'hooks' object"));
            return;
        }
        foreach (var (evt, groups) in events)
        {
            if (!KnownEvents.Contains(evt))
            {
                issues.Add(new("error", rel, $"unknown hook event: {evt}"));
            }
            foreach (var hook in groups?.AsArray().SelectMany(g => g?["hooks"]?.AsArray() ?? []) ?? [])
            {
                var command = hook?["command"]?.GetValue<string>() ?? "";
                if (hook?["timeout"] is null)
                {
                    issues.Add(new("error", rel, $"{evt}: hook has no timeout"));
                }
                foreach (Match m in PluginPath().Matches(command))
                {
                    if (!File.Exists(Path.Combine(pluginDir, m.Groups[1].Value)))
                    {
                        issues.Add(new("error", rel, $"{evt}: script does not exist: {m.Groups[1].Value}"));
                    }
                }
            }
        }
    }

    private static void ValidateRouting(string root, HashSet<string> agents, HashSet<string> skills, List<ValidationIssue> issues)
    {
        var routing = Json.ReadNode(Path.Combine(root, "policies", "routing.json"));
        if (routing is null)
        {
            issues.Add(new("error", "policies/routing.json", "routing table is missing"));
            return;
        }
        foreach (var route in routing["routes"]?.AsArray() ?? [])
        {
            foreach (var a in route?["agents"]?.AsArray().Select(x => x!.GetValue<string>()) ?? [])
            {
                if (!agents.Contains(a) && a is not ("Explore" or "Plan"))
                {
                    issues.Add(new("error", "policies/routing.json", $"rota '{route?["id"]}' cites a nonexistent agent: {a}"));
                }
            }
            foreach (var s in route?["skills"]?.AsArray().Select(x => x!.GetValue<string>()) ?? [])
            {
                if (!skills.Contains(s))
                {
                    issues.Add(new("error", "policies/routing.json", $"rota '{route?["id"]}' cites a nonexistent skill: {s}"));
                }
            }
        }
    }

    private static void ValidateLinks(string root, List<ValidationIssue> issues)
    {
        foreach (var md in Directory.EnumerateFiles(root, "*.md", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(md);
            foreach (Match m in MarkdownLink().Matches(text))
            {
                var target = m.Groups[1].Value.Split('#')[0];
                if (target.Length == 0 || target.Contains("://", StringComparison.Ordinal) || target.StartsWith("mailto:", StringComparison.Ordinal))
                {
                    continue;
                }
                var resolved = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(md)!, Uri.UnescapeDataString(target)));
                if (!File.Exists(resolved) && !Directory.Exists(resolved))
                {
                    issues.Add(new("error", Files.Posix(Path.GetRelativePath(root, md)), $"broken link: {target}"));
                }
            }
        }
    }

    [GeneratedRegex(@"\$\{CLAUDE_PLUGIN_ROOT\}/([\w./-]+\.(?:mjs|js|ps1|sh|py))")]
    private static partial Regex PluginPath();

    [GeneratedRegex(@"\]\(([^)\s]+)\)")]
    private static partial Regex MarkdownLink();
}
