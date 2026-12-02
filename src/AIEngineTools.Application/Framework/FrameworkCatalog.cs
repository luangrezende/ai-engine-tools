using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AIEngineTools.Core.Framework;
using AIEngineTools.Core.Security;
using AIEngineTools.Core.Text;

namespace AIEngineTools.Application.Framework;

public sealed record PluginInfo(string Name, string Version, string Description, string Directory, string? Category);

public sealed record SkillInfo(string Plugin, string Name, string Description, bool ModelInvocable, bool UserInvocable, string Path, int Tokens, int ReferenceCount, string? License);

public sealed record AgentInfo(string Plugin, string Name, string Description, string Model, string Tools, string Path, int Tokens, bool ReadOnly);

public sealed record RuleInfo(string Name, IReadOnlyList<string> Paths, string Path, int Tokens);

public sealed record HookInfo(string Plugin, string Event, string? Matcher, string Command, int? TimeoutSeconds, bool Critical);

public sealed record McpInfo(string Id, string Name, string Purpose, string Source, string Version, string License, string Transport, string Status, string Risk,
    IReadOnlyList<string> Profiles, string? Template, string? Notes);

public sealed class FrameworkCatalog
{
    private static readonly string[] CriticalHookEvents = ["PreToolUse", "UserPromptSubmit"];

    public FrameworkCatalog(string root)
    {
        Root = Path.GetFullPath(root);
    }

    public string Root { get; }
    public string MarketplaceFile => Path.Combine(Root, ".claude-plugin", "marketplace.json");

    public IReadOnlyList<PluginInfo> Plugins()
    {
        var node = Json.ReadNode(MarketplaceFile) ?? throw new InvalidOperationException($"marketplace missing: {MarketplaceFile}");
        var list = new List<PluginInfo>();
        foreach (var entry in node["plugins"]?.AsArray() ?? [])
        {
            var name = entry!["name"]!.GetValue<string>();
            var source = entry["source"]?.GetValue<string>() ?? $"./plugins/{name}";
            var dir = Path.GetFullPath(Path.Combine(Root, source));
            var manifest = Json.ReadNode(Path.Combine(dir, ".claude-plugin", "plugin.json"));
            list.Add(new PluginInfo(name, manifest?["version"]?.GetValue<string>() ?? "?", entry["description"]?.GetValue<string>() ?? "", dir, entry["category"]?.GetValue<string>()));
        }
        return list;
    }

    public IReadOnlyList<SkillInfo> Skills(IEnumerable<string>? plugins = null)
    {
        var wanted = plugins?.ToHashSet();
        var list = new List<SkillInfo>();
        foreach (var plugin in Plugins().Where(p => wanted is null || wanted.Contains(p.Name)))
        {
            var skills = Path.Combine(plugin.Directory, "skills");
            if (!Directory.Exists(skills))
            {
                continue;
            }
            foreach (var dir in Directory.EnumerateDirectories(skills).OrderBy(d => d, StringComparer.Ordinal))
            {
                var file = Path.Combine(dir, "SKILL.md");
                if (!File.Exists(file))
                {
                    continue;
                }
                var doc = Frontmatter.Parse(File.ReadAllText(file));
                var refs = Directory.Exists(Path.Combine(dir, "references")) ? Directory.GetFiles(Path.Combine(dir, "references")).Length : 0;
                list.Add(new SkillInfo(plugin.Name, doc.Get("name") ?? Path.GetFileName(dir), doc.Get("description") ?? "", !doc.GetBool("disable-model-invocation"),
                    doc.Get("user-invocable") != "false", file, Tokens.Estimate(doc.Body), refs, doc.Get("license")));
            }
        }
        return list;
    }

    public IReadOnlyList<AgentInfo> Agents(IEnumerable<string>? plugins = null)
    {
        var wanted = plugins?.ToHashSet();
        var list = new List<AgentInfo>();
        foreach (var plugin in Plugins().Where(p => wanted is null || wanted.Contains(p.Name)))
        {
            var agents = Path.Combine(plugin.Directory, "agents");
            if (!Directory.Exists(agents))
            {
                continue;
            }
            foreach (var file in Directory.EnumerateFiles(agents, "*.md").OrderBy(f => f, StringComparer.Ordinal))
            {
                var doc = Frontmatter.Parse(File.ReadAllText(file));
                var tools = doc.Get("tools") ?? "(all)";
                var readOnly = doc.Get("tools") is { } t && !Regex.IsMatch(t, @"\b(Edit|Write|MultiEdit|NotebookEdit)\b");
                list.Add(new AgentInfo(plugin.Name, doc.Get("name") ?? Path.GetFileNameWithoutExtension(file), doc.Get("description") ?? "", doc.Get("model") ?? "inherit",
                    tools, file, Tokens.Estimate(doc.Body), readOnly));
            }
        }
        return list;
    }

    public IReadOnlyList<RuleInfo> Rules()
    {
        var dir = Path.Combine(Root, "rules");
        if (!Directory.Exists(dir))
        {
            return [];
        }
        return Directory.EnumerateFiles(dir, "*.md").OrderBy(f => f, StringComparer.Ordinal).Select(f =>
        {
            var doc = Frontmatter.Parse(File.ReadAllText(f));
            return new RuleInfo(Path.GetFileNameWithoutExtension(f), doc.GetList("paths"), f, Tokens.Estimate(doc.Body));
        }).ToList();
    }

    public IReadOnlyList<HookInfo> Hooks()
    {
        var list = new List<HookInfo>();
        foreach (var plugin in Plugins())
        {
            var node = Json.ReadNode(Path.Combine(plugin.Directory, "hooks", "hooks.json"));
            if (node?["hooks"] is not JsonObject events)
            {
                continue;
            }
            foreach (var (evt, groups) in events)
            {
                foreach (var group in groups?.AsArray() ?? [])
                {
                    foreach (var hook in group?["hooks"]?.AsArray() ?? [])
                    {
                        var command = hook?["command"]?.GetValue<string>() ?? "";
                        list.Add(new HookInfo(plugin.Name, evt, group?["matcher"]?.GetValue<string>(), command, hook?["timeout"]?.GetValue<int>(),
                            CriticalHookEvents.Contains(evt) && command.Contains("guard", StringComparison.Ordinal) || evt == "UserPromptSubmit"));
                    }
                }
            }
        }
        return list;
    }

    public IReadOnlyList<McpInfo> Mcp()
    {
        var node = Json.ReadNode(Path.Combine(Root, "mcp", "catalog.json"));
        var list = new List<McpInfo>();
        foreach (var s in node?["servers"]?.AsArray() ?? [])
        {
            string S(string k) => s?[k]?.GetValue<string>() ?? "";
            list.Add(new McpInfo(S("id"), S("name"), S("purpose"), S("source"), S("version"), S("license"), S("transport"), S("status"), S("risk"),
                s?["profiles"]?.AsArray().Select(x => x!.GetValue<string>()).ToList() ?? [], s?["template"]?.GetValue<string>(), s?["notes"]?.GetValue<string>()));
        }
        return list;
    }

    public IReadOnlyDictionary<string, Profile> Profiles()
    {
        var dict = new Dictionary<string, Profile>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root, "profiles"), "*.json"))
        {
            var n = Json.ReadNode(file)!;
            List<string> L(string k) => n[k]?.AsArray().Select(x => x!.GetValue<string>()).ToList() ?? [];
            dict[n["name"]!.GetValue<string>()] = new Profile(n["name"]!.GetValue<string>(), n["description"]?.GetValue<string>() ?? "", L("extends"), L("plugins"), L("rules"), L("mcp"));
        }
        return dict;
    }

    public string CorePolicy => File.ReadAllText(Path.Combine(Root, "policies", "CORE.md"));

    public sealed record ContextEstimate(int CoreTokens, int ListingTokens, int SessionHookTokens, int Total, int Skills, int ModelInvocableSkills, int Agents, IReadOnlyList<string> Plugins);

    // What a session pays up front: the core block, the name+description listing of enabled skills/agents, and the
    // SessionStart line. Skill bodies, references and path rules load only when used.
    public ContextEstimate EstimateContext(IEnumerable<string> plugins)
    {
        var enabled = plugins.Distinct().ToList();
        var skills = Skills(enabled);
        var agents = Agents(enabled);
        var listing = skills.Where(s => s.ModelInvocable).Sum(s => Tokens.Estimate(s.Name + ": " + s.Description) + 4)
            + agents.Sum(a => Tokens.Estimate(a.Name + ": " + a.Description) + 6);
        var core = Tokens.Estimate(CorePolicy);
        const int hook = 40;
        return new ContextEstimate(core, listing, hook, core + listing + hook, skills.Count, skills.Count(s => s.ModelInvocable), agents.Count, enabled);
    }

    public IReadOnlyList<string> TextFiles() =>
        Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
            .Where(f => Regex.IsMatch(f, @"\.(md|json|mjs|js|txt|ya?ml|ps1|sh)$", RegexOptions.IgnoreCase))
            .ToList();

    internal static bool IsJson(string path, out string? error)
    {
        try
        {
            using var _ = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { AllowTrailingCommas = false });
            error = null;
            return true;
        }
        catch (JsonException e)
        {
            error = e.Message;
            return false;
        }
    }

    internal static IEnumerable<SecretHit> SecretsIn(string path) => SecretScanner.Scan(File.ReadAllText(path));
}
