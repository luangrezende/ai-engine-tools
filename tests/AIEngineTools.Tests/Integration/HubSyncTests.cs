using System.Text.Json.Nodes;
using AIEngineTools.Application;
using AIEngineTools.Application.Framework;
using AIEngineTools.Application.Sync;
using AIEngineTools.Core.Text;
using AIEngineTools.Tests.Support;

namespace AIEngineTools.Tests.Integration;

public sealed class FrameworkValidationTests
{
    [Fact]
    public void Real_framework_passes_validation()
    {
        var report = FrameworkValidator.Validate(Path.Combine(TestHub.RealRepository, "framework"), File.ReadAllText(Path.Combine(TestHub.RealRepository, "VERSION")).Trim());
        Assert.True(report.Ok, string.Join("\n", report.Issues.Where(i => i.IsError).Select(i => $"{i.Path}: {i.Message}")));
    }

    [Fact]
    public async Task Invalid_skill_broken_link_and_secret_are_rejected()
    {
        await using var hub = await TestHub.CreateAsync();
        var skill = Path.Combine(hub.Paths.Framework, "plugins", "backend", "skills", "broken");
        Directory.CreateDirectory(skill);
        File.WriteAllText(Path.Combine(skill, "SKILL.md"), "---\nname: Broken Skill\n---\nSee [x](references/does-not-exist.md)\ntoken = \"ghp_" + new string('a', 36) + "\"\n");
        var report = FrameworkValidator.Validate(hub.Paths.Framework, hub.Paths.Version);
        Assert.False(report.Ok);
        Assert.Contains(report.Issues, i => i.Message.Contains("kebab-case", StringComparison.Ordinal));
        Assert.Contains(report.Issues, i => i.Message.Contains("broken link", StringComparison.Ordinal));
        Assert.Contains(report.Issues, i => i.Message.Contains("secret", StringComparison.Ordinal));
        Assert.Contains(report.Issues, i => i.Message.Contains("description", StringComparison.Ordinal));
    }
}

public sealed class HubSyncTests
{
    [Fact]
    public async Task New_skill_reaches_every_registered_project_and_dotnet_rule_stays_out_of_go()
    {
        await using var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        var api = hub.App.Registry.Add(hub.DotnetProject("api"));
        var cli = hub.App.Registry.Add(hub.GoProject("tool"));
        var first = await hub.App.Sync.SyncAsync(null, null, false, false, false, null, CancellationToken.None);
        Assert.All(first, r => Assert.Equal("updated", r.Status));
        Assert.True(File.Exists(Path.Combine(api.Directory!, ".claude", "rules", "ai-engine", "dotnet.md")));
        Assert.False(File.Exists(Path.Combine(cli.Directory!, ".claude", "rules", "ai-engine", "dotnet.md")), ".NET does not apply to a Go project");
        Assert.True(File.Exists(Path.Combine(cli.Directory!, ".claude", "rules", "ai-engine", "go.md")));
        var goSettings = Json.ReadNode(Path.Combine(cli.Directory!, ".claude", "settings.json"))!;
        Assert.Null(goSettings["enabledPlugins"]!["database@ai-engine-tools"]);

        var skillDir = Path.Combine(hub.Paths.Framework, "plugins", "engineering-core", "skills", "new-skill");
        Directory.CreateDirectory(skillDir);
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), "---\nname: new-skill\ndescription: \"Test skill added once.\"\n---\n\n# new\n");
        File.WriteAllText(Path.Combine(hub.Paths.Framework, "rules", "new.md"), "---\npaths:\n  - \"**/*\"\n---\n\n# new rule\n");
        var minimal = Path.Combine(hub.Paths.Framework, "profiles", "minimal.json");
        File.WriteAllText(minimal, File.ReadAllText(minimal).Replace("\"rules\": []", "\"rules\": [\"new\"]", StringComparison.Ordinal));
        hub.SetVersion(TestHub.NextVersion);
        await hub.ReleaseAndPromoteAsync();
        var second = await hub.App.Sync.SyncAsync(null, null, false, false, false, null, CancellationToken.None);
        Assert.All(second, r => Assert.Equal(TestHub.NextVersion, r.Version));
        Assert.All(await hub.App.Sync.StatusAsync(CancellationToken.None), r => Assert.Equal(TestHub.NextVersion, r.Installed));
        foreach (var project in new[] { api, cli })
        {
            Assert.True(File.Exists(Path.Combine(project.Directory!, ".claude", "rules", "ai-engine", "new.md")));
            Assert.Null(ProjectInstaller.ReadManifest(project.Directory!)!.Version);
        }
        var stableDir = hub.App.Releases.ChannelDir("stable");
        Assert.True(File.Exists(Path.Combine(stableDir, "plugins", "engineering-core", "skills", "new-skill", "SKILL.md")), "skill available in the channel marketplace");
        Assert.Equal(TestHub.NextVersion, File.ReadAllText(Path.Combine(stableDir, "RELEASE")).Trim());
    }

    [Fact]
    public async Task Invalid_update_is_rejected_and_channel_keeps_last_good_version()
    {
        await using var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        var agent = Path.Combine(hub.Paths.Framework, "plugins", "backend", "agents", "broken.md");
        File.WriteAllText(agent, "no frontmatter");
        hub.SetVersion(TestHub.NextVersion);
        var release = await hub.App.Releases.CreateAsync(null, CancellationToken.None);
        Assert.False(release.Ok);
        Assert.Equal(TestHub.RealVersion, hub.App.Releases.LoadChannels().Stable);
        Assert.False(Directory.Exists(hub.App.Releases.ReleaseDir(TestHub.NextVersion)));
    }

    [Fact]
    public async Task Same_version_with_different_content_is_rejected()
    {
        await using var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        File.AppendAllText(Path.Combine(hub.Paths.Framework, "rules", "go.md"), "\n- new line\n");
        var again = await hub.App.Releases.CreateAsync(null, CancellationToken.None);
        Assert.False(again.Ok);
        Assert.Contains(again.Messages, m => m.Contains("bump the version", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Global_rollback_returns_projects_to_previous_release()
    {
        await using var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        var api = hub.App.Registry.Add(hub.DotnetProject("api"));
        await hub.App.Sync.SyncAsync(null, null, false, false, false, null, CancellationToken.None);
        File.AppendAllText(Path.Combine(hub.Paths.Framework, "rules", "dotnet.md"), "\n- rule from the next release\n");
        hub.SetVersion(TestHub.NextVersion);
        await hub.ReleaseAndPromoteAsync();
        await hub.App.Sync.SyncAsync(null, null, false, false, false, null, CancellationToken.None);
        Assert.Contains("rule from the next release", File.ReadAllText(Path.Combine(api.Directory!, ".claude", "rules", "ai-engine", "dotnet.md")));

        var rollback = hub.App.Releases.Rollback();
        Assert.True(rollback.Ok, string.Join(";", rollback.Messages));
        Assert.Equal(TestHub.RealVersion, hub.App.Releases.LoadChannels().Stable);
        await hub.App.Sync.SyncAsync(null, null, false, false, false, null, CancellationToken.None);
        Assert.Equal(TestHub.RealVersion, (await hub.App.Sync.StatusAsync(CancellationToken.None)).Single().Installed);
        Assert.DoesNotContain("rule from the next release", File.ReadAllText(Path.Combine(api.Directory!, ".claude", "rules", "ai-engine", "dotnet.md")));
        Assert.Empty(hub.App.Releases.VerifyAll());
    }

    [Fact]
    public async Task Local_customizations_are_preserved_across_updates()
    {
        await using var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        var dir = hub.DotnetProject("api");
        File.WriteAllText(Path.Combine(dir, "CLAUDE.md"), "# API\n\nBusiness rule: an order closes only with payment.\n");
        Directory.CreateDirectory(Path.Combine(dir, ".claude"));
        File.WriteAllText(Path.Combine(dir, ".claude", "settings.json"), "{\"permissions\":{\"allow\":[\"Bash(dotnet test*)\"]},\"model\":\"sonnet\"}");
        var project = hub.App.Registry.Add(dir);
        await hub.App.Sync.SyncAsync(project.Id, null, false, false, false, null, CancellationToken.None);
        var rule = Path.Combine(dir, ".claude", "rules", "ai-engine", "dotnet.md");
        File.AppendAllText(rule, "\n- local owner tweak\n");

        File.AppendAllText(Path.Combine(hub.Paths.Framework, "rules", "dotnet.md"), "\n- hub update\n");
        hub.SetVersion(TestHub.NextVersion);
        await hub.ReleaseAndPromoteAsync();
        var result = (await hub.App.Sync.SyncAsync(project.Id, null, false, false, false, null, CancellationToken.None)).Single();

        Assert.Contains("local owner tweak", File.ReadAllText(rule));
        Assert.Contains("preserved (edited locally)", result.Reason ?? "", StringComparison.Ordinal);
        var claude = File.ReadAllText(Path.Combine(dir, "CLAUDE.md"));
        Assert.Contains("Business rule: an order closes only with payment.", claude);
        Assert.DoesNotContain(TestHub.NextVersion, claude);
        var settings = Json.ReadNode(Path.Combine(dir, ".claude", "settings.json"))!;
        Assert.Equal("sonnet", settings["model"]!.GetValue<string>());
        Assert.Equal("Bash(dotnet test*)", settings["permissions"]!["allow"]![0]!.GetValue<string>());
        Assert.True(settings["enabledPlugins"]!["backend@ai-engine-tools"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Local_edit_equal_to_the_new_release_is_adopted_instead_of_preserved()
    {
        await using var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        var dir = hub.DotnetProject("api");
        var project = hub.App.Registry.Add(dir);
        await hub.App.Sync.SyncAsync(project.Id, null, false, false, false, null, CancellationToken.None);
        var rule = Path.Combine(dir, ".claude", "rules", "ai-engine", "dotnet.md");
        File.AppendAllText(rule, "\n- hub update\n");

        File.AppendAllText(Path.Combine(hub.Paths.Framework, "rules", "dotnet.md"), "\n- hub update\n");
        hub.SetVersion(TestHub.NextVersion);
        await hub.ReleaseAndPromoteAsync();
        var result = (await hub.App.Sync.SyncAsync(project.Id, null, false, false, false, null, CancellationToken.None)).Single();

        Assert.DoesNotContain("preserved", result.Reason ?? "", StringComparison.Ordinal);
        Assert.All(ProjectInstaller.Drift(dir), d => Assert.Equal("ok", d.State));
    }

    [Fact]
    public async Task Init_is_idempotent_and_rollback_restores_and_removes_created_files()
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.GoProject("tool");
        File.WriteAllText(Path.Combine(dir, ".gitignore"), "bin/\n");
        var opts = new ApplyOptions(hub.Paths.Framework, hub.Paths.Version, "development");
        var first = ProjectInstaller.Apply(dir, opts);
        Assert.NotEmpty(first.Changed);
        for (var i = 0; i < 3; i++)
        {
            Assert.Empty(ProjectInstaller.Apply(dir, opts).Changed);
        }
        var rolled = ProjectInstaller.Rollback(dir);
        Assert.Contains(rolled, r => r.StartsWith("removed", StringComparison.Ordinal));
        Assert.Equal("bin/\n", File.ReadAllText(Path.Combine(dir, ".gitignore")));
        Assert.False(File.Exists(Path.Combine(dir, "CLAUDE.md")));
        Assert.False(File.Exists(Path.Combine(dir, ".claude", "ai-engine.json")));
    }

    [Fact]
    public async Task Concurrent_syncs_do_not_corrupt_files()
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.DotnetProject("api");
        var opts = new ApplyOptions(hub.Paths.Framework, hub.Paths.Version, "development");
        await Parallel.ForAsync(0, 8, async (_, ct) => await Task.Run(() => ProjectInstaller.Apply(dir, opts), ct));
        Assert.NotNull(ProjectInstaller.ReadManifest(dir));
        Assert.NotNull(Json.ReadNode(Path.Combine(dir, ".claude", "settings.json")));
        Assert.All(ProjectInstaller.Drift(dir), d => Assert.Equal("ok", d.State));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Path.Combine(dir, "CLAUDE.md")), "BEGIN:ai-engine-tools"));
    }

    [Fact]
    public async Task Busy_project_is_deferred_and_incompatible_project_keeps_version_with_pending()
    {
        await using var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        var api = hub.App.Registry.Add(hub.DotnetProject("api"));
        await hub.App.Sync.SyncAsync(api.Id, null, false, false, false, null, CancellationToken.None);
        var session = Path.Combine(api.Directory!, ".claude", "session");
        Directory.CreateDirectory(session);
        File.WriteAllText(Path.Combine(session, "state-0123456789ab.json"), "{}");
        Assert.Equal("deferred", (await hub.App.Sync.SyncAsync(api.Id, null, false, false, false, "minha-sessao", CancellationToken.None)).Single().Status);
        File.Delete(Path.Combine(session, "state-0123456789ab.json"));

        hub.App.Registry.Update(api.Id, e => e.Profiles = ["profile-that-does-not-exist"]);
        var result = (await hub.App.Sync.SyncAsync(api.Id, null, false, false, false, null, CancellationToken.None)).Single();
        Assert.Equal("incompatible", result.Status);
        Assert.Equal(TestHub.RealVersion, (await hub.App.Sync.StatusAsync(CancellationToken.None)).Single().Installed);
        Assert.Contains("AI Engine Tools sync failed", File.ReadAllText(Path.Combine(api.Directory!, "PENDING.md")));
    }

    [Fact]
    public async Task Release_without_content_change_leaves_versioned_project_files_untouched()
    {
        await using var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        var project = hub.App.Registry.Add(hub.DotnetProject("api"));
        await hub.App.Sync.SyncAsync(project.Id, null, false, false, false, null, CancellationToken.None);
        var before = Snapshot(project.Directory!);
        var manifestText = File.ReadAllText(Path.Combine(project.Directory!, ".claude", "ai-engine.json"));
        Assert.DoesNotContain("\"version\"", manifestText, StringComparison.Ordinal);
        Assert.DoesNotContain("updatedAt", manifestText, StringComparison.Ordinal);

        hub.SetVersion(TestHub.NextVersion);
        await hub.ReleaseAndPromoteAsync();
        var result = (await hub.App.Sync.SyncAsync(project.Id, null, false, false, false, null, CancellationToken.None)).Single();

        Assert.Equal("unchanged", result.Status);
        Assert.Equal(before, Snapshot(project.Directory!));
        Assert.Equal(TestHub.NextVersion, (await hub.App.Sync.StatusAsync(CancellationToken.None)).Single().Installed);
    }

    [Fact]
    public async Task Legacy_manifest_with_version_and_updated_at_is_read_and_cleaned_once()
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.GoProject("tool");
        var opts = new ApplyOptions(hub.Paths.Framework, hub.Paths.Version, "development");
        ProjectInstaller.Apply(dir, opts);
        var path = Path.Combine(dir, ".claude", "ai-engine.json");
        var legacy = Json.ReadNode(path)!;
        legacy["version"] = "0.0.9";
        legacy["updatedAt"] = "2026-01-01T00:00:00-03:00";
        Json.WriteNode(path, legacy);
        Assert.Equal("0.0.9", ProjectInstaller.ReadManifest(dir)!.Version);

        ProjectInstaller.Apply(dir, opts);
        var cleaned = Json.ReadNode(path)!;
        Assert.False(cleaned.ContainsKey("version"));
        Assert.False(cleaned.ContainsKey("updatedAt"));
        Assert.Contains("no changes", ProjectInstaller.Apply(dir, opts).Notes);
    }

    private static Dictionary<string, string> Snapshot(string dir) =>
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Select(f => (Rel: Path.GetRelativePath(dir, f).Replace(Path.DirectorySeparatorChar, '/'), Path: f))
            .Where(f => !f.Rel.StartsWith(".claude/.ai-engine/", StringComparison.Ordinal) && !f.Rel.StartsWith(".git/", StringComparison.Ordinal))
            .ToDictionary(f => f.Rel, f => File.ReadAllText(f.Path));

    [Fact]
    public async Task New_registration_receives_every_compatible_resource()
    {
        await using var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        var dir = hub.DotnetProject("svc");
        File.WriteAllText(Path.Combine(dir, "Dockerfile"), "FROM mcr.microsoft.com/dotnet/aspnet:10.0\n");
        var project = hub.App.Registry.Add(dir);
        await hub.App.Sync.SyncAsync(project.Id, null, false, false, false, null, CancellationToken.None);
        var manifest = ProjectInstaller.ReadManifest(dir)!;
        Assert.Contains("dotnet", manifest.Profiles);
        Assert.Contains("infra", manifest.Profiles);
        foreach (var plugin in new[] { "engineering-core", "backend", "database", "security", "devops" })
        {
            Assert.Contains(plugin, manifest.Plugins);
        }
        Assert.True(File.Exists(Path.Combine(dir, ".claude", "rules", "ai-engine", "docker-ci.md")));
        Assert.True(File.Exists(Path.Combine(dir, "PENDING.md")));
        var catalog = File.ReadAllText(hub.Paths.Catalog);
        Assert.DoesNotContain(hub.Temp.Path.Replace('\\', '/'), catalog.Replace("\\\\", "/"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("${PROJECTS_ROOT}/svc", catalog);
    }

    [Fact]
    public async Task Context_does_not_grow_with_catalog_for_a_given_project()
    {
        await using var hub = await TestHub.CreateAsync();
        var catalog = new FrameworkCatalog(hub.Paths.Framework);
        var before = catalog.EstimateContext(["engineering-core", "backend"]);
        for (var i = 0; i < 20; i++)
        {
            var dir = Path.Combine(hub.Paths.Framework, "plugins", "frontend", "skills", $"extra-{i}");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "SKILL.md"), $"---\nname: extra-{i}\ndescription: \"Extra frontend skill {i} with a reasonably long description to add weight.\"\n---\n\n# x\n" + new string('x', 4000));
            var manual = Path.Combine(hub.Paths.Framework, "plugins", "backend", "skills", $"manual-{i}");
            Directory.CreateDirectory(manual);
            File.WriteAllText(Path.Combine(manual, "SKILL.md"), $"---\nname: manual-{i}\ndescription: \"Comando manual {i}.\"\ndisable-model-invocation: true\n---\n\n# y\n" + new string('y', 4000));
        }
        var after = catalog.EstimateContext(["engineering-core", "backend"]);
        Assert.Equal(before.Total, after.Total);
        Assert.True(catalog.EstimateContext(catalog.Plugins().Select(p => p.Name)).Total > after.Total);
    }

    [Fact]
    public async Task Managed_rule_checked_out_with_other_line_endings_is_not_drift_and_still_updates()
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.DotnetProject("api");
        var opts = new ApplyOptions(hub.Paths.Framework, hub.Paths.Version, "development");
        ProjectInstaller.Apply(dir, opts);
        var rules = ProjectInstaller.ReadManifest(dir)!.Managed.Keys.ToList();
        Assert.NotEmpty(rules);
        foreach (var rel in rules)
        {
            // What git core.autocrlf does on the other machine: same text, opposite line endings.
            var path = Path.Combine(dir, rel);
            var text = File.ReadAllText(path);
            File.WriteAllText(path, text.Contains("\r\n", StringComparison.Ordinal) ? text.Replace("\r\n", "\n", StringComparison.Ordinal) : text.Replace("\n", "\r\n", StringComparison.Ordinal));
        }

        Assert.All(ProjectInstaller.Drift(dir), d => Assert.Equal("ok", d.State));
        var again = ProjectInstaller.Apply(dir, opts);
        Assert.DoesNotContain(again.Notes, n => n.Contains("edited locally", StringComparison.Ordinal));
        Assert.DoesNotContain(again.Changed, c => rules.Contains(c));

        var rule = Path.Combine(hub.Paths.Framework, "rules", Path.GetFileName(rules[0]));
        File.AppendAllText(rule, "- new release line\n");
        ProjectInstaller.Apply(dir, opts);
        Assert.Contains("new release line", File.ReadAllText(Path.Combine(dir, rules[0])));
    }

    [Fact]
    public async Task Manifest_with_raw_crlf_hashes_from_older_engine_is_not_drift_and_is_rewritten_on_sync()
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.DotnetProject("api");
        var opts = new ApplyOptions(hub.Paths.Framework, hub.Paths.Version, "development");
        ProjectInstaller.Apply(dir, opts);
        var manifest = ProjectInstaller.ReadManifest(dir)!;
        foreach (var rel in manifest.Managed.Keys.ToList())
        {
            var path = Path.Combine(dir, rel);
            var crlf = Hashing.NormalizeNewlines(File.ReadAllText(path)).Replace("\n", "\r\n", StringComparison.Ordinal);
            File.WriteAllText(path, crlf);
            manifest.Managed[rel] = Hashing.Sha256(crlf);
        }
        Json.Write(Path.Combine(dir, ProjectInstaller.ManifestPath), manifest);

        Assert.All(ProjectInstaller.Drift(dir), d => Assert.Equal("ok", d.State));
        var again = ProjectInstaller.Apply(dir, opts);
        Assert.DoesNotContain(again.Notes, n => n.Contains("edited locally", StringComparison.Ordinal));
        Assert.All(ProjectInstaller.ReadManifest(dir)!.Managed, kv => Assert.Equal(Hashing.TextSha256(File.ReadAllText(Path.Combine(dir, kv.Key))), kv.Value));
    }

    [Fact]
    public async Task Disabling_catalog_project_is_local_to_the_machine_and_enabling_clears_it()
    {
        await using var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        var project = hub.App.Registry.Add(hub.DotnetProject("api"));

        hub.App.Registry.SetEnabled(project.Id, false);

        var shared = Json.ReadNode(hub.Paths.Catalog)!["projects"]!.AsArray().Single(p => p!["id"]!.GetValue<string>() == project.Id)!;
        Assert.True(shared["enabled"]!.GetValue<bool>());
        Assert.False(hub.App.Registry.Get(project.Id).Entry.Enabled);
        Assert.Equal("skipped", (await hub.App.Sync.SyncAsync(project.Id, null, false, false, false, null, CancellationToken.None)).Single().Status);

        hub.App.Registry.SetEnabled(project.Id, true);

        Assert.True(hub.App.Registry.Get(project.Id).Entry.Enabled);
        Assert.Empty(Json.ReadNode(hub.Paths.LocalRegistry)!["enabled"]!.AsObject());
    }
}

public sealed class BootstrapTests
{
    [Fact]
    public async Task Bootstrap_is_idempotent_preserves_user_settings_detects_legacy_and_rolls_back()
    {
        await using var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        var settingsPath = Path.Combine(hub.Paths.ClaudeConfigDir, "settings.json");
        File.WriteAllText(settingsPath, "{\"theme\":\"dark\",\"hooks\":{\"PreToolUse\":[{\"hooks\":[{\"type\":\"command\",\"command\":\"node effects-gate.mjs\"}]}]}}");
        File.WriteAllText(Path.Combine(hub.Paths.ClaudeConfigDir, "CLAUDE.md"), "# My rules\nspeak English\n");

        var first = hub.App.Bootstrapper.Apply(new BootstrapOptions("stable", AutoMode: true));
        Assert.NotNull(first.BackupId);
        Assert.Contains(first.Notes, n => n.Contains("effects-gate", StringComparison.Ordinal));
        var second = hub.App.Bootstrapper.Apply(new BootstrapOptions("stable", AutoMode: true));
        Assert.Empty(second.Changed);

        var settings = Json.ReadNode(settingsPath)!;
        Assert.Equal("dark", settings["theme"]!.GetValue<string>());
        Assert.Equal("auto", settings["permissions"]!["defaultMode"]!.GetValue<string>());
        Assert.True(settings["enabledPlugins"]!["engineering-core@ai-engine-tools"]!.GetValue<bool>());
        Assert.Equal(hub.App.Releases.ChannelDir("stable"), settings["extraKnownMarketplaces"]!["ai-engine-tools"]!["source"]!["path"]!.GetValue<string>());
        var claude = File.ReadAllText(Path.Combine(hub.Paths.ClaudeConfigDir, "CLAUDE.md"));
        Assert.StartsWith("# My rules\nspeak English", claude);
        Assert.Contains("BEGIN:ai-engine", claude, StringComparison.Ordinal);
        Assert.True(hub.App.Bootstrapper.Inspect("stable").CoreBlockCurrent);

        hub.App.Bootstrapper.Rollback(first.BackupId);
        Assert.Equal("{\"theme\":\"dark\",\"hooks\":{\"PreToolUse\":[{\"hooks\":[{\"type\":\"command\",\"command\":\"node effects-gate.mjs\"}]}]}}", File.ReadAllText(settingsPath));
        Assert.Equal("# My rules\nspeak English\n", File.ReadAllText(Path.Combine(hub.Paths.ClaudeConfigDir, "CLAUDE.md")));
    }

    [Fact]
    public async Task Uninstall_removes_only_what_bootstrap_added()
    {
        await using var hub = await TestHub.CreateAsync();
        File.WriteAllText(Path.Combine(hub.Paths.ClaudeConfigDir, "settings.json"), "{\"enabledPlugins\":{\"superpowers@claude-plugins-official\":true}}");
        hub.App.Bootstrapper.Apply(new BootstrapOptions("development"));
        hub.App.Bootstrapper.Uninstall();
        var settings = Json.ReadNode(Path.Combine(hub.Paths.ClaudeConfigDir, "settings.json"))!;
        Assert.True(settings["enabledPlugins"]!["superpowers@claude-plugins-official"]!.GetValue<bool>());
        Assert.Null(settings["enabledPlugins"]!["engineering-core@ai-engine-tools"]);
        Assert.Null(ManagedBlock.Body(File.ReadAllText(Path.Combine(hub.Paths.ClaudeConfigDir, "CLAUDE.md"))));
        Assert.False(File.Exists(hub.Paths.Pointer));
    }

    [Fact]
    public async Task Bootstrap_enables_prompt_suggestions_and_keeps_other_env_vars()
    {
        await using var hub = await TestHub.CreateAsync();
        var settingsPath = Path.Combine(hub.Paths.ClaudeConfigDir, "settings.json");
        File.WriteAllText(settingsPath, "{\"env\":{\"FOO\":\"1\"}}");
        hub.App.Bootstrapper.Apply(new BootstrapOptions("development"));
        var env = Json.ReadNode(settingsPath)!["env"]!;
        Assert.Equal("true", env["CLAUDE_CODE_ENABLE_PROMPT_SUGGESTION"]!.GetValue<string>());
        Assert.Equal("1", env["FOO"]!.GetValue<string>());
    }

    [Fact]
    public async Task Bootstrap_keeps_prompt_suggestions_off_when_owner_disabled_them()
    {
        await using var hub = await TestHub.CreateAsync();
        var settingsPath = Path.Combine(hub.Paths.ClaudeConfigDir, "settings.json");
        File.WriteAllText(settingsPath, "{\"env\":{\"CLAUDE_CODE_ENABLE_PROMPT_SUGGESTION\":\"false\"}}");
        hub.App.Bootstrapper.Apply(new BootstrapOptions("development"));
        Assert.Equal("false", Json.ReadNode(settingsPath)!["env"]!["CLAUDE_CODE_ENABLE_PROMPT_SUGGESTION"]!.GetValue<string>());
    }

    [Fact]
    public async Task Bootstrap_sends_subagents_without_model_to_sonnet()
    {
        await using var hub = await TestHub.CreateAsync();
        var settingsPath = Path.Combine(hub.Paths.ClaudeConfigDir, "settings.json");
        File.WriteAllText(settingsPath, "{}");
        hub.App.Bootstrapper.Apply(new BootstrapOptions("development"));
        Assert.Equal("sonnet", Json.ReadNode(settingsPath)!["env"]!["CLAUDE_CODE_SUBAGENT_MODEL"]!.GetValue<string>());
    }

    [Fact]
    public async Task Bootstrap_keeps_the_subagent_model_the_owner_chose()
    {
        await using var hub = await TestHub.CreateAsync();
        var settingsPath = Path.Combine(hub.Paths.ClaudeConfigDir, "settings.json");
        File.WriteAllText(settingsPath, "{\"env\":{\"CLAUDE_CODE_SUBAGENT_MODEL\":\"opus\"}}");
        hub.App.Bootstrapper.Apply(new BootstrapOptions("development"));
        Assert.Equal("opus", Json.ReadNode(settingsPath)!["env"]!["CLAUDE_CODE_SUBAGENT_MODEL"]!.GetValue<string>());
    }

    [Fact]
    public async Task Bootstrap_removes_claude_attribution_from_commits_and_prs()
    {
        await using var hub = await TestHub.CreateAsync();
        var settingsPath = Path.Combine(hub.Paths.ClaudeConfigDir, "settings.json");
        File.WriteAllText(settingsPath, "{\"attribution\":{\"commit\":\"Co-Authored-By: Claude\",\"extra\":1}}");
        hub.App.Bootstrapper.Apply(new BootstrapOptions("development"));
        var attribution = Json.ReadNode(settingsPath)!["attribution"]!;
        Assert.Equal("", attribution["commit"]!.GetValue<string>());
        Assert.Equal("", attribution["pr"]!.GetValue<string>());
        Assert.False(attribution["sessionUrl"]!.GetValue<bool>());
        Assert.Equal(1, attribution["extra"]!.GetValue<int>());
    }

    [Fact]
    public async Task Sync_status_shows_a_disabled_project_as_off_not_outdated()
    {
        await using var hub = await TestHub.CreateAsync();
        var project = hub.App.Registry.Add(hub.DotnetProject("off"));
        hub.App.Registry.SetEnabled(project.Id, false);

        var row = Assert.Single(await hub.App.Sync.StatusAsync(CancellationToken.None));

        Assert.Equal("off", row.Summary);
    }

    [Fact]
    public async Task Doctor_warns_about_a_missing_folder_only_while_the_project_is_enabled()
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.DotnetProject("missing");
        var project = hub.App.Registry.Add(dir);
        Directory.Delete(dir, true);
        var area = $"project {project.Id}";

        Assert.Contains(await hub.App.Doctor.RunAsync(CancellationToken.None), c => c.Area == area);
        hub.App.Registry.SetEnabled(project.Id, false);
        Assert.DoesNotContain(await hub.App.Doctor.RunAsync(CancellationToken.None), c => c.Area == area);
    }

    [Fact]
    public async Task Bypass_mode_is_never_set_as_autonomy()
    {
        await using var hub = await TestHub.CreateAsync();
        File.WriteAllText(Path.Combine(hub.Paths.ClaudeConfigDir, "settings.json"), "{\"permissions\":{\"defaultMode\":\"bypassPermissions\"}}");
        var result = hub.App.Bootstrapper.Apply(new BootstrapOptions("development", AutoMode: true, DisableBypass: true));
        Assert.Contains(result.Notes, n => n.Contains("bypassPermissions", StringComparison.Ordinal));
        var permissions = Json.ReadNode(Path.Combine(hub.Paths.ClaudeConfigDir, "settings.json"))!["permissions"]!;
        Assert.Equal("disable", permissions["disableBypassPermissionsMode"]!.GetValue<string>());
        var checks = await hub.App.Doctor.RunAsync(CancellationToken.None);
        Assert.Contains(checks, c => c.Area == "claude: mode" && c.Failed);
    }
}
