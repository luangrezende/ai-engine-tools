using System.Text.Json.Nodes;
using AIEngineTools.Application;
using AIEngineTools.Tests.Support;

namespace AIEngineTools.Tests.Integration;

public sealed class PluginCacheTests
{
    private const string Core = "engineering-core@ai-engine-tools";

    private static void Install(TestHub hub, params (string Plugin, string Scope, string? ProjectPath, string Version)[] installs)
    {
        var dir = Path.Combine(hub.Paths.ClaudeConfigDir, "plugins");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "known_marketplaces.json"),
            new JsonObject { ["ai-engine-tools"] = new JsonObject { ["installLocation"] = hub.Paths.Framework } }.ToJsonString());
        var plugins = new JsonObject();
        foreach (var group in installs.GroupBy(i => i.Plugin))
        {
            var entries = new JsonArray();
            foreach (var (_, scope, projectPath, version) in group)
            {
                var entry = new JsonObject { ["scope"] = scope, ["version"] = version };
                if (projectPath is not null)
                {
                    entry["projectPath"] = projectPath;
                }
                entries.Add(entry);
            }
            plugins[group.Key] = entries;
        }
        File.WriteAllText(Path.Combine(dir, "installed_plugins.json"), new JsonObject { ["version"] = 2, ["plugins"] = plugins }.ToJsonString());
    }

    private static List<(string Call, string Directory)> ClaudeCalls(TestHub hub) => hub.Runner.Invocations.Where(i => i.Call.StartsWith("claude ", StringComparison.Ordinal)).ToList();

    [Fact]
    public async Task Outdated_installs_are_updated_in_their_own_scope_and_orphans_are_only_reported()
    {
        await using var hub = await TestHub.CreateAsync();
        var current = hub.Paths.Version;
        var project = hub.DotnetProject("api");
        var upToDate = hub.DotnetProject("web");
        var gone = Path.Combine(hub.Temp.Path, "deleted");
        Install(hub,
            (Core, "user", null, "0.1.5"),
            (Core, "project", project, "0.1.5"),
            (Core, "project", gone, "0.1.5"),
            (Core, "project", upToDate, current),
            ("caveman@caveman", "user", null, "1.0.0"));
        hub.Runner.Scripted["claude plugin"] = new ProcessResult(0, "ok", "", false);

        var result = await hub.App.Plugins.UpdateAsync(CancellationToken.None);

        Assert.Equal(
            [
                ("claude plugin marketplace update ai-engine-tools", hub.Paths.HomeDir),
                ($"claude plugin update {Core} --scope user", hub.Paths.HomeDir),
                ($"claude plugin update {Core} --scope project", project),
            ],
            ClaudeCalls(hub));
        Assert.Equal(2, result.Updated.Count);
        Assert.Empty(result.Failed);
        Assert.Equal(gone, Assert.Single(result.Orphans).ProjectPath);
    }

    [Fact]
    public async Task Plugin_enabled_for_the_user_but_never_installed_is_installed_in_user_scope()
    {
        await using var hub = await TestHub.CreateAsync();
        Install(hub, (Core, "project", hub.DotnetProject("api"), hub.Paths.Version));
        File.WriteAllText(Path.Combine(hub.Paths.ClaudeConfigDir, "settings.json"),
            $"{{\"enabledPlugins\":{{\"{Core}\":true,\"engineering-hub@ai-engine-tools\":false,\"caveman@caveman\":true}}}}");
        hub.Runner.Scripted["claude plugin"] = new ProcessResult(0, "ok", "", false);

        var result = await hub.App.Plugins.UpdateAsync(CancellationToken.None);

        Assert.Equal(
            [
                ("claude plugin marketplace update ai-engine-tools", hub.Paths.HomeDir),
                ($"claude plugin install {Core} --scope user", hub.Paths.HomeDir),
            ],
            ClaudeCalls(hub));
        Assert.Equal(Core, Assert.Single(result.Installed).Plugin);
    }

    [Fact]
    public async Task Bootstrap_asks_for_aet_plugins_only_while_the_core_plugin_is_missing_for_the_user()
    {
        await using var hub = await TestHub.CreateAsync();
        const string note = "aet plugins";

        var first = hub.App.Bootstrapper.Apply(new Application.Sync.BootstrapOptions("development"));
        Assert.Contains(first.Notes, n => n.Contains(note, StringComparison.Ordinal));

        Install(hub, (Core, "user", null, hub.Paths.Version));
        File.Delete(Path.Combine(hub.Paths.ClaudeConfigDir, "settings.json"));
        var again = hub.App.Bootstrapper.Apply(new Application.Sync.BootstrapOptions("development"));
        Assert.DoesNotContain(again.Notes, n => n.Contains(note, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Nothing_outdated_runs_no_claude_command()
    {
        await using var hub = await TestHub.CreateAsync();
        Install(hub, (Core, "user", null, hub.Paths.Version));

        var result = await hub.App.Plugins.UpdateAsync(CancellationToken.None);

        Assert.Empty(ClaudeCalls(hub));
        Assert.Empty(result.Updated);
    }

    [Fact]
    public async Task Failed_update_is_reported_with_the_cli_error()
    {
        await using var hub = await TestHub.CreateAsync();
        Install(hub, (Core, "user", null, "0.1.5"));
        hub.Runner.Scripted["claude plugin marketplace"] = new ProcessResult(0, "ok", "", false);
        hub.Runner.Scripted["claude plugin update"] = new ProcessResult(1, "", "Plugin not found", false);

        var result = await hub.App.Plugins.UpdateAsync(CancellationToken.None);

        Assert.Empty(result.Updated);
        Assert.Contains("Plugin not found", Assert.Single(result.Failed).Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_the_marketplace_registered_nothing_is_planned()
    {
        await using var hub = await TestHub.CreateAsync();

        var result = await hub.App.Plugins.UpdateAsync(CancellationToken.None);

        Assert.Empty(ClaudeCalls(hub));
        Assert.Empty(result.Updated);
        Assert.Empty(result.Orphans);
    }
}
