using System.Text.Json.Nodes;
using AIEngineTools.Application.Framework;
using AIEngineTools.Core.Text;

namespace AIEngineTools.Application.Sync;

public sealed record BootstrapOptions(string Channel = "stable", bool AutoMode = false, bool DisableBypass = false, bool DryRun = false, string? AetPath = null);

public sealed record BootstrapResult(IReadOnlyList<string> Changed, IReadOnlyList<string> Notes, string? BackupId, bool DryRun);

// User-level integration: the marketplace points at the channel directory, the core plugin is enabled and the core
// policy goes into a marked block of the user's CLAUDE.md. Nothing outside the marked block or our keys is changed.
public sealed class Bootstrapper(HubPaths paths, ReleaseService releases)
{
    public const string Marketplace = "ai-engine-tools";
    public const string PromptSuggestionEnv = "CLAUDE_CODE_ENABLE_PROMPT_SUGGESTION";
    public const string SubagentModelEnv = "CLAUDE_CODE_SUBAGENT_MODEL";
    private string BackupRoot => Path.Combine(paths.ClaudeConfigDir, "backups", "ai-engine-tools");
    private string SettingsFile => Path.Combine(paths.ClaudeConfigDir, "settings.json");
    private string ClaudeMd => Path.Combine(paths.ClaudeConfigDir, "CLAUDE.md");

    public string MarketplaceDirectory(string channel) => channel == "development" ? paths.Framework : releases.ChannelDir(channel);

    public BootstrapResult Apply(BootstrapOptions o)
    {
        var marketplaceDir = MarketplaceDirectory(o.Channel);
        if (!File.Exists(Path.Combine(marketplaceDir, ".claude-plugin", "marketplace.json")))
        {
            throw new InvalidOperationException($"channel {o.Channel} has no published marketplace in {marketplaceDir}; run `aet release` and `aet promote` (or use --channel development)");
        }
        var notes = new List<string>();
        var settings = Json.ReadNode(SettingsFile) ?? [];
        var updated = (JsonObject)settings.DeepClone();
        var markets = updated["extraKnownMarketplaces"] as JsonObject ?? [];
        updated["extraKnownMarketplaces"] = markets;
        markets[Marketplace] = new JsonObject { ["source"] = new JsonObject { ["source"] = "directory", ["path"] = marketplaceDir } };
        var enabled = updated["enabledPlugins"] as JsonObject ?? [];
        updated["enabledPlugins"] = enabled;
        if (!enabled.ContainsKey($"engineering-core@{Marketplace}"))
        {
            enabled[$"engineering-core@{Marketplace}"] = true;
        }
        var permissions = updated["permissions"] as JsonObject ?? [];
        if (o.AutoMode)
        {
            var current = permissions["defaultMode"]?.GetValue<string>();
            if (current == "bypassPermissions")
            {
                notes.Add("defaultMode bypassPermissions kept: change it manually; the framework does not treat bypass as autonomy");
            }
            else
            {
                permissions["defaultMode"] = "auto";
            }
        }
        if (o.DisableBypass)
        {
            permissions["disableBypassPermissionsMode"] = "disable";
        }
        if (permissions.Count > 0)
        {
            updated["permissions"] = permissions;
        }
        // Without the env var Claude Code hides suggestions behind a remote flag, a usage warning and an ignore streak.
        var env = updated["env"] as JsonObject ?? [];
        if (!env.ContainsKey(PromptSuggestionEnv))
        {
            env[PromptSuggestionEnv] = "true";
        }
        // A delegation without `model` otherwise runs on the session model (Opus); agents that declare their own model keep it.
        if (!env.ContainsKey(SubagentModelEnv))
        {
            env[SubagentModelEnv] = "sonnet";
        }
        updated["env"] = env;
        // Commits and PRs carry only the owner as author.
        var attribution = updated["attribution"] as JsonObject ?? [];
        attribution["commit"] = "";
        attribution["pr"] = "";
        attribution["sessionUrl"] = false;
        updated["attribution"] = attribution;
        foreach (var legacy in LegacyHooks(updated))
        {
            notes.Add($"legacy hook still active ({legacy}); the engineering-core guard covers the same job — disable the legacy one to avoid double blocking");
        }

        var core = new FrameworkCatalog(marketplaceDir).CorePolicy;
        var claude = Files.ReadOrNull(ClaudeMd);
        var newClaude = ManagedBlock.Upsert(claude, core);
        var pointer = new JsonObject { ["repository"] = paths.Repository, ["dataDir"] = paths.DataDir, ["aet"] = o.AetPath, ["channel"] = o.Channel };

        var writes = new List<(string File, string Content)>
        {
            (SettingsFile, updated.ToJsonString(Json.Options) + "\n"),
            (ClaudeMd, newClaude),
        };
        var changed = writes.Where(w => Files.ReadOrNull(w.File) != w.Content).ToList();
        var pointerChanged = Files.ReadOrNull(paths.Pointer) != pointer.ToJsonString(Json.Options) + "\n";
        if (!PluginCacheUpdater.InstalledForUser(paths, $"engineering-core@{Marketplace}"))
        {
            notes.Add("restart Claude Code (it registers the marketplace) and run `aet plugins` to install engineering-core at user scope");
        }
        if (o.DryRun)
        {
            return new BootstrapResult([.. changed.Select(c => c.File), .. pointerChanged ? new[] { paths.Pointer } : []], notes, null, true);
        }
        string? backup = null;
        if (changed.Count > 0)
        {
            backup = Backups.Create(paths.ClaudeConfigDir, BackupRoot, "bootstrap", changed.Select(c => c.File));
            foreach (var (file, content) in changed)
            {
                Files.WriteAtomic(file, content);
            }
        }
        if (pointerChanged)
        {
            Json.WriteNode(paths.Pointer, pointer);
        }
        return new BootstrapResult([.. changed.Select(c => c.File), .. pointerChanged ? new[] { paths.Pointer } : []], notes, backup, false);
    }

    public IReadOnlyList<string> Rollback(string? backupId) => Backups.Restore(paths.ClaudeConfigDir, BackupRoot, backupId);

    public IReadOnlyList<BackupInfo> ListBackups() => Backups.List(BackupRoot);

    // Removes only what bootstrap added; the owner's other settings and CLAUDE.md text stay.
    public IReadOnlyList<string> Uninstall()
    {
        var changed = new List<string>();
        var settings = Json.ReadNode(SettingsFile);
        if (settings is not null)
        {
            var updated = (JsonObject)settings.DeepClone();
            (updated["extraKnownMarketplaces"] as JsonObject)?.Remove(Marketplace);
            if (updated["enabledPlugins"] is JsonObject plugins)
            {
                foreach (var key in plugins.Select(p => p.Key).Where(k => k.EndsWith("@" + Marketplace, StringComparison.Ordinal)).ToList())
                {
                    plugins.Remove(key);
                }
            }
            var text = updated.ToJsonString(Json.Options) + "\n";
            if (text != Files.ReadOrNull(SettingsFile))
            {
                Backups.Create(paths.ClaudeConfigDir, BackupRoot, "uninstall", [SettingsFile, ClaudeMd]);
                Files.WriteAtomic(SettingsFile, text);
                changed.Add(SettingsFile);
            }
        }
        var claude = Files.ReadOrNull(ClaudeMd);
        if (claude is not null && ManagedBlock.Body(claude) is not null)
        {
            Files.WriteAtomic(ClaudeMd, ManagedBlock.Remove(claude));
            changed.Add(ClaudeMd);
        }
        if (File.Exists(paths.Pointer))
        {
            File.Delete(paths.Pointer);
            changed.Add(paths.Pointer);
        }
        return changed;
    }

    public sealed record BootstrapState(bool MarketplaceRegistered, string? MarketplacePath, bool MarketplaceExists, bool CorePluginEnabled, bool CoreBlock, bool CoreBlockCurrent,
        string? DefaultMode, IReadOnlyList<string> LegacyHooks);

    public BootstrapState Inspect(string channel)
    {
        var settings = Json.ReadNode(SettingsFile);
        var path = settings?["extraKnownMarketplaces"]?[Marketplace]?["source"]?["path"]?.GetValue<string>();
        var claude = Files.ReadOrNull(ClaudeMd);
        var body = ManagedBlock.Body(claude);
        string? expected = null;
        try
        {
            expected = new FrameworkCatalog(MarketplaceDirectory(channel)).CorePolicy.Trim();
        }
        catch (IOException)
        {
        }
        return new BootstrapState(path is not null, path, path is not null && Directory.Exists(path),
            settings?["enabledPlugins"]?[$"engineering-core@{Marketplace}"]?.GetValue<bool>() == true,
            body is not null, body is not null && body == expected, settings?["permissions"]?["defaultMode"]?.GetValue<string>(),
            settings is null ? [] : LegacyHooks(settings));
    }

    private static List<string> LegacyHooks(JsonObject settings)
    {
        var list = new List<string>();
        foreach (var (evt, groups) in settings["hooks"] as JsonObject ?? [])
        {
            foreach (var hook in groups?.AsArray().SelectMany(g => g?["hooks"]?.AsArray() ?? []) ?? [])
            {
                var command = hook?["command"]?.GetValue<string>() ?? "";
                foreach (var name in new[] { "effects-gate", "instruction-gate", "memory-gate", "large-read-gate" })
                {
                    if (command.Contains(name, StringComparison.Ordinal) && !list.Contains($"{evt}:{name}"))
                    {
                        list.Add($"{evt}:{name}");
                    }
                }
            }
        }
        return list;
    }
}
