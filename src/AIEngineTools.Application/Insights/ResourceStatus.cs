using System.Globalization;
using AIEngineTools.Application.Registry;
using AIEngineTools.Application.Sync;
using AIEngineTools.Core.Text;

namespace AIEngineTools.Application.Insights;

public enum ResourceKind
{
    Skill,
    Agent,
    Rule,
}

public sealed record ResourceState(bool Available, bool Installed, bool Enabled, bool Excluded, int? Uses, bool MetricsExist)
{
    public string Loaded => Uses switch
    {
        > 0 => $"yes ({Plural.Count(Uses.Value, "measured trigger")})",
        0 when MetricsExist => "no triggers in the metrics",
        _ => "not measured",
    };

    public string Summary => $"available · {(Installed ? "installed" : "not installed")} · {(Excluded ? "disabled in the project" : Enabled ? "enabled" : "not enabled")} · {Loaded}";
}

public static class ResourceStatusService
{
    public const string Marketplace = "ai-engine-tools";

    public static string Key(ResourceKind kind, string name) => kind switch
    {
        ResourceKind.Skill => "skill:" + name,
        ResourceKind.Agent => "agent:" + name,
        _ => "rule:" + name,
    };

    // Rules never show up in the hook metrics, so "loaded" stays unmeasured for them.
    public static ResourceState Evaluate(ResourceKind kind, string name, string plugin, string? projectDir, ProjectEntry? entry, ProjectMetrics metrics)
    {
        if (projectDir is null || !Directory.Exists(projectDir))
        {
            return new ResourceState(true, false, false, false, null, false);
        }
        var manifest = ProjectInstaller.ReadManifest(projectDir);
        var key = Key(kind, name);
        var excluded = (entry?.Exclusions.Any(x => x.Resource == key) ?? false) || (manifest?.Exclude?.Contains(key) ?? false);
        if (manifest is null)
        {
            return new ResourceState(true, false, false, excluded, null, metrics.Measured);
        }
        bool installed, enabled;
        int? uses = null;
        if (kind == ResourceKind.Rule)
        {
            installed = File.Exists(Path.Combine(projectDir, ".claude", "rules", "ai-engine", name + ".md"));
            enabled = installed && !excluded;
        }
        else
        {
            installed = manifest.Plugins.Contains(plugin);
            enabled = installed && !excluded && PluginEnabled(projectDir, manifest, plugin);
            if (metrics.Measured)
            {
                uses = kind == ResourceKind.Skill ? metrics.SkillUses(name) : metrics.AgentUses(name);
            }
        }
        return new ResourceState(true, installed, enabled, excluded, uses, metrics.Measured);
    }

    private static bool PluginEnabled(string projectDir, ProjectManifest manifest, string plugin)
    {
        var file = Path.Combine(projectDir, ".claude", manifest.Scope == "local" ? "settings.local.json" : "settings.json");
        try
        {
            var enabled = Json.ReadNode(file)?["enabledPlugins"]?[$"{plugin}@{Marketplace}"];
            return enabled?.GetValue<bool>() ?? false;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    // Persists the exclusion in the project registry (what the next sync reads); returns whether the resource is now excluded.
    public static bool ToggleExclusion(ProjectRegistry registry, string projectId, ResourceKind kind, string name)
    {
        var key = Key(kind, name);
        var nowExcluded = false;
        registry.Update(projectId, e =>
        {
            if (e.Exclusions.RemoveAll(x => x.Resource == key) == 0)
            {
                e.Exclusions.Add(new Exclusion { Resource = key, Reason = "disabled in the resources view" });
                nowExcluded = true;
            }
        });
        return nowExcluded;
    }
}
