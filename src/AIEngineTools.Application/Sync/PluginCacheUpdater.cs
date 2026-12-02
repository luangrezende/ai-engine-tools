using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIEngineTools.Application.Sync;

public sealed record PluginInstall(string Plugin, string Scope, string? ProjectPath, string Version, string Target);

public sealed record PluginUpdateFailure(PluginInstall Install, string Error);

public sealed record PluginCacheResult(IReadOnlyList<PluginInstall> Updated, IReadOnlyList<PluginUpdateFailure> Failed, IReadOnlyList<PluginInstall> Orphans)
{
    public IReadOnlyList<PluginInstall> Installed { get; init; } = [];
}

public sealed record PluginPlan(IReadOnlyList<PluginInstall> Outdated, IReadOnlyList<PluginInstall> Missing, IReadOnlyList<PluginInstall> Orphans);

// Promoting only swaps the channel folder; Claude Code keeps running the copy it cached at install time, one per scope,
// until `claude plugin update` runs in that scope. The CLI has no all-scopes update, so each project scope runs from its
// own folder. An install whose project folder is gone cannot be reached by the CLI and is only reported. Bootstrap only
// switches plugins on in the user settings; Claude Code does not install them by itself, so a switched-on plugin with no
// user-scope install is installed here.
public sealed class PluginCacheUpdater(HubPaths paths, IProcessRunner runner)
{
    private const string Marketplace = "ai-engine-tools";
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    public string Binary { get; init; } = Environment.GetEnvironmentVariable("AIET_CLAUDE_BIN") ?? "claude";

    private string PluginsDir => Path.Combine(paths.ClaudeConfigDir, "plugins");

    public PluginPlan Plan()
    {
        var targets = MarketplaceVersions();
        if (targets.Count == 0)
        {
            return new PluginPlan([], [], []);
        }
        var installed = ReadNode(Path.Combine(PluginsDir, "installed_plugins.json"))?["plugins"] as JsonObject ?? [];
        var outdated = new List<PluginInstall>();
        var orphans = new List<PluginInstall>();
        var enabled = ReadNode(Path.Combine(paths.ClaudeConfigDir, "settings.json"))?["enabledPlugins"] as JsonObject ?? [];
        var missing = enabled
            .Where(e => e.Value is JsonValue v && v.TryGetValue<bool>(out var on) && on)
            .Select(e => e.Key)
            .Where(key => key.EndsWith("@" + Marketplace, StringComparison.Ordinal) && targets.ContainsKey(key[..key.LastIndexOf('@')]))
            .Where(key => installed[key] is not JsonArray list || !list.OfType<JsonObject>().Any(entry => Text(entry, "scope") == "user"))
            .Select(key => new PluginInstall(key, "user", null, "", targets[key[..key.LastIndexOf('@')]]))
            .ToList();
        foreach (var (key, entries) in installed)
        {
            var at = key.LastIndexOf('@');
            if (at < 0 || key[(at + 1)..] != Marketplace || !targets.TryGetValue(key[..at], out var target) || entries is not JsonArray list)
            {
                continue;
            }
            foreach (var entry in list.OfType<JsonObject>())
            {
                var install = new PluginInstall(key, Text(entry, "scope") ?? "user", Text(entry, "projectPath"), Text(entry, "version") ?? "", target);
                if (install.Version == target)
                {
                    continue;
                }
                if (install.Scope != "user" && (install.ProjectPath is null || !Directory.Exists(install.ProjectPath)))
                {
                    orphans.Add(install);
                    continue;
                }
                outdated.Add(install);
            }
        }
        return new PluginPlan(outdated, missing, orphans);
    }

    public async Task<PluginCacheResult> UpdateAsync(CancellationToken ct)
    {
        var (outdated, missing, orphans) = Plan();
        if (outdated.Count == 0 && missing.Count == 0)
        {
            return new PluginCacheResult([], [], orphans);
        }
        var refresh = await RunAsync(["plugin", "marketplace", "update", Marketplace], paths.HomeDir, ct).ConfigureAwait(false);
        if (refresh is not null)
        {
            return new PluginCacheResult([], [.. outdated.Concat(missing).Select(i => new PluginUpdateFailure(i, refresh))], orphans);
        }
        var updated = new List<PluginInstall>();
        var installedNow = new List<PluginInstall>();
        var failed = new List<PluginUpdateFailure>();
        foreach (var install in missing)
        {
            ct.ThrowIfCancellationRequested();
            var error = await RunAsync(["plugin", "install", install.Plugin, "--scope", "user"], paths.HomeDir, ct).ConfigureAwait(false);
            if (error is null)
            {
                installedNow.Add(install);
            }
            else
            {
                failed.Add(new PluginUpdateFailure(install, error));
            }
        }
        foreach (var install in outdated)
        {
            ct.ThrowIfCancellationRequested();
            var directory = install.Scope == "user" ? paths.HomeDir : install.ProjectPath!;
            var error = await RunAsync(["plugin", "update", install.Plugin, "--scope", install.Scope], directory, ct).ConfigureAwait(false);
            if (error is null)
            {
                updated.Add(install);
            }
            else
            {
                failed.Add(new PluginUpdateFailure(install, error));
            }
        }
        return new PluginCacheResult(updated, failed, orphans) { Installed = installedNow };
    }

    public static IReadOnlyList<string> Describe(PluginCacheResult result) =>
    [
        .. result.Installed.Select(i => $"plugin {i.Plugin} (user): installed {i.Target}; takes effect next session"),
        .. result.Updated.Select(i => $"plugin {i.Plugin} ({Where(i)}): {i.Version} → {i.Target}; takes effect next session"),
        .. result.Failed.Select(f => $"plugin {f.Install.Plugin} ({Where(f.Install)}) not updated: {f.Error}"),
        .. result.Orphans.Select(i => $"plugin {i.Plugin} installed in a folder that no longer exists: {i.ProjectPath} ({i.Version})"),
    ];

    public static bool InstalledForUser(HubPaths paths, string plugin) =>
        ReadNode(Path.Combine(paths.ClaudeConfigDir, "plugins", "installed_plugins.json"))?["plugins"]?[plugin] is JsonArray list
        && list.OfType<JsonObject>().Any(entry => Text(entry, "scope") == "user");

    private static string Where(PluginInstall install) => install.Scope == "user" ? "user" : $"{install.Scope} {install.ProjectPath}";

    // Returns null on success, otherwise the reason.
    private async Task<string?> RunAsync(IReadOnlyList<string> args, string directory, CancellationToken ct)
    {
        try
        {
            var r = await runner.RunAsync(Binary, args, directory, Timeout, ct).ConfigureAwait(false);
            if (r.Ok)
            {
                return null;
            }
            var detail = (r.StdErr + "\n" + r.StdOut).Trim();
            return r.TimedOut ? "timed out" : detail.Length > 0 ? detail.Split('\n')[^1].Trim() : $"code {r.ExitCode}";
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            return "claude not found: " + e.Message;
        }
    }

    private Dictionary<string, string> MarketplaceVersions()
    {
        var known = ReadNode(Path.Combine(PluginsDir, "known_marketplaces.json"))?[Marketplace];
        var location = known is null ? null : Text(known, "installLocation") ?? known["source"]?["path"]?.GetValue<string>();
        var plugins = location is null ? null : ReadNode(Path.Combine(location, ".claude-plugin", "marketplace.json"))?["plugins"] as JsonArray;
        var versions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var plugin in plugins?.OfType<JsonObject>() ?? [])
        {
            if (Text(plugin, "name") is { } name && Text(plugin, "version") is { } version)
            {
                versions[name] = version;
            }
        }
        return versions;
    }

    private static string? Text(JsonNode node, string property) =>
        node[property] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static JsonNode? ReadNode(string path)
    {
        try
        {
            return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) : null;
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            return null;
        }
    }
}
