using System.Globalization;
using System.Text.Json.Nodes;
using AIEngineTools.Application.Framework;
using AIEngineTools.Core.Framework;
using AIEngineTools.Core.Stack;
using AIEngineTools.Core.Text;

namespace AIEngineTools.Application.Sync;

public sealed record ApplyOptions(
    string FrameworkRoot,
    string Version,
    string Channel,
    IReadOnlyList<string>? Profiles = null,
    IReadOnlyCollection<string>? Exclude = null,
    string? PendingFile = null,
    bool LocalScope = false,
    bool DryRun = false,
    bool Force = false,
    bool WithMcp = false,
    IReadOnlyCollection<string>? IncludeMcp = null,
    IReadOnlyList<string>? ExtraDeny = null,
    IReadOnlyList<string>? ExtraAsk = null);

public sealed record ApplyResult(string Project, IReadOnlyList<string> Changed, IReadOnlyList<string> Notes, ProjectManifest Manifest, string? BackupId, bool DryRun);

public sealed class ProjectManifest
{
    public string Framework { get; set; } = "ai-engine-tools";
    // Read-only legacy fields: never written, so a release alone does not change a versioned file.
    public string? Version { get; set; }
    public string Channel { get; set; } = "stable";
    public string Scope { get; set; } = "project";
    public List<string> Profiles { get; set; } = [];
    public List<string> Plugins { get; set; } = [];
    public List<string> Mcp { get; set; } = [];
    public List<string>? Exclude { get; set; }
    public string? PendingFile { get; set; }
    public StackInfo? Stack { get; set; }
    public Dictionary<string, string> Managed { get; set; } = new(StringComparer.Ordinal);
    public DateTimeOffset InstalledAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public JsonObject? Guard { get; set; }
    public bool? StopCheck { get; set; }
    public List<string>? Denied { get; set; }
    public List<string>? Asked { get; set; }
    public List<string>? ProfileOff { get; set; }
}

// Writes only what the framework owns in a project: a marked block in CLAUDE.md, plugin switches and deny rules in
// settings, path rules under .claude/rules/ai-engine/, .gitignore lines and the manifest. A managed file whose hash no
// longer matches belongs to the owner and is left alone.
public static class ProjectInstaller
{
    public const string ManifestPath = ".claude/ai-engine.json";
    private const string Marketplace = "ai-engine-tools";
    private static readonly string[] GitignoreLines = [".claude/session/", ".claude/settings.local.json", ".claude/.ai-engine/", "CLAUDE.local.md"];

    private static string BackupRoot(string project) => Path.Combine(project, ".claude", ".ai-engine", "backups");

    public static IReadOnlyList<BackupInfo> ListBackups(string project) => Backups.List(BackupRoot(Path.GetFullPath(project)));

    public static IReadOnlyList<string> Rollback(string project, string? backupId = null)
    {
        project = Path.GetFullPath(project);
        return Files.WithLock(Path.Combine(project, ManifestPath), () => Backups.Restore(project, BackupRoot(project), backupId));
    }

    public static ProjectManifest? ReadManifest(string project) => Json.Read<ProjectManifest>(Path.Combine(project, ManifestPath));

    public static ApplyResult Apply(string project, ApplyOptions options)
    {
        project = Path.GetFullPath(project);
        if (!Directory.Exists(project))
        {
            throw new DirectoryNotFoundException($"project does not exist: {project}");
        }
        Directory.CreateDirectory(Path.Combine(project, ".claude"));
        return Files.WithLock(Path.Combine(project, ManifestPath), () => ApplyLocked(project, options));
    }

    private static ApplyResult ApplyLocked(string project, ApplyOptions o)
    {
        var catalog = new FrameworkCatalog(o.FrameworkRoot);
        var previous = ReadManifest(project);
        var stack = Registry.ProjectRegistry.DetectStack(project);
        var requested = o.Profiles is { Count: > 0 } ? o.Profiles : previous?.Profiles is { Count: > 0 } prev ? prev : StackDetector.SelectProfiles(stack).Where(p => p != "minimal").ToList();
        var exclude = (o.Exclude ?? previous?.Exclude ?? []).ToHashSet(StringComparer.Ordinal);
        var resolved = ProfileResolver.Resolve(requested, catalog.Profiles());
        var plugins = resolved.Plugins.Where(p => !exclude.Contains(p)).ToList();
        var rules = resolved.Rules.Where(r => !exclude.Contains("rule:" + r)).ToList();
        var optIn = (o.IncludeMcp ?? []).ToHashSet(StringComparer.Ordinal);
        var mcp = (o.WithMcp ? resolved.Mcp.Where(m => !exclude.Contains("mcp:" + m)).ToList() : previous?.Mcp ?? []).Union(optIn).ToList();
        var scope = o.LocalScope ? "local" : previous?.Scope ?? "project";
        var managed = new Dictionary<string, string>(previous?.Managed ?? [], StringComparer.Ordinal);
        var notes = new List<string>();
        var writes = new List<(string File, string? Content, string? ManagedRel)>();

        var denied = DeniedRules(exclude, plugins, catalog).Concat(o.ExtraDeny ?? []).Distinct(StringComparer.Ordinal).ToList();
        var asked = (o.ExtraAsk ?? []).Distinct(StringComparer.Ordinal).ToList();
        var settingsPath = Path.Combine(project, ".claude", scope == "local" ? "settings.local.json" : "settings.json");
        var currentSettings = Json.ReadNode(settingsPath);
        var profileOff = OutOfProfilePlugins(project, o.FrameworkRoot, resolved.Profiles);
        var (mergedSettings, switchedOff) = MergeSettings(currentSettings, plugins, o.FrameworkRoot, denied, previous?.Denied ?? [], asked, previous?.Asked ?? [], profileOff,
            previous?.ProfileOff ?? []);
        // `claude plugin install` rewrites key order; same content must not count as a change, or the two keep flipping it.
        if (currentSettings is null || !JsonNode.DeepEquals(currentSettings, JsonNode.Parse(mergedSettings)))
        {
            writes.Add((settingsPath, mergedSettings, null));
        }

        var claudeMd = Path.Combine(project, "CLAUDE.md");
        var block = string.Join('\n',
            "## AI Engine Tools",
            $"Hub ({o.Channel}). Profiles: {string.Join(", ", resolved.Profiles)}. Stack: {stack.Summary}.",
            "Core rules live in the user's CLAUDE.md; path rules in `.claude/rules/ai-engine/` load only when a matching file is touched.",
            "Pending items: `aet pending add`. Long-task checkpoint: `.claude/session/checkpoint.md`.",
            "Business rules, decisions and commands for this project go outside this block.");
        writes.Add((claudeMd, ManagedBlock.Upsert(Files.ReadOrNull(claudeMd) ?? Template(Path.GetFileName(project)), block), null));

        var pendingRel = o.PendingFile ?? previous?.PendingFile ?? ExistingPendingFile(project);
        var pendingPath = Path.Combine(project, pendingRel);
        if (!File.Exists(pendingPath))
        {
            writes.Add((pendingPath, "# Pending\n\n## Open\n\n## Resolved\n", null));
        }

        var gitignore = Path.Combine(project, ".gitignore");
        var gi = Files.ReadOrNull(gitignore);
        var lines = (gi ?? "").Replace("\r\n", "\n").Split('\n');
        var missing = GitignoreLines.Where(l => !lines.Contains(l)).ToList();
        if (missing.Count > 0)
        {
            writes.Add((gitignore, (gi ?? "").TrimEnd() + ((gi ?? "").Trim().Length > 0 ? "\n\n" : "") + "# ai-engine-tools\n" + string.Join('\n', missing) + "\n", null));
        }

        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            var source = Path.Combine(o.FrameworkRoot, "rules", rule + ".md");
            if (!File.Exists(source))
            {
                throw new InvalidOperationException($"rule does not exist in the framework: rules/{rule}.md");
            }
            var rel = $".claude/rules/ai-engine/{rule}.md";
            wanted.Add(rel);
            var content = File.ReadAllText(source);
            var target = Path.Combine(project, rel);
            var current = Files.ReadOrNull(target);
            // A file that already matches this release has nothing left to preserve, even if it was edited by hand.
            if (current is not null && Hashing.NormalizeNewlines(current) == Hashing.NormalizeNewlines(content))
            {
                managed[rel] = Hashing.TextSha256(content);
                continue;
            }
            if (current is not null && !o.Force && (!managed.TryGetValue(rel, out var hash) || !Unchanged(current, hash)))
            {
                notes.Add(managed.ContainsKey(rel) ? $"preserved (edited locally): {rel}" : $"preserved (project\'s own file): {rel}");
                continue;
            }
            writes.Add((target, content, rel));
        }
        foreach (var rel in managed.Keys.Where(k => !wanted.Contains(k)).ToList())
        {
            var target = Path.Combine(project, rel);
            var current = Files.ReadOrNull(target);
            if (current is not null && Unchanged(current, managed[rel]))
            {
                writes.Add((target, null, rel));
            }
            else if (current is not null)
            {
                notes.Add($"kept (edited locally, outside the profile): {rel}");
            }
            managed.Remove(rel);
        }

        if (mcp.Count > 0)
        {
            var mcpPath = Path.Combine(project, ".mcp.json");
            writes.Add((mcpPath, MergeMcp(Json.ReadNode(mcpPath), mcp, optIn, catalog, o.FrameworkRoot), null));
        }

        var effective = writes.Where(w => w.Content is null ? File.Exists(w.File) : Files.ReadOrNull(w.File) != w.Content).ToList();
        var now = DateTimeOffset.Now;
        var manifest = new ProjectManifest
        {
            Channel = o.Channel,
            Scope = scope,
            Profiles = resolved.Profiles.Where(p => p != "minimal").ToList(),
            Plugins = plugins,
            Mcp = mcp,
            Exclude = exclude.Count > 0 ? [.. exclude] : null,
            PendingFile = pendingRel is "PENDING.md" or "PENDENCIAS.md" && o.PendingFile is null ? null : pendingRel,
            Stack = stack,
            Managed = managed,
            InstalledAt = previous?.InstalledAt ?? now,
            Guard = previous?.Guard,
            StopCheck = previous?.StopCheck,
            Denied = denied.Count > 0 ? denied : null,
            Asked = asked.Count > 0 ? asked : null,
            ProfileOff = switchedOff.Count > 0 ? switchedOff : null,
        };
        var changed = effective.Select(w => Files.Posix(Path.GetRelativePath(project, w.File))).ToList();
        if (o.DryRun)
        {
            return new ApplyResult(project, changed, notes, manifest, null, true);
        }
        var same = previous is not null && previous.Version is null && previous.UpdatedAt is null && previous.Channel == o.Channel
            && previous.PendingFile == manifest.PendingFile
            && previous.Plugins.SequenceEqual(plugins) && previous.Managed.OrderBy(k => k.Key).SequenceEqual(managed.OrderBy(k => k.Key));
        if (effective.Count == 0 && same)
        {
            return new ApplyResult(project, [], [.. notes, "no changes"], previous!, null, false);
        }
        var backup = Backups.Create(project, BackupRoot(project), previous is null ? "init" : "sync", effective.Select(w => w.File).Append(Path.Combine(project, ManifestPath)));
        foreach (var w in effective)
        {
            if (w.Content is null)
            {
                File.Delete(w.File);
            }
            else
            {
                Files.WriteAtomic(w.File, w.Content);
                if (w.ManagedRel is not null)
                {
                    managed[w.ManagedRel] = Hashing.TextSha256(w.Content);
                }
            }
        }
        manifest.Managed = managed;
        Json.Write(Path.Combine(project, ManifestPath), manifest);
        return new ApplyResult(project, changed, notes, manifest, backup, false);
    }

    private static string Template(string name) => $"# {name}\n\n## Commands\n- Build:\n- Tests:\n- Lint:\n\n## Architecture and conventions\n\n## Business rules and constraints\n";

    // Individual skills and agents are switched off per project with a deny rule, since a plugin is enabled as a whole.
    // Documented forms: Skill(skill:<name>) matches any of a skill's names; Agent(<name>) uses the agent's invocable name,
    // which for plugin agents carries the plugin prefix.
    private static List<string> DeniedRules(HashSet<string> exclude, IReadOnlyList<string> plugins, FrameworkCatalog catalog)
    {
        var list = new List<string>();
        foreach (var skill in catalog.Skills(plugins).Where(s => exclude.Contains("skill:" + s.Name)))
        {
            list.Add($"Skill(skill:{skill.Plugin}:{skill.Name})");
        }
        foreach (var agent in catalog.Agents(plugins).Where(a => exclude.Contains("agent:" + a.Name)))
        {
            list.Add($"Agent({agent.Plugin}:{agent.Name})");
        }
        return list;
    }

    // Repositories that already keep their backlog in docs/ must not get a second, empty file at the root.
    private static string ExistingPendingFile(string project) => PendingService.LocateRelative(project);

    // Global plugins whose skills and agents only make sense for some profiles; the hub's own maintenance plugin only in
    // the hub repository. Each one listed everywhere dilutes skill choice and costs context in every session.
    internal static IReadOnlyList<string> OutOfProfilePlugins(string project, string frameworkRoot, IReadOnlyList<string> profiles)
    {
        if (Json.ReadNode(Path.Combine(frameworkRoot, "config", "plugin-profiles.json"))?["plugins"] is not JsonObject config)
        {
            return [];
        }
        var isHub = File.Exists(Path.Combine(project, "framework", ".claude-plugin", "marketplace.json"));
        return [.. config.Where(entry =>
        {
            if (entry.Value?["hub"]?.GetValue<bool>() == true)
            {
                return !isHub;
            }
            var wanted = entry.Value?["profiles"]?.AsArray().Select(x => x!.GetValue<string>()) ?? [];
            return !wanted.Intersect(profiles, StringComparer.Ordinal).Any();
        }).Select(entry => entry.Key)];
    }

    private static (string Settings, List<string> SwitchedOff) MergeSettings(JsonObject? current, IReadOnlyList<string> plugins, string frameworkRoot, IReadOnlyList<string> denied,
        IReadOnlyList<string> previouslyDenied, IReadOnlyList<string> asked, IReadOnlyList<string> previouslyAsked, IReadOnlyList<string> profileOff, IReadOnlyList<string> previouslyOff)
    {
        var settings = current?.DeepClone() as JsonObject ?? [];
        var enabled = settings["enabledPlugins"] as JsonObject ?? [];
        settings["enabledPlugins"] = enabled;
        foreach (var plugin in plugins)
        {
            var key = $"{plugin}@{Marketplace}";
            if (!enabled.ContainsKey(key))
            {
                enabled[key] = true;
            }
        }
        // Only switches this sync set itself are ever undone; a value the owner wrote stays.
        foreach (var id in previouslyOff.Where(id => !profileOff.Contains(id)))
        {
            if (enabled[id]?.GetValue<bool>() == false)
            {
                enabled.Remove(id);
            }
        }
        var switchedOff = new List<string>();
        foreach (var id in profileOff)
        {
            if (!enabled.ContainsKey(id))
            {
                enabled[id] = false;
                switchedOff.Add(id);
            }
            else if (previouslyOff.Contains(id) && enabled[id]?.GetValue<bool>() == false)
            {
                switchedOff.Add(id);
            }
        }
        var baseline = Json.ReadNode(Path.Combine(frameworkRoot, "config", "permissions-baseline.json"));
        if (baseline is not null || denied.Count > 0 || previouslyDenied.Count > 0 || asked.Count > 0 || previouslyAsked.Count > 0)
        {
            var permissions = settings["permissions"] as JsonObject ?? [];
            settings["permissions"] = permissions;
            foreach (var key in new[] { "deny", "ask" })
            {
                var existing = (permissions[key] as JsonArray)?.Select(x => x!.GetValue<string>()).ToList() ?? [];
                var (ours, before) = key == "deny" ? (denied, previouslyDenied) : (asked, previouslyAsked);
                existing.RemoveAll(x => before.Contains(x) && !ours.Contains(x));
                var merged = existing.Concat(baseline?[key]?.AsArray().Select(x => x!.GetValue<string>()) ?? []).Concat(ours).Distinct(StringComparer.Ordinal).ToList();
                if (merged.Count > 0)
                {
                    permissions[key] = new JsonArray([.. merged.Select(x => (JsonNode)JsonValue.Create(x)!)]);
                }
                else
                {
                    permissions.Remove(key);
                }
            }
        }
        return (settings.ToJsonString(Json.Options) + "\n", switchedOff);
    }

    // Optional servers (credentialed, higher risk) are written only when the project opted in by id.
    private static string MergeMcp(JsonObject? current, IReadOnlyList<string> ids, IReadOnlySet<string> optIn, FrameworkCatalog catalog, string frameworkRoot)
    {
        var config = current?.DeepClone() as JsonObject ?? [];
        var servers = config["mcpServers"] as JsonObject ?? [];
        config["mcpServers"] = servers;
        var known = catalog.Mcp().ToDictionary(m => m.Id);
        foreach (var id in ids)
        {
            if (known.TryGetValue(id, out var entry) && (entry.Status == "approved" || entry.Status == "optional" && optIn.Contains(id)) && entry.Template is not null && !servers.ContainsKey(id))
            {
                servers[id] = Json.ReadNode(Path.Combine(frameworkRoot, entry.Template));
            }
        }
        return config.ToJsonString(Json.Options) + "\n";
    }


    // Manifests written before the newline-insensitive hash stored the raw bytes; both forms mean the file is ours
    // untouched, and the next sync rewrites the hash in the new form.
    private static bool Unchanged(string current, string hash) => Hashing.TextSha256(current) == hash || Hashing.Sha256(current) == hash;

    public static IReadOnlyList<(string Rel, string State)> Drift(string project)
    {
        var manifest = ReadManifest(project);
        if (manifest is null)
        {
            return [];
        }
        return manifest.Managed.Select(kv =>
        {
            var current = Files.ReadOrNull(Path.Combine(project, kv.Key));
            return (kv.Key, current is null ? "missing" : Unchanged(current, kv.Value) ? "ok" : "edited");
        }).ToList();
    }
}
