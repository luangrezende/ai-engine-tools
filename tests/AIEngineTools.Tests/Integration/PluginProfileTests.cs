using System.Text.Json.Nodes;
using AIEngineTools.Application.Sync;
using AIEngineTools.Tests.Support;

namespace AIEngineTools.Tests.Integration;

public sealed class PluginProfileTests
{
    private const string FrontendDesign = "frontend-design@claude-plugins-official";
    private const string Hub = "engineering-hub@ai-engine-tools";

    private static JsonObject Enabled(string dir) => JsonNode.Parse(File.ReadAllText(Path.Combine(dir, ".claude", "settings.json")))!["enabledPlugins"]!.AsObject();

    private static ApplyOptions Options(TestHub hub, params string[] profiles) =>
        new(hub.Paths.Framework, hub.Paths.Version, "development", Profiles: profiles.Length > 0 ? profiles : null);

    [Fact]
    public async Task Sync_switches_off_global_plugins_outside_the_project_profiles()
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.DotnetProject("api");

        var result = ProjectInstaller.Apply(dir, Options(hub, "dotnet"));

        Assert.False(Enabled(dir)[FrontendDesign]!.GetValue<bool>());
        Assert.False(Enabled(dir)[Hub]!.GetValue<bool>());
        Assert.Equal([Hub, FrontendDesign], result.Manifest.ProfileOff!.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Sync_keeps_a_plugin_switch_the_owner_wrote()
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.DotnetProject("api");
        Directory.CreateDirectory(Path.Combine(dir, ".claude"));
        File.WriteAllText(Path.Combine(dir, ".claude", "settings.json"), $"{{\"enabledPlugins\":{{\"{FrontendDesign}\":true}}}}");

        var result = ProjectInstaller.Apply(dir, Options(hub, "dotnet"));

        Assert.True(Enabled(dir)[FrontendDesign]!.GetValue<bool>());
        Assert.DoesNotContain(FrontendDesign, result.Manifest.ProfileOff ?? []);
    }

    [Fact]
    public async Task Switch_set_by_sync_is_undone_when_the_profile_starts_to_need_the_plugin()
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.DotnetProject("app");
        ProjectInstaller.Apply(dir, Options(hub, "dotnet"));

        var result = ProjectInstaller.Apply(dir, Options(hub, "dotnet", "react"));

        Assert.False(Enabled(dir).ContainsKey(FrontendDesign));
        Assert.False(Enabled(dir)[Hub]!.GetValue<bool>());
        Assert.Equal([Hub], result.Manifest.ProfileOff);
    }

    [Fact]
    public async Task Hub_maintenance_plugin_stays_on_in_the_hub_repository()
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.DotnetProject("hub-repo");
        Directory.CreateDirectory(Path.Combine(dir, "framework", ".claude-plugin"));
        File.WriteAllText(Path.Combine(dir, "framework", ".claude-plugin", "marketplace.json"), "{}");

        ProjectInstaller.Apply(dir, Options(hub, "dotnet"));

        Assert.False(Enabled(dir).ContainsKey(Hub));
    }
}
