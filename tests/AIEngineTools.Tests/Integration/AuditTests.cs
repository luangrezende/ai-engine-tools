using AIEngineTools.Application;
using AIEngineTools.Application.Audit;
using AIEngineTools.Core.Audit;
using AIEngineTools.Core.Text;
using AIEngineTools.Tests.Support;

namespace AIEngineTools.Tests.Integration;

public sealed class AuditTests
{
    private static async Task<(TestHub Hub, Application.Registry.RegisteredProject Project)> NodeProjectAsync()
    {
        var hub = await TestHub.CreateAsync();
        var dir = hub.Temp.Sub("projects", "web");
        File.WriteAllText(Path.Combine(dir, "package.json"), "{\"name\":\"web\",\"dependencies\":{\"react\":\"18.2.0\",\"lodash\":\"4.17.20\"}}");
        File.WriteAllText(Path.Combine(dir, "README.md"), "# web\n");
        File.WriteAllText(Path.Combine(dir, "Dockerfile"), "FROM node:latest\nCOPY . .\n");
        Directory.CreateDirectory(Path.Combine(dir, "src"));
        File.WriteAllText(Path.Combine(dir, "src", "config.ts"), "export const key = \"AKIA" + "ABCDEFGHIJKLMNOP\";\n");
        File.WriteAllText(Path.Combine(dir, "src", "app.ts"), "export const app = 1;\n");
        hub.Runner.Scripted["npm outdated"] = new ProcessResult(1, "{\"react\":{\"current\":\"18.2.0\",\"wanted\":\"18.3.1\",\"latest\":\"19.1.0\"},\"lodash\":{\"current\":\"4.17.20\",\"wanted\":\"4.17.21\",\"latest\":\"4.17.21\"}}", "", false);
        hub.Runner.Scripted["npm audit"] = new ProcessResult(1, "{\"metadata\":{\"vulnerabilities\":{\"critical\":1,\"high\":2,\"moderate\":0}}}", "", false);
        var project = hub.App.Registry.Add(dir);
        return (hub, project);
    }

    private static Dictionary<string, string> Snapshot(string dir) =>
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToDictionary(f => Path.GetRelativePath(dir, f), f => Hashing.Sha256(File.ReadAllBytes(f)));

    [Theory]
    [InlineData("## Commands", "Tests")]
    [InlineData("## Comandos", "Testes")]
    public async Task Empty_command_template_is_reported_in_english_and_legacy_portuguese_claude_md(string heading, string testsLabel)
    {
        var (hub, project) = await NodeProjectAsync();
        await using var _ = hub;
        File.WriteAllText(Path.Combine(project.Directory!, "CLAUDE.md"), $"# web\n\n{heading}\n- Build:\n- {testsLabel}:\n- Lint:\n");
        var report = await hub.App.Audits.AuditAsync(project, new AuditOptions(RegisterBacklog: false, ApplyAutoFix: false), CancellationToken.None);
        Assert.Contains(report.Findings, f => f.Rule == "doc-commands");
    }

    [Fact]
    public async Task Detects_outdated_and_vulnerable_dependencies_secrets_and_infra_with_evidence()
    {
        var (hub, project) = await NodeProjectAsync();
        await using var _ = hub;
        var report = await hub.App.Audits.AuditAsync(project, new AuditOptions(RegisterBacklog: true, ApplyAutoFix: false), CancellationToken.None);
        Assert.Contains(report.Findings, f => f.Rule == "dep-major" && f.Title.Contains("react", StringComparison.Ordinal) && f.Class == FindingClass.Backlog);
        Assert.Contains(report.Findings, f => f.Rule == "dep-minor" && f.Evidence.Contains("lodash@4.17.21", StringComparison.Ordinal));
        Assert.Contains(report.Findings, f => f.Rule == "dep-vuln" && f.Priority == "P1");
        var secret = Assert.Single(report.Findings, f => f.Rule == "secret-in-file");
        Assert.Equal(FindingClass.Authorization, secret.Class);
        Assert.DoesNotContain("ABCDEFGHIJKLMNOP", secret.Evidence);
        Assert.Contains(report.Findings, f => f.Rule == "docker-latest");
        Assert.Contains(report.Findings, f => f.Rule == "no-tests" && f.Priority == "P2");
        Assert.Contains(report.Health.Categories, c => c.Category == AuditCategory.UiUx && c.Status == MeasureStatus.NotMeasured);
        Assert.Contains(report.Health.Categories, c => c.Category == AuditCategory.Ai && c.Status == MeasureStatus.NotApplicable);
        Assert.Contains(report.Health.Categories, c => c.Category == AuditCategory.Performance && c.Status == MeasureStatus.NotMeasured);
        var pending = File.ReadAllText(Path.Combine(project.Directory!, "PENDING.md"));
        Assert.Contains("npm vulnerabilities: 1 critical, 2 high", pending);
        Assert.Contains("Possible secret in config.ts", pending);
        Assert.DoesNotContain("with patch/minor updates", pending);
    }

    [Fact]
    public async Task Public_key_public_env_and_test_fixture_never_become_p1_authorization()
    {
        var (hub, project) = await NodeProjectAsync();
        await using var _ = hub;
        var dir = project.Directory!;
        File.WriteAllText(Path.Combine(dir, "release-public.pem"), "-----BEGIN PUBLIC KEY-----\nMIIB\n-----END PUBLIC KEY-----\n");
        File.WriteAllText(Path.Combine(dir, ".env.development"), "VITE_API_BASE_URL=https://api.local\n");
        Directory.CreateDirectory(Path.Combine(dir, "tests"));
        File.WriteAllText(Path.Combine(dir, "tests", "TokenTests.cs"), "class T { const string Token = \"" + "abcdefghijklmnopqrstu" + "\"; }\n");
        var report = await hub.App.Audits.AuditAsync(project, new AuditOptions(RegisterBacklog: false, ApplyAutoFix: false), CancellationToken.None);
        Assert.DoesNotContain(report.Findings, f => f.Rule == "secret-file-tracked");
        var fixture = Assert.Single(report.Findings, f => f.Rule == "secret-in-test");
        Assert.Equal("P3", fixture.Priority);
        Assert.Equal(FindingClass.Backlog, fixture.Class);
        Assert.Equal(FindingClass.Authorization, Assert.Single(report.Findings, f => f.Rule == "secret-in-file").Class);
    }

    [Fact]
    public async Task Secret_shaped_example_in_documentation_is_p3_backlog()
    {
        var (hub, project) = await NodeProjectAsync();
        await using var _ = hub;
        File.WriteAllText(Path.Combine(project.Directory!, "GUIA.md"), "```\npostgres://app:" + "s3cretPass@localhost:5432/x\n```\n");
        var report = await hub.App.Audits.AuditAsync(project, new AuditOptions(RegisterBacklog: false, ApplyAutoFix: false), CancellationToken.None);
        var doc = Assert.Single(report.Findings, f => f.Rule == "secret-in-docs");
        Assert.Equal("P3", doc.Priority);
        Assert.Equal(FindingClass.Backlog, doc.Class);
        Assert.DoesNotContain(report.Findings, f => f.Rule == "secret-in-file" && f.Local == "GUIA.md");
    }

    [Fact]
    public async Task Workspace_without_git_does_not_audit_nested_repositories_or_managed_projects()
    {
        var (hub, project) = await NodeProjectAsync();
        await using var _ = hub;
        var dir = project.Directory!;
        var secret = "export const key = \"AKIA" + "ABCDEFGHIJKLMNOP\";\n";
        var repo = Path.Combine(dir, "repo");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        File.WriteAllText(Path.Combine(repo, ".env"), "API_TOKEN=x\n");
        File.WriteAllText(Path.Combine(repo, "leak.ts"), secret);
        var managed = Path.Combine(dir, "managed");
        Directory.CreateDirectory(Path.Combine(managed, ".claude"));
        File.WriteAllText(Path.Combine(managed, ".claude", "ai-engine.json"), "{}");
        File.WriteAllText(Path.Combine(managed, "leak.ts"), secret);
        var report = await hub.App.Audits.AuditAsync(project, new AuditOptions(RegisterBacklog: false, ApplyAutoFix: false), CancellationToken.None);
        Assert.DoesNotContain(report.Findings, f => f.Local.StartsWith("repo/", StringComparison.Ordinal) || f.Local.StartsWith("managed/", StringComparison.Ordinal));
        Assert.Contains(report.Findings, f => f.Rule == "secret-in-file" && f.Local == "src/config.ts");
    }

    [Fact]
    public async Task Incremental_audit_after_an_engine_change_rescans_unchanged_files()
    {
        var (hub, project) = await NodeProjectAsync();
        await using var _ = hub;
        Directory.CreateDirectory(Path.Combine(project.Directory!, "tests"));
        File.WriteAllText(Path.Combine(project.Directory!, "tests", "TokenTests.cs"), "class T { const string Token = \"" + "abcdefghijklmnopqrstu" + "\"; }\n");
        var options = new AuditOptions(RegisterBacklog: false, ApplyAutoFix: false);
        var first = await hub.App.Audits.AuditAsync(project, options, CancellationToken.None);
        Assert.Contains(first.Findings, f => f.Rule == "secret-in-test");

        await using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={hub.Paths.Database};Pooling=False"))
        {
            await c.OpenAsync();
            await Dapper.SqlMapper.ExecuteAsync(c, "UPDATE findings SET rule = 'secret-in-file', priority = 'P1' WHERE rule = 'secret-in-test'");
        }
        var key = "audit-cache:" + project.Id;
        var cache = System.Text.Json.Nodes.JsonNode.Parse((await hub.App.Store.GetValueAsync(key, CancellationToken.None))!)!.AsObject();
        Assert.True(cache.Remove("engine"));
        cache["engine"] = "motor-anterior";
        await hub.App.Store.SetValueAsync(key, cache.ToJsonString(), CancellationToken.None);

        var second = await hub.App.Audits.AuditAsync(project, options, CancellationToken.None);
        Assert.Contains(second.Findings, f => f.Rule == "secret-in-test" && f.Local.EndsWith("TokenTests.cs", StringComparison.Ordinal));
        Assert.DoesNotContain(second.Findings, f => f.Rule == "secret-in-file" && f.Local.EndsWith("TokenTests.cs", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("none", null)]
    [InlineData("patch", "dotnet add \"src/api.csproj\" package Serilog --version 4.0.2")]
    [InlineData("minor", "dotnet add \"src/api.csproj\" package Serilog --version 4.0.2 && dotnet add \"src/api.csproj\" package Polly --version 8.6.0")]
    public async Task NuGet_patch_and_minor_follow_the_auto_update_policy(string autoUpdate, string? expectedFix)
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.Temp.Sub("projects", "nuget");
        Directory.CreateDirectory(Path.Combine(dir, "src"));
        var csproj = Path.Combine(dir, "src", "api.csproj");
        File.WriteAllText(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        File.WriteAllText(Path.Combine(dir, "src", "Program.cs"), "return 0;\n");
        var json = "{\"projects\":[{\"path\":" + System.Text.Json.JsonSerializer.Serialize(csproj) + ",\"frameworks\":[{\"topLevelPackages\":["
            + "{\"id\":\"Serilog\",\"resolvedVersion\":\"4.0.1\",\"latestVersion\":\"4.0.2\"},"
            + "{\"id\":\"Polly\",\"resolvedVersion\":\"8.5.0\",\"latestVersion\":\"8.6.0\"},"
            + "{\"id\":\"Dapper\",\"resolvedVersion\":\"1.0.0\",\"latestVersion\":\"2.0.0\"}]}]}]}";
        hub.Runner.Scripted[$"dotnet list {csproj} package --outdated"] = new ProcessResult(0, json, "", false);
        var project = hub.App.Registry.Add(dir);
        hub.App.Registry.Update(project.Id, e => e.Audit.AutoUpdate = autoUpdate);
        project = hub.App.Registry.Get(project.Id);

        var report = await hub.App.Audits.AuditAsync(project, new AuditOptions(RegisterBacklog: false, ApplyAutoFix: false), CancellationToken.None);

        var minor = Assert.Single(report.Findings, f => f.Rule == "dep-minor-nuget");
        Assert.Equal(expectedFix, minor.Fix);
        Assert.Equal(expectedFix is null ? FindingClass.Backlog : FindingClass.AutoFix, minor.Class);
        Assert.Contains(report.Findings, f => f.Rule == "dep-major" && f.Title.StartsWith("Dapper", StringComparison.Ordinal) && f.Class == FindingClass.Backlog);
    }

    [Theory]
    [InlineData("none", null)]
    [InlineData("patch", "uv lock --upgrade-package urllib3==2.2.2 && uv sync")]
    [InlineData("minor", "uv lock --upgrade-package urllib3==2.2.2 --upgrade-package rich==13.9.0 && uv sync")]
    public async Task Python_uv_patch_and_minor_follow_the_auto_update_policy(string autoUpdate, string? expectedFix)
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.Temp.Sub("projects", "py");
        File.WriteAllText(Path.Combine(dir, "pyproject.toml"),
            "[project]\nname = \"py\"\nversion = \"0.1.0\"\ndependencies = [\"URLLib3>=2\", \"pydantic[email]>=1\", \"rich>=13\"]\n\n[dependency-groups]\ndev = [\"httpx>=0.27\"]\n");
        Directory.CreateDirectory(Path.Combine(dir, ".venv"));
        File.WriteAllText(Path.Combine(dir, "uv.lock"), "version = 1\n");
        File.WriteAllText(Path.Combine(dir, "main.py"), "print(1)\n");
        hub.Runner.Scripted["uv pip list --outdated --format json"] = new ProcessResult(0,
            "[{\"name\":\"urllib3\",\"version\":\"2.2.1\",\"latest_version\":\"2.2.2\"},{\"name\":\"httpx\",\"version\":\"0.27.0\",\"latest_version\":\"0.28.0\"},{\"name\":\"rich\",\"version\":\"13.7.0\",\"latest_version\":\"13.9.0\"},"
            + "{\"name\":\"pydantic\",\"version\":\"1.10.0\",\"latest_version\":\"2.0.0\"},{\"name\":\"idna\",\"version\":\"3.6\",\"latest_version\":\"3.7\"}]", "", false);
        var project = hub.App.Registry.Add(dir);
        hub.App.Registry.Update(project.Id, e => e.Audit.AutoUpdate = autoUpdate);
        project = hub.App.Registry.Get(project.Id);

        var report = await hub.App.Audits.AuditAsync(project, new AuditOptions(RegisterBacklog: false, ApplyAutoFix: false), CancellationToken.None);

        var minor = Assert.Single(report.Findings, f => f.Rule == "dep-minor-python");
        Assert.Equal(expectedFix, minor.Fix);
        Assert.Equal(expectedFix is null ? FindingClass.Backlog : FindingClass.AutoFix, minor.Class);
        Assert.DoesNotContain("idna", minor.Evidence, StringComparison.Ordinal);
        Assert.Contains(report.Findings, f => f.Rule == "dep-major" && f.Title.StartsWith("pydantic", StringComparison.Ordinal) && f.Class == FindingClass.Backlog);
        Assert.Contains(report.Findings, f => f.Rule == "dep-major" && f.Title.StartsWith("httpx", StringComparison.Ordinal) && f.Class == FindingClass.Backlog);
    }

    [Theory]
    [InlineData("none", null)]
    [InlineData("patch", "go get example.com/log@v1.2.4 && go mod tidy")]
    [InlineData("minor", "go get example.com/log@v1.2.4 && go get example.com/web@v1.5.0 && go mod tidy")]
    public async Task Go_direct_modules_patch_and_minor_follow_the_auto_update_policy(string autoUpdate, string? expectedFix)
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.Temp.Sub("projects", "gomod");
        File.WriteAllText(Path.Combine(dir, "go.mod"), "module example.com/app\n\ngo 1.22\n");
        File.WriteAllText(Path.Combine(dir, "main.go"), "package main\n\nfunc main() {}\n");
        hub.Runner.Scripted["go list -m -u -json all"] = new ProcessResult(0,
            "{\"Path\":\"example.com/app\",\"Main\":true}\n"
            + "{\"Path\":\"example.com/log\",\"Version\":\"v1.2.3\",\"Update\":{\"Path\":\"example.com/log\",\"Version\":\"v1.2.4\"}}\n"
            + "{\n\t\"Path\": \"example.com/web\",\n\t\"Version\": \"v1.4.0\",\n\t\"Update\": {\n\t\t\"Path\": \"example.com/web\",\n\t\t\"Version\": \"v1.5.0\"\n\t},\n\t\"GoMod\": \"x/go.mod\"\n}\n"
            + "{\"Path\":\"example.com/db\",\"Version\":\"v1.0.0\",\"Update\":{\"Path\":\"example.com/db\",\"Version\":\"v2.0.0\"}}\n"
            + "{\"Path\":\"example.com/dep\",\"Version\":\"v0.1.0\",\"Indirect\":true,\"Update\":{\"Path\":\"example.com/dep\",\"Version\":\"v0.1.1\"}}\n", "", false);
        var project = hub.App.Registry.Add(dir);
        hub.App.Registry.Update(project.Id, e => e.Audit.AutoUpdate = autoUpdate);
        project = hub.App.Registry.Get(project.Id);

        var report = await hub.App.Audits.AuditAsync(project, new AuditOptions(RegisterBacklog: false, ApplyAutoFix: false), CancellationToken.None);

        var minor = Assert.Single(report.Findings, f => f.Rule == "dep-minor-go");
        Assert.Equal(expectedFix, minor.Fix);
        Assert.Equal(expectedFix is null ? FindingClass.Backlog : FindingClass.AutoFix, minor.Class);
        Assert.DoesNotContain("example.com/dep", minor.Evidence, StringComparison.Ordinal);
        Assert.Contains(report.Findings, f => f.Rule == "dep-major" && f.Title.StartsWith("example.com/db", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Incremental_audit_reuses_evidence_and_deep_rescans_everything()
    {
        var (hub, project) = await NodeProjectAsync();
        await using var _ = hub;
        var first = await hub.App.Audits.AuditAsync(project, new AuditOptions(RegisterBacklog: false, ApplyAutoFix: false), CancellationToken.None);
        var calls = hub.Runner.Calls.Count(c => c.StartsWith("npm outdated", StringComparison.Ordinal));
        var second = await hub.App.Audits.AuditAsync(project, new AuditOptions(RegisterBacklog: false, ApplyAutoFix: false), CancellationToken.None);
        Assert.Equal(0, second.ChangedFiles);
        Assert.Equal(calls, hub.Runner.Calls.Count(c => c.StartsWith("npm outdated", StringComparison.Ordinal)));
        Assert.Contains(second.Findings, f => f.Rule == "secret-in-file");
        Assert.Contains(second.Findings, f => f.Rule == "dep-vuln");
        Assert.Contains("reused", second.Notes[AuditCategory.Dependencies], StringComparison.Ordinal);

        File.WriteAllText(Path.Combine(project.Directory!, "src", "config.ts"), "export const key = process.env.KEY;\n");
        var third = await hub.App.Audits.AuditAsync(project, new AuditOptions(RegisterBacklog: false, ApplyAutoFix: false), CancellationToken.None);
        Assert.Equal(1, third.ChangedFiles);
        Assert.DoesNotContain(third.Findings, f => f.Rule == "secret-in-file");

        var deep = await hub.App.Audits.AuditAsync(project, new AuditOptions("deep", RegisterBacklog: false, ApplyAutoFix: false), CancellationToken.None);
        Assert.True(deep.ScannedFiles >= 5);
        Assert.True(hub.Runner.Calls.Count(c => c.StartsWith("npm outdated", StringComparison.Ordinal)) > calls);
        Assert.Equal(first.Findings.Count - 1, deep.Findings.Count);
    }

    [Fact]
    public async Task Audit_never_modifies_uncommitted_work_and_autofix_runs_in_isolated_worktree()
    {
        var (hub, project) = await NodeProjectAsync();
        await using var _ = hub;
        await hub.ReleaseAndPromoteAsync();
        var dir = project.Directory!;
        await Git(hub, dir, "init", "-q");
        await Git(hub, dir, "-c", "user.email=t@t", "-c", "user.name=t", "add", ".");
        await Git(hub, dir, "-c", "user.email=t@t", "-c", "user.name=t", "commit", "-q", "-m", "base");
        File.AppendAllText(Path.Combine(dir, "src", "app.ts"), "// owner's uncommitted work\n");
        hub.App.Registry.Update(project.Id, e =>
        {
            e.Audit.AutoFix = "worktree";
            e.Audit.AutoUpdate = "patch";
            e.Settings.Commands.Test = "exit 0";
        });
        project = hub.App.Registry.Get(project.Id);
        hub.Runner.Scripted["cmd.exe /d /s /c npm install"] = new ProcessResult(0, "", "", false);
        var before = Snapshot(dir);

        var report = await hub.App.Audits.AuditAsync(project, new AuditOptions(RegisterBacklog: false, ApplyAutoFix: true), CancellationToken.None);

        var after = Snapshot(dir);
        Assert.Equal(before.Keys.Order(), after.Keys.Where(k => !k.StartsWith(".claude", StringComparison.Ordinal) && k != "CLAUDE.md" && k != "PENDING.md" && k != ".gitignore").Order());
        foreach (var (file, hash) in before)
        {
            Assert.Equal(hash, after[file]);
        }
        Assert.Contains("owner's uncommitted work", File.ReadAllText(Path.Combine(dir, "src", "app.ts")));
        Assert.Contains(report.AutoFixed, a => a.Contains("framework synced", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Autofix_applies_in_worktree_only_after_tests_pass_and_never_merges()
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.Temp.Sub("projects", "lib");
        File.WriteAllText(Path.Combine(dir, "README.md"), "# lib \n");
        await Git(hub, dir, "init", "-q");
        await Git(hub, dir, "-c", "user.email=t@t", "-c", "user.name=t", "add", ".");
        await Git(hub, dir, "-c", "user.email=t@t", "-c", "user.name=t", "commit", "-q", "-m", "base");
        var project = hub.App.Registry.Add(dir);
        hub.App.Registry.Update(project.Id, e =>
        {
            e.Audit.AutoFix = "worktree-commit";
            e.Settings.Commands.Test = "exit 0";
        });
        project = hub.App.Registry.Get(project.Id);
        var ok = await hub.App.Fixer.RunAsync(project, "doc", ["echo fixed>> README.md"], CancellationToken.None);
        Assert.True(ok.Applied, ok.Summary + string.Join("|", ok.Log));
        Assert.Equal("# lib \n", File.ReadAllText(Path.Combine(dir, "README.md")));
        Assert.Contains("fixed", File.ReadAllText(Path.Combine(ok.Worktree!, "README.md")));
        var branch = await hub.Runner.RunAsync("git", ["-C", dir, "rev-parse", "--abbrev-ref", "HEAD"], dir, TimeSpan.FromSeconds(20), CancellationToken.None);
        Assert.NotEqual(ok.Branch, branch.StdOut.Trim());

        hub.App.Registry.Update(project.Id, e => e.Settings.Commands.Test = "exit 1");
        var failing = await hub.App.Fixer.RunAsync(hub.App.Registry.Get(project.Id), "doc2", ["echo x>> README.md"], CancellationToken.None);
        Assert.False(failing.Applied);
        Assert.False(Directory.Exists(failing.Worktree), "worktree of a failed fix is discarded");
    }

    [Fact]
    public async Task Performance_regression_needs_history_and_reports_evidence()
    {
        await using var hub = await TestHub.CreateAsync();
        var project = hub.App.Registry.Add(hub.GoProject("svc"));
        var start = DateTimeOffset.Now.AddHours(-10);
        foreach (var (v, i) in new[] { 100.0, 104, 98, 101, 99 }.Select((v, i) => (v, i)))
        {
            await hub.App.Store.AddPerfAsync(new PerfSample(project.Id, "p95-ms", v, "ms", start.AddHours(i), "bench"), CancellationToken.None);
        }
        Assert.Null(PerfRegression.Check(await hub.App.Store.GetPerfAsync(project.Id, "p95-ms", 20, CancellationToken.None)));
        await hub.App.Store.AddPerfAsync(new PerfSample(project.Id, "p95-ms", 150, "ms", start.AddHours(6), "bench"), CancellationToken.None);
        var report = await hub.App.Audits.AuditAsync(project, new AuditOptions(Only: [AuditCategory.Performance], RegisterBacklog: false), CancellationToken.None);
        var finding = Assert.Single(report.Findings);
        Assert.Contains("150 ms", finding.Evidence);
        Assert.Contains("median 100 ms", finding.Evidence);
    }

    [Fact]
    public async Task Missing_run_cmd_becomes_backlog_and_disappears_once_created()
    {
        await using var hub = await TestHub.CreateAsync();
        var project = hub.App.Registry.Add(hub.GoProject("svc"));
        var options = new AuditOptions(Only: [AuditCategory.Documentation], RegisterBacklog: false, ApplyAutoFix: false);
        var missing = Assert.Single((await hub.App.Audits.AuditAsync(project, options, CancellationToken.None)).Findings, f => f.Rule == "run-cmd-missing");
        Assert.Equal(FindingClass.Backlog, missing.Class);
        Assert.Equal("run.cmd", missing.Local);
        File.WriteAllText(Path.Combine(project.Directory!, "run.cmd"), "@echo off\r\ngo run .\r\n");
        Assert.DoesNotContain((await hub.App.Audits.AuditAsync(project, options, CancellationToken.None)).Findings, f => f.Rule == "run-cmd-missing");
    }

    [Fact]
    public async Task Imported_agent_findings_require_evidence()
    {
        await using var hub = await TestHub.CreateAsync();
        var project = hub.App.Registry.Add(hub.GoProject("svc"));
        var bad = hub.Temp.File("bad.json", "[{\"category\":\"UiUx\",\"title\":\"Hidden button\"}]");
        await Assert.ThrowsAsync<InvalidOperationException>(() => hub.App.Audits.ImportFindingsAsync(project, bad, CancellationToken.None));
        var good = hub.Temp.File("good.json", "[{\"category\":\"UiUx\",\"title\":\"Hidden button no mobile\",\"priority\":\"P2\",\"local\":\"/checkout\",\"evidence\":\"screenshot checkout-360.png\"}]");
        Assert.Equal(1, await hub.App.Audits.ImportFindingsAsync(project, good, CancellationToken.None));
        Assert.Contains("Hidden button no mobile", File.ReadAllText(PendingService.FileFor(project)));
    }

    private static Task<ProcessResult> Git(TestHub hub, string dir, params string[] args) =>
        hub.Runner.RunAsync("git", ["-C", dir, .. args], dir, TimeSpan.FromSeconds(30), CancellationToken.None);
}
