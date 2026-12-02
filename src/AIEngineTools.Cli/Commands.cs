using System.Globalization;
using System.Text.Json;
using AIEngineTools.Application;
using AIEngineTools.Application.Audit;
using AIEngineTools.Application.Framework;
using AIEngineTools.Application.Sync;
using AIEngineTools.Contracts;
using AIEngineTools.Core.Audit;
using AIEngineTools.Core.Framework;
using AIEngineTools.Core.Pending;
using AIEngineTools.Core.Text;
using AIEngineTools.Infrastructure;

namespace AIEngineTools.Cli;

public sealed class UsageException(string message) : Exception(message);

internal static class TextFallback
{
    public static string Or(this string text, string fallback) => text.Length == 0 ? fallback : text;
}

internal sealed class Args
{
    private readonly Dictionary<string, string?> options = new(StringComparer.Ordinal);

    public Args(IEnumerable<string> raw)
    {
        var list = raw.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            var a = list[i];
            if (a.StartsWith("--", StringComparison.Ordinal))
            {
                var eq = a.IndexOf('=', StringComparison.Ordinal);
                if (eq > 0)
                {
                    options[a[2..eq]] = a[(eq + 1)..];
                }
                else if (i + 1 < list.Count && !list[i + 1].StartsWith("--", StringComparison.Ordinal) && !Flags.Contains(a[2..]))
                {
                    options[a[2..]] = list[++i];
                }
                else
                {
                    options[a[2..]] = null;
                }
            }
            else
            {
                Positional.Add(a);
            }
        }
    }

    private static readonly HashSet<string> Flags = ["all", "dry-run", "status", "force", "auto", "quiet", "json", "deep", "no-fix", "no-backlog", "pull", "global", "user",
        "auto-mode", "disable-bypass", "with-mcp", "include-resolved", "ingest", "weekly", "security", "performance", "ux", "dependencies", "ai", "exit"];

    public List<string> Positional { get; } = [];

    public bool Has(string name) => options.ContainsKey(name);

    public string? Get(string name) => options.TryGetValue(name, out var v) ? v : null;

    public string Require(string name) => Get(name) is { Length: > 0 } v ? v : throw new UsageException($"missing --{name}");

    public string At(int index, string what) => index < Positional.Count ? Positional[index] : throw new UsageException($"missing {what}");
}

public static class Commands
{
    private const string Help = """
        aet — AI Engine Tools

          status | doctor | validate | context [--profile p]
          bootstrap [--channel stable|preview|development] [--auto-mode] [--disable-bypass] [--dry-run] | bootstrap rollback [id] | bootstrap remove
          project add <folder> [--id x --profile a,b --confidentiality personal|commercial|professional --root NAME --channel c]
          project list | remove <id> | enable <id> | disable <id> | redetect <id> | discover <root...> | root <NAME> <folder>
          project set <id> <key> <value>   (sync.channel, sync.auto, audit.autoFix, audit.autoUpdate, audit.timeoutMinutes, mcp, permissions.deny, permissions.ask (separate with ;), commands.test, commands.build, pendingFile)
          init [folder]                       registers and syncs the project
          sync [--project id | --path folder] [--dry-run] [--status] [--force] [--auto] [--session id] [--quiet]
          update [--pull] | release | promote <version> [--channel stable] | releases
          plugins [--dry-run]                updates the Claude Code plugins (user and each project) to the marketplace version
          rollback --project id [--backup id] | --global [--channel stable] [--to v]
          skill list|validate|show <name> | agent list | rule list | hook list | mcp list
          audit [--project id | --all] [--deep] [--security --performance --ux --dependencies --ai] [--no-fix] [--no-backlog]
          audit import --project id --file findings.json | audit runs [--project id]
          health [--project id] | report | pending [--project id] [--priority P1]
          pending add --project id --title t --priority P2 --local l --problem p [--category --impact --evidence --solution --origin]
          pending resolve --project id <PEND-NNN> --evidence e
          learn add --project id --title t --scope s --body b --evidence e | learn list | learn review <id> | learn promote <id> [--target ref] | learn reject <id> --reason r
          usage [--ingest] [--days 30] | efficiency [--days 14|--since yyyy-mm-dd] [--path a,b] [--save] | efficiency list|compare | perf record --project id --metric m --value v [--unit ms] | memory | authorizations
          audit compare --project id [--runs A,B] | audit retry <run-id>
          scheduler status | tick | pause | resume | worker status | worker run <kind> [--project id] | worker cancel <job-id>
          maintenance (retention + backup now) | backup [--to file.db] | backups | restore <file.db>   (worker stopped)
          mcp run <id> [--env VAR] -- <command> [args]   starts a stdio MCP with the DPAPI credential "mcp:<id>" in the child process only
          mcp headers <id> [--header Authorization --scheme Bearer]   prints headers for an http MCP headersHelper
          mcp test <id> [--timeout 90]   real handshake (initialize + tools/list), then stops the server
          final-check (reads stdin)
        Structured output: --json. Exit codes: 0 ok, 1 failure/critical finding, 2 invalid usage.
        """;

    public static async Task<int> RunAsync(string[] argv, TextWriter o, TextWriter e, TextReader input, CancellationToken ct, HubApp? injected = null)
    {
        // "aet bootstrap --help" must not bootstrap; what follows "--" belongs to the command `mcp run` starts.
        if (argv.Length == 0 || argv[0] is "help" || argv.TakeWhile(x => x != "--").Any(x => x is "--help" or "-h"))
        {
            await o.WriteLineAsync(Help).ConfigureAwait(false);
            return 0;
        }
        var a = new Args(argv.Skip(1));
        var json = a.Has("json");
        try
        {
            if (argv[0] == "final-check")
            {
                var check = FinalResponse.Check(await input.ReadToEndAsync(ct).ConfigureAwait(false));
                await Write(o, json, check, check.Ok ? "format OK" : "format check failed:\n- " + string.Join("\n- ", check.Problems)).ConfigureAwait(false);
                return check.Ok ? 0 : 1;
            }
            var hub = injected ?? await HubFactory.CreateAsync(ct: ct).ConfigureAwait(false);
            if (argv[0] == "mcp" && argv.Length > 1 && argv[1] is "run" or "headers")
            {
                return await McpCredentialAsync(hub, argv, o, e, ct).ConfigureAwait(false);
            }
            if (argv[0] == "mcp" && argv.Length > 2 && argv[1] == "test")
            {
                var info = hub.Catalog.Mcp().FirstOrDefault(m => m.Id == argv[2]) ?? throw new UsageException($"MCP not in the catalog: {argv[2]}");
                var probe = await McpProbe.ProbeCatalogAsync(info, hub.Paths.Framework, TimeSpan.FromSeconds(int.TryParse(a.Get("timeout"), out var s) ? s : 90), ct).ConfigureAwait(false);
                await Write(o, json, probe, $"{(probe.Ok ? "ok" : "failed")}: {probe.Detail}{(probe.ServerName is null ? "" : $" — {probe.ServerName} {probe.ServerVersion}")} ({probe.ElapsedMs} ms)").ConfigureAwait(false);
                return probe.Ok ? 0 : 1;
            }
            return argv[0] switch
            {
                "maintenance" => await MaintenanceAsync(hub, o, json, ct).ConfigureAwait(false),
                "backup" => await Write(o, json, new { path = await hub.Maintenance.BackupAsync(a.Get("to"), ct).ConfigureAwait(false) }, "backup written").ConfigureAwait(false),
                "backups" => await Write(o, json, hub.Maintenance.ListBackups().Select(f => new { f.FullName, f.Length, f.LastWriteTime }).ToList(),
                    string.Join('\n', hub.Maintenance.ListBackups().Select(f => $"{f.LastWriteTime:yyyy-MM-dd HH:mm}  {f.Length / 1024,8} KB  {f.FullName}"))).ConfigureAwait(false),
                "restore" => await RestoreAsync(hub, a, o, json, ct).ConfigureAwait(false),
                "status" => await StatusAsync(hub, o, json, ct).ConfigureAwait(false),
                "doctor" => await DoctorAsync(hub, o, json, ct).ConfigureAwait(false),
                "validate" => await ValidateAsync(hub, o, json).ConfigureAwait(false),
                "context" => await ContextAsync(hub, a, o, json).ConfigureAwait(false),
                "bootstrap" => await BootstrapAsync(hub, a, o, json).ConfigureAwait(false),
                "project" => await ProjectAsync(hub, a, o, json, ct).ConfigureAwait(false),
                "init" => await InitAsync(hub, a, o, json, ct).ConfigureAwait(false),
                "sync" => await SyncAsync(hub, a, o, json, ct).ConfigureAwait(false),
                "update" => await UpdateAsync(hub, a, o, json, ct).ConfigureAwait(false),
                "release" => await ReleaseAsync(hub, o, json, ct).ConfigureAwait(false),
                "promote" => await PromoteAsync(hub, a, o, json, ct).ConfigureAwait(false),
                "plugins" => await PluginsAsync(hub, a, o, json, ct).ConfigureAwait(false),
                "releases" => await Write(o, json, hub.Releases.ListReleases().Select(ReleaseService.Describe).ToList(),
                    string.Join('\n', hub.Releases.ListReleases().Select(r => $"{r.Version}  {r.CreatedAt:yyyy-MM-dd HH:mm}  +{r.Added.Count} ~{r.Changed.Count} -{r.Removed.Count}"))
                    + $"\nstable={hub.Releases.LoadChannels().Stable ?? "-"} preview={hub.Releases.LoadChannels().Preview ?? "-"}").ConfigureAwait(false),
                "rollback" => await RollbackAsync(hub, a, o, json).ConfigureAwait(false),
                "skill" or "agent" or "rule" or "hook" or "mcp" => await CatalogAsync(hub, argv[0], a, o, json).ConfigureAwait(false),
                "audit" => await AuditAsync(hub, a, o, json, ct).ConfigureAwait(false),
                "health" => await HealthAsync(hub, a, o, json, ct).ConfigureAwait(false),
                "report" => await Write(o, json, new { path = await hub.WriteDashboardAsync(ct).ConfigureAwait(false) },
                    "report: " + Path.Combine(hub.Paths.Reports, "dashboard.md") + " (+ dashboard.html)").ConfigureAwait(false),
                "pending" => await PendingAsync(hub, a, o, json).ConfigureAwait(false),
                "learn" => await LearnAsync(hub, a, o, json, ct).ConfigureAwait(false),
                "usage" => await UsageAsync(hub, a, o, json, ct).ConfigureAwait(false),
                "efficiency" => await EfficiencyAsync(hub, a, o, json, ct).ConfigureAwait(false),
                "perf" => await PerfAsync(hub, a, o, json, ct).ConfigureAwait(false),
                "memory" => await Write(o, json, hub.Memory.List(), string.Join('\n', hub.Memory.List().Select(m => $"{m.Scope,-40} {m.Name,-40} {m.Tokens,6} tok{(m.Expired ? "  REVIEW" : "")}{(m.Warnings.Count > 0 ? "  ⚠ " + string.Join(", ", m.Warnings) : "")}"))).ConfigureAwait(false),
                "authorizations" => await Write(o, json, hub.Authorizations.List(), hub.Authorizations.List() is { Count: > 0 } list
                    ? string.Join('\n', list.Select(x => $"{x.Id}  {x.Status,-36} {x.Summary}")) + "\nApprove only in the Claude Code session that asked (reply APPROVE there)."
                    : "no approval recorded by the guard").ConfigureAwait(false),
                "scheduler" => await SchedulerAsync(hub, a, o, json, ct).ConfigureAwait(false),
                "worker" => await WorkerAsync(hub, a, o, json, ct).ConfigureAwait(false),
                _ => throw new UsageException($"unknown command: {argv[0]} (see `aet help`)"),
            };
        }
        catch (UsageException ex)
        {
            await e.WriteLineAsync("usage: " + ex.Message).ConfigureAwait(false);
            return 2;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException or FormatException or UnauthorizedAccessException or TimeoutException)
        {
            await e.WriteLineAsync("error: " + ex.Message).ConfigureAwait(false);
            return 1;
        }
    }

    private static async Task<int> Write(TextWriter o, bool json, object data, string text)
    {
        await o.WriteLineAsync(json ? JsonSerializer.Serialize(data, Json.Options) : text).ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> StatusAsync(HubApp hub, TextWriter o, bool json, CancellationToken ct)
    {
        var rows = await hub.Sync.StatusAsync(ct).ConfigureAwait(false);
        var pending = hub.Pending.Index();
        var channels = hub.Releases.LoadChannels();
        var worker = await WorkerPipe.SendAsync(new IpcRequest(IpcCommand.Status), TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
        var lines = new List<string>
        {
            $"AI Engine Tools {hub.Paths.Version} | stable {channels.Stable ?? "-"} | preview {channels.Preview ?? "-"} | worker {(worker?.Status is { } w ? $"active (pid {w.ProcessId}, {w.Queued} queued)" : "stopped")}",
            $"{Plural.Count(rows.Count, "project")}: {rows.Count(r => r.InSync)} in sync, {rows.Count(r => !r.InSync && !r.Missing)} outdated, {rows.Count(r => r.Missing)} missing",
            $"open pending items: {pending.Count} (P1 {pending.Count(p => p.Item.Priority == "P1")}, P2 {pending.Count(p => p.Item.Priority == "P2")}, no priority {pending.Count(p => p.Item.Priority == PendingDocument.NoPriority)})",
        };
        lines.AddRange(rows.Select(r => $"  {r.ProjectId,-24} {r.Channel,-11} {r.Installed ?? "-",-8} → {r.Target ?? "-",-8} {r.Summary}{(r.Drift > 0 ? $" (drift {r.Drift})" : "")}"));
        return await Write(o, json, new { version = hub.Paths.Version, channels, worker = worker?.Status, projects = rows, pending = pending.Count }, string.Join('\n', lines)).ConfigureAwait(false);
    }

    private static async Task<int> DoctorAsync(HubApp hub, TextWriter o, bool json, CancellationToken ct)
    {
        var checks = (await hub.Doctor.RunAsync(ct).ConfigureAwait(false)).ToList();
        var worker = await WorkerPipe.SendAsync(new IpcRequest(IpcCommand.Ping), TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
        checks.Add(new DoctorCheck("worker", worker?.Ok == true ? "OK" : "WARN", worker?.Ok == true ? "responding on the pipe"
            : WorkerPipe.Exists ? "running, but not responding to this process (old version or different elevation level); close and reopen the app"
            : "stopped (start it from the app or `AIEngineTools.Worker`)"));
        var (toastStatus, toastDetail) = WindowsNotifier.Diagnose();
        checks.Add(new DoctorCheck("notifications", hub.Settings.Notifications ? toastStatus : "OK", hub.Settings.Notifications ? toastDetail : "off in Settings"));
        await Write(o, json, checks, string.Join('\n', checks.Select(c => $"{c.Status,-5} {c.Area,-24} {c.Detail}"))).ConfigureAwait(false);
        return checks.Any(c => c.Failed) ? 1 : 0;
    }

    private static async Task<int> ValidateAsync(HubApp hub, TextWriter o, bool json)
    {
        var framework = FrameworkValidator.Validate(hub.Paths.Framework, hub.Paths.Version);
        var schema = Path.Combine(hub.Paths.Repository, "registry", "schema.json");
        var report = File.Exists(schema) && File.Exists(hub.Paths.Catalog)
            ? new ValidationReport([.. framework.Issues, .. Application.Registry.RegistrySchema.Validate(hub.Paths.Catalog, schema)])
            : framework;
        await Write(o, json, report, string.Join('\n', report.Issues.Select(i => $"{i.Severity}: {i.Path}: {i.Message}").Append($"{Plural.Count(report.Errors, "error")}, {Plural.Count(report.Warnings, "warning")}"))).ConfigureAwait(false);
        return report.Ok ? 0 : 1;
    }

    private static Task<int> ContextAsync(HubApp hub, Args a, TextWriter o, bool json)
    {
        var catalog = hub.Catalog;
        var profiles = a.Get("profile") is { } p ? p.Split(',') : catalog.Profiles().Keys.Order(StringComparer.Ordinal).ToArray();
        var rows = profiles.Select(name =>
        {
            var resolved = ProfileResolver.Resolve([name], catalog.Profiles());
            return (Profile: name, Estimate: catalog.EstimateContext(resolved.Plugins));
        }).ToList();
        var all = catalog.EstimateContext(catalog.Plugins().Select(x => x.Name));
        var text = "estimate (chars/3.6) of own initial context, without the system prompt:\n"
            + string.Join('\n', rows.Select(r => $"  {r.Profile,-20} core {r.Estimate.CoreTokens,5} + listing {r.Estimate.ListingTokens,5} + hook {r.Estimate.SessionHookTokens} = {r.Estimate.Total,5} tok ({r.Estimate.ModelInvocableSkills}/{r.Estimate.Skills} automatic skills, {r.Estimate.Agents} agents)"))
            + $"\n  {"(whole catalog)",-20} = {all.Total,5} tok — skill bodies, references and path rules load only when used";
        return Write(o, json, new { profiles = rows.Select(r => new { r.Profile, r.Estimate }), catalog = all }, text);
    }

    private static async Task<int> BootstrapAsync(HubApp hub, Args a, TextWriter o, bool json)
    {
        var sub = a.Positional.FirstOrDefault();
        if (sub == "rollback")
        {
            var done = hub.Bootstrapper.Rollback(a.Positional.ElementAtOrDefault(1));
            return await Write(o, json, done, string.Join('\n', done.DefaultIfEmpty("nothing to restore"))).ConfigureAwait(false);
        }
        if (sub == "remove")
        {
            var done = hub.Bootstrapper.Uninstall();
            return await Write(o, json, done, done.Count == 0 ? "nothing to remove" : "removed from: " + string.Join(", ", done)).ConfigureAwait(false);
        }
        var aet = Environment.ProcessPath is { } exe && Path.GetFileNameWithoutExtension(exe).Equals("aet", StringComparison.OrdinalIgnoreCase) ? exe : null;
        var result = hub.Bootstrapper.Apply(new BootstrapOptions(a.Get("channel") ?? hub.Settings.DefaultChannel, a.Has("auto-mode"), a.Has("disable-bypass"), a.Has("dry-run"), aet));
        var text = (result.DryRun ? "dry run — would change:\n" : result.Changed.Count == 0 ? "already applied (idempotent)\n" : $"applied (backup {result.BackupId}):\n")
            + string.Join('\n', result.Changed.Select(c => "  " + c)) + string.Join("", result.Notes.Select(n => "\naviso: " + n));
        return await Write(o, json, result, text.TrimEnd()).ConfigureAwait(false);
    }

    private static async Task<int> ProjectAsync(HubApp hub, Args a, TextWriter o, bool json, CancellationToken ct)
    {
        var sub = a.At(0, "subcomando (add|list|remove|enable|disable|redetect|discover|root|set)");
        switch (sub)
        {
            case "add":
            {
                var project = hub.Registry.Add(a.At(1, "folder"), a.Get("id"), a.Get("profile"), a.Get("confidentiality") ?? "personal", a.Get("root"), a.Get("channel"));
                await hub.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "registry", $"project registered ({string.Join(",", project.Entry.Profiles)})", project.Id), ct).ConfigureAwait(false);
                return await Write(o, json, project.Entry, $"registered {project.Id} at {project.Entry.Path} (profiles: {string.Join(", ", project.Entry.Profiles)}{(project.Local ? "; local-only registry" : "")})").ConfigureAwait(false);
            }
            case "list":
            {
                var list = hub.Registry.List();
                var schedules = await hub.Scheduler.ViewAsync(ct).ConfigureAwait(false);
                DateTimeOffset? Next(Application.Registry.RegisteredProject p) => Application.Scheduling.Scheduler.NextAuditFor(p.Entry, schedules, hub.Settings.SchedulesPaused);
                return await Write(o, json, list.Select(p => new { p.Id, p.Entry, p.Directory, p.Local, p.ResolveError, NextAudit = Next(p) }),
                    string.Join('\n', list.Select(p => $"{p.Id,-24} {(p.Entry.Enabled ? "active" : "inactive"),-8} {p.Entry.Confidentiality,-12} {string.Join(",", p.Entry.Profiles),-36} next audit {Next(p)?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "-",-16} {p.Directory ?? p.ResolveError}")).Or("no registered projects")).ConfigureAwait(false);
            }
            case "remove":
                hub.Registry.Remove(a.At(1, "id"));
                return await Write(o, json, new { removed = a.Positional[1] }, $"removed from the registry: {a.Positional[1]} (project files untouched)").ConfigureAwait(false);
            case "enable":
            case "disable":
                hub.Registry.SetEnabled(a.At(1, "id"), sub == "enable");
                return await Write(o, json, new { id = a.Positional[1], enabled = sub == "enable" }, $"{a.Positional[1]}: {(sub == "enable" ? "enabled" : "disabled")}").ConfigureAwait(false);
            case "redetect":
            {
                var project = hub.Registry.Get(a.At(1, "id"));
                var stack = Application.Registry.ProjectRegistry.DetectStack(project.Directory ?? throw new InvalidOperationException(project.ResolveError));
                var suggested = Core.Stack.StackDetector.SelectProfiles(stack).Where(x => x != "minimal").ToList();
                return await Write(o, json, new { stack, suggested, current = project.Entry.Profiles }, $"stack: {stack.Summary}\nsuggested: {string.Join(", ", suggested)}\ncurrent: {string.Join(", ", project.Entry.Profiles)}").ConfigureAwait(false);
            }
            case "discover":
            {
                var roots = a.Positional.Skip(1).DefaultIfEmpty(null!).Where(r => r is not null).ToList();
                var found = hub.Registry.Discover(roots.Count > 0 ? roots : hub.Settings.DiscoveryRoots);
                return await Write(o, json, found, string.Join('\n', found.Select(f => $"{(f.Registered ? "registered" : f.Worktree ? "worktree" : "new"),-10} {f.Path,-60} {string.Join(",", f.SuggestedProfiles)}")).Or("no repositories found")).ConfigureAwait(false);
            }
            case "root":
                hub.Registry.SetRoot(a.At(1, "NAME"), a.At(2, "folder"));
                return await Write(o, json, hub.Registry.Roots(), $"root {a.Positional[1]} = {Path.GetFullPath(a.Positional[2])} (local, outside Git)").ConfigureAwait(false);
            case "set":
            {
                var id = a.At(1, "id");
                var key = a.At(2, "key");
                var value = a.At(3, "value");
                hub.Registry.Update(id, entry =>
                {
                    switch (key)
                    {
                        case "sync.channel" when ReleaseService.Channels.Contains(value): entry.Sync.Channel = value; break;
                        case "sync.auto": entry.Sync.Auto = bool.Parse(value); break;
                        case "sync.enabled": entry.Sync.Enabled = bool.Parse(value); break;
                        case "audit.enabled": entry.Audit.Enabled = bool.Parse(value); break;
                        case "audit.autoFix" when value is "off" or "worktree" or "worktree-commit": entry.Audit.AutoFix = value; break;
                        case "audit.autoUpdate" when value is "none" or "patch" or "minor": entry.Audit.AutoUpdate = value; break;
                        case "audit.timeoutMinutes" when int.TryParse(value, out var minutes) && minutes is >= 1 and <= 720: entry.Audit.TimeoutMinutes = minutes; break;
                        case "permissions.deny": entry.Settings.Permissions.Deny = [.. value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]; break;
                        case "permissions.ask": entry.Settings.Permissions.Ask = [.. value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]; break;
                        case "mcp": entry.Settings.Mcp =[.. value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(id => hub.Catalog.Mcp().Any(m => m.Id == id))]; break;
                        case "commands.test": entry.Settings.Commands.Test = value; break;
                        case "commands.build": entry.Settings.Commands.Build = value; break;
                        case "commands.lint": entry.Settings.Commands.Lint = value; break;
                        case "pendingFile": entry.Settings.PendingFile = value; break;
                        case "profiles": entry.Profiles = [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]; break;
                        case "exclude": entry.Exclusions.Add(new Application.Registry.Exclusion { Resource = value, Reason = a.Get("reason") ?? "no reason given" }); break;
                        default: throw new UsageException($"invalid key or value: {key}={value}");
                    }
                });
                return await Write(o, json, new { id, key, value }, $"{id}: {key} = {value}").ConfigureAwait(false);
            }
            default:
                throw new UsageException($"unknown subcommand: project {sub}");
        }
    }

    private static async Task<int> InitAsync(HubApp hub, Args a, TextWriter o, bool json, CancellationToken ct)
    {
        var dir = Path.GetFullPath(a.Positional.FirstOrDefault() ?? Environment.CurrentDirectory);
        var project = hub.Registry.FindByPath(dir) ?? hub.Registry.Add(dir, a.Get("id"), a.Get("profile"), a.Get("confidentiality") ?? "personal", a.Get("root"), a.Get("channel"));
        var result = await hub.Sync.SyncAsync(project.Id, null, a.Has("dry-run"), true, false, null, ct).ConfigureAwait(false);
        return await PrintSync(o, json, result).ConfigureAwait(false);
    }

    private static async Task<int> SyncAsync(HubApp hub, Args a, TextWriter o, bool json, CancellationToken ct)
    {
        if (a.Has("status"))
        {
            var rows = await hub.Sync.StatusAsync(ct).ConfigureAwait(false);
            return await Write(o, json, rows, string.Join('\n', rows.Select(r => $"{r.ProjectId,-24} {r.Channel,-11} {r.Installed ?? "-",-8} → {r.Target ?? "-",-8} {r.Summary} drift={r.Drift} last={r.LastSync?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "-"}"))).ConfigureAwait(false);
        }
        var result = await hub.Sync.SyncAsync(a.Get("project"), a.Get("path"), a.Has("dry-run"), a.Has("force"), a.Has("auto"), a.Get("session"), ct).ConfigureAwait(false);
        // The session-start hook runs `sync --auto --quiet` under a short timeout; plugin updates belong to explicit runs.
        if (!a.Has("dry-run") && !a.Has("auto") && !a.Has("quiet") && !json)
        {
            var code = await PrintSync(o, json, result).ConfigureAwait(false);
            foreach (var line in PluginCacheUpdater.Describe(await hub.Plugins.UpdateAsync(ct).ConfigureAwait(false)))
            {
                await o.WriteLineAsync(line).ConfigureAwait(false);
            }
            return code;
        }
        if (a.Has("quiet") && !json)
        {
            var updated = result.Where(r => r.Status == "updated").ToList();
            if (updated.Count > 0)
            {
                await o.WriteLineAsync($"ai-engine-tools: project synced to {updated[0].Version}; new skills/agents take effect next session").ConfigureAwait(false);
            }
            return result.Any(r => r.Status == "incompatible") ? 1 : 0;
        }
        return await PrintSync(o, json, result).ConfigureAwait(false);
    }

    private static async Task<int> PrintSync(TextWriter o, bool json, IReadOnlyList<SyncOutcome> result)
    {
        await Write(o, json, result, string.Join('\n', result.Select(r => $"{r.ProjectId,-24} {r.Status,-12} {r.Version ?? "",-8} {(r.Changed.Count > 0 ? string.Join(", ", r.Changed) : "")} {r.Reason}".TrimEnd())).Or("no registered projects")).ConfigureAwait(false);
        return result.Any(r => r.Status is "incompatible") ? 1 : 0;
    }

    private static async Task<int> UpdateAsync(HubApp hub, Args a, TextWriter o, bool json, CancellationToken ct)
    {
        var lines = new List<string>();
        if (a.Has("pull"))
        {
            var pull = await hub.Runner.RunAsync("git", ["-C", hub.Paths.Repository, "pull", "--ff-only"], hub.Paths.Repository, TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);
            lines.Add(pull.Ok ? "git pull --ff-only: ok" : "git pull failed: " + pull.StdErr.Trim());
        }
        var stable = hub.Releases.LoadChannels().Stable;
        if (stable is null || SemVer.Parse(hub.Paths.Version) > SemVer.Parse(stable))
        {
            lines.Add($"VERSION {hub.Paths.Version} has no stable release (stable={stable ?? "-"}): run `aet release` e `aet promote {hub.Paths.Version}`");
        }
        var result = await hub.Sync.SyncAsync(null, null, false, false, true, null, ct).ConfigureAwait(false);
        lines.AddRange(result.Select(r => $"{r.ProjectId}: {r.Status} {r.Reason}".TrimEnd()));
        return await Write(o, json, new { lines, result }, string.Join('\n', lines)).ConfigureAwait(false);
    }

    private static async Task<int> ReleaseAsync(HubApp hub, TextWriter o, bool json, CancellationToken ct)
    {
        var result = await hub.Releases.CreateAsync(ReleaseService.HookTests(hub.Runner), ct).ConfigureAwait(false);
        if (result.Ok)
        {
            await hub.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "release", string.Join("; ", result.Messages)), ct).ConfigureAwait(false);
        }
        await Write(o, json, result, (result.Ok ? "" : "release rejected:\n") + string.Join('\n', result.Messages.Concat(result.Manifest?.Evidence ?? []))).ConfigureAwait(false);
        return result.Ok ? 0 : 1;
    }

    private static async Task<int> PromoteAsync(HubApp hub, Args a, TextWriter o, bool json, CancellationToken ct)
    {
        var result = hub.Releases.Promote(a.At(0, "version"), a.Get("channel") ?? "stable");
        var lines = result.Messages.ToList();
        PluginCacheResult? plugins = null;
        if (result.Ok)
        {
            await hub.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "release", result.Messages[0]), ct).ConfigureAwait(false);
            plugins = await hub.Plugins.UpdateAsync(ct).ConfigureAwait(false);
            lines.AddRange(PluginCacheUpdater.Describe(plugins));
        }
        await Write(o, json, new { result, plugins }, string.Join('\n', lines)).ConfigureAwait(false);
        return result.Ok && (plugins is null || plugins.Failed.Count == 0) ? 0 : 1;
    }

    private static async Task<int> PluginsAsync(HubApp hub, Args a, TextWriter o, bool json, CancellationToken ct)
    {
        if (a.Has("dry-run"))
        {
            var (outdated, missing, orphans) = hub.Plugins.Plan();
            var plan = new PluginCacheResult(outdated, [], orphans) { Installed = missing };
            return await Write(o, json, plan, string.Join('\n', PluginCacheUpdater.Describe(plan).Select(l => "(dry run) " + l)).Or("plugins up to date")).ConfigureAwait(false);
        }
        var result = await hub.Plugins.UpdateAsync(ct).ConfigureAwait(false);
        await Write(o, json, result, string.Join('\n', PluginCacheUpdater.Describe(result)).Or("plugins up to date")).ConfigureAwait(false);
        return result.Failed.Count == 0 ? 0 : 1;
    }

    private static async Task<int> RollbackAsync(HubApp hub, Args a, TextWriter o, bool json)
    {
        if (a.Has("global"))
        {
            var r = hub.Releases.Rollback(a.Get("channel") ?? "stable", a.Get("to"));
            if (r.Ok)
            {
                await hub.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "rollback", r.Messages[0], Level: "warning"), CancellationToken.None).ConfigureAwait(false);
                hub.Notices.Add("rollback", "Rollback global", r.Messages[0], "warning");
                hub.Notices.Flush();
            }
            await Write(o, json, r, string.Join('\n', r.Messages) + (r.Ok ? "\nrun `aet sync` (or wait for the schedule) to bring projects to the version" : "")).ConfigureAwait(false);
            return r.Ok ? 0 : 1;
        }
        var project = hub.Registry.Get(a.Require("project"));
        var done = ProjectInstaller.Rollback(project.Directory ?? throw new InvalidOperationException(project.ResolveError), a.Get("backup"));
        await hub.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "rollback", $"local rollback: {Plural.Count(done.Count, "file")}", project.Id, "warning"), CancellationToken.None).ConfigureAwait(false);
        return await Write(o, json, done, string.Join('\n', done)).ConfigureAwait(false);
    }

    private static async Task<int> CatalogAsync(HubApp hub, string kind, Args a, TextWriter o, bool json)
    {
        var catalog = hub.Catalog;
        var sub = a.Positional.FirstOrDefault() ?? "list";
        switch (kind, sub)
        {
            case ("skill", "list"):
                return await Write(o, json, catalog.Skills(), string.Join('\n', catalog.Skills().Select(s => $"{s.Plugin,-20} {s.Name,-28} {(s.ModelInvocable ? "auto" : "manual"),-6} {s.Tokens,5} tok  {s.ReferenceCount} ref"))).ConfigureAwait(false);
            case ("skill", "show"):
            {
                var name = a.At(1, "name");
                var skill = catalog.Skills().FirstOrDefault(s => s.Name == name) ?? throw new InvalidOperationException($"skill not found: {name}");
                return await Write(o, json, skill, File.ReadAllText(skill.Path)).ConfigureAwait(false);
            }
            case ("skill", "validate"):
            case ("agent", "validate"):
                return await ValidateAsync(hub, o, json).ConfigureAwait(false);
            case ("agent", "list"):
                return await Write(o, json, catalog.Agents(), string.Join('\n', catalog.Agents().Select(x => $"{x.Plugin,-20} {x.Name,-32} {x.Model,-7} {(x.ReadOnly ? "read" : "write"),-8} {x.Tokens,5} tok"))).ConfigureAwait(false);
            case ("rule", "list"):
                return await Write(o, json, catalog.Rules(), string.Join('\n', catalog.Rules().Select(r => $"{r.Name,-18} {r.Tokens,5} tok  paths: {string.Join(", ", r.Paths)}"))).ConfigureAwait(false);
            case ("hook", "list"):
                return await Write(o, json, catalog.Hooks(), string.Join('\n', catalog.Hooks().Select(h => $"{h.Event,-20} {(h.Critical ? "critical" : "regular"),-8} {h.TimeoutSeconds,3}s {h.Matcher ?? "*",-40} {h.Command}"))).ConfigureAwait(false);
            case ("mcp", "list"):
                return await Write(o, json, catalog.Mcp(), string.Join('\n', catalog.Mcp().Select(m => $"{m.Id,-20} {m.Status,-10} {m.Version,-14} {m.License,-14} {m.Transport,-6} risco {m.Risk,-6} {m.Purpose}"))).ConfigureAwait(false);
            case ("mcp", "validate"):
                return await ValidateAsync(hub, o, json).ConfigureAwait(false);
            default:
                throw new UsageException($"unknown subcommand: {kind} {sub}");
        }
    }

    private static async Task<int> AuditAsync(HubApp hub, Args a, TextWriter o, bool json, CancellationToken ct)
    {
        var sub = a.Positional.FirstOrDefault();
        if (sub == "import")
        {
            var count = await hub.Audits.ImportFindingsAsync(hub.Registry.Get(a.Require("project")), a.Require("file"), ct).ConfigureAwait(false);
            return await Write(o, json, new { imported = count }, $"{Plural.Count(count, "finding")} imported with evidence").ConfigureAwait(false);
        }
        if (sub == "compare")
        {
            var ids = a.Get("runs")?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).ToArray();
            if (ids is { Length: not 2 })
            {
                throw new UsageException("--runs A,B (dois ids)");
            }
            var cmp = await AuditComparison.CompareAsync(hub.Store, a.Get("project") ?? "", ids?[0], ids?[1], ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("needs two completed runs of the same project");
            return await Write(o, json, cmp, string.Join('\n', new[] { $"#{cmp.Older.Id} ({cmp.Older.StartedAt:yyyy-MM-dd HH:mm}) → #{cmp.Newer.Id} ({cmp.Newer.StartedAt:yyyy-MM-dd HH:mm}): +{cmp.Added.Count} new, -{cmp.Resolved.Count} resolved, {cmp.Kept.Count} kept" }
                .Concat(cmp.Added.Select(f => $"  + {f.Priority} {f.Title} [{f.Local}]"))
                .Concat(cmp.Resolved.Select(f => $"  - {f.Priority} {f.Title} [{f.Local}]")))).ConfigureAwait(false);
        }
        if (sub == "retry")
        {
            var run = await hub.Store.GetAuditRunAsync(long.Parse(a.At(1, "run id"), CultureInfo.InvariantCulture), ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("run not found");
            var request = new JobRequest(AuditComparison.RetryKindOf(run), run.ProjectId, $"retry of audit #{run.Id}");
            var sent = await WorkerPipe.SendAsync(new IpcRequest(IpcCommand.Enqueue, request), TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            var jobId = sent?.Ok == true ? sent.JobId : await hub.Store.EnqueueAsync(request, $"retry:{run.Id}:{DateTimeOffset.Now.Ticks}", null, ct).ConfigureAwait(false);
            return await Write(o, json, new { jobId, run = run.Id }, $"audit #{run.Id} ({run.Mode}) queued again as job #{jobId}{(sent?.Ok == true ? "" : " (worker stopped: runs when it starts)")}").ConfigureAwait(false);
        }
        if (sub == "runs")
        {
            var runs = await hub.Store.GetAuditRunsAsync(a.Get("project"), 30, ct).ConfigureAwait(false);
            return await Write(o, json, runs, string.Join('\n', runs.Select(r => $"#{r.Id,-5} {r.ProjectId,-24} {r.Mode,-12} {r.StartedAt:yyyy-MM-dd HH:mm} {r.Status,-10} {r.Summary}"))).ConfigureAwait(false);
        }
        var only = new List<AuditCategory>();
        if (a.Has("security")) only.Add(AuditCategory.Security);
        if (a.Has("performance")) only.Add(AuditCategory.Performance);
        if (a.Has("ux")) { only.Add(AuditCategory.UiUx); only.Add(AuditCategory.Accessibility); }
        if (a.Has("dependencies")) only.Add(AuditCategory.Dependencies);
        if (a.Has("ai")) only.Add(AuditCategory.Ai);
        var targets = a.Get("project") is { } id ? [hub.Registry.Get(id)] : hub.Registry.List().Where(p => p.Exists && p.Entry.Enabled && p.Entry.Audit.Enabled).ToList();
        var reports = new List<AuditReport>();
        var lines = new List<string>();
        foreach (var project in targets)
        {
            var report = await hub.Audits.AuditAsync(project, new AuditOptions(a.Has("deep") ? "deep" : "incremental", only.Count > 0 ? only : null, !a.Has("no-backlog"), !a.Has("no-fix")), ct).ConfigureAwait(false);
            reports.Add(report);
            lines.Add($"{project.Id}: {Plural.Count(report.Findings.Count, "finding")}, health {report.Health.Display}, {Plural.Count(report.ChangedFiles, "changed file")}, {report.Duration.TotalSeconds:0.0}s");
            lines.AddRange(report.Findings.OrderBy(f => f.Priority).Take(15).Select(f => $"  {f.Priority} {f.Class,-13} {f.Category,-14} {f.Title} [{f.Local}]"));
            lines.AddRange(report.Notes.Where(n => n.Key != AuditCategory.Documentation).Select(n => $"  · {n.Key}: {n.Value}"));
            lines.AddRange(report.AutoFixed.Select(x => "  auto-fix: " + x));
            lines.AddRange(report.Registered.Select(x => "  pending: " + x));
        }
        var summary = $"Audit\n- {Plural.Count(reports.Count, "project")} audited.\n- {Plural.Count(reports.Sum(r => r.AutoFixed.Count), "improvement")} applied.\n- {Plural.Count(reports.Sum(r => r.Registered.Count), "pending item")} registered/updated.\n- {(reports.Any(r => r.Findings.Any(f => f.Priority == "P1")) ? "P1 finding present" : "no critical blocker")}.";
        await Write(o, json, reports, string.Join('\n', lines.Append("").Append(summary))).ConfigureAwait(false);
        return reports.Any(r => r.Findings.Any(f => f.Priority == "P1")) ? 1 : 0;
    }

    private static async Task<int> HealthAsync(HubApp hub, Args a, TextWriter o, bool json, CancellationToken ct)
    {
        var projects = a.Get("project") is { } id ? [hub.Registry.Get(id)] : hub.Registry.List();
        var lines = new List<string>();
        var data = new List<object>();
        foreach (var p in projects)
        {
            var history = await hub.Store.GetHealthAsync(p.Id, 10, ct).ConfigureAwait(false);
            var latest = history.FirstOrDefault();
            var trend = history.Count > 1 && latest?.Score is { } s && history[1].Score is { } prev ? (s - prev) switch { > 0 => $"↑{s - prev}", < 0 => $"↓{prev - s}", _ => "=" } : "-";
            lines.Add($"{p.Id,-24} {(latest?.Score is { } sc ? sc.ToString(CultureInfo.InvariantCulture) : "NOT MEASURED"),-13} coverage {(latest is null ? "-" : latest.Coverage.ToString("P0", CultureInfo.InvariantCulture)),-5} trend {trend,-4} {latest?.At.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "never audited"}");
            data.Add(new { p.Id, history });
        }
        return await Write(o, json, data, string.Join('\n', lines)).ConfigureAwait(false);
    }

    private static async Task<int> PendingAsync(HubApp hub, Args a, TextWriter o, bool json)
    {
        var sub = a.Positional.FirstOrDefault();
        if (sub == "add")
        {
            var project = hub.Registry.Get(a.Require("project"));
            var change = hub.Pending.Add(project, new PendingEntry(a.Require("title"), a.Require("priority"), a.Require("local"), a.Require("problem"), a.Get("category"), a.Get("impact"),
                a.Get("evidence"), a.Get("solution"), a.Get("origin")));
            return await Write(o, json, change, $"{change.Id} {(change.Status == "created" ? "created" : "updated (duplicate)")}").ConfigureAwait(false);
        }
        if (sub == "resolve")
        {
            var project = hub.Registry.Get(a.Require("project"));
            var change = hub.Pending.Resolve(project, a.At(1, "PEND-NNN"), a.Require("evidence"));
            return await Write(o, json, change, $"{change.Id} resolved").ConfigureAwait(false);
        }
        var items = hub.Pending.Index(a.Has("include-resolved"))
            .Where(i => a.Get("project") is not { } p || i.ProjectId == p)
            .Where(i => a.Get("priority") is not { } pr || i.Item.Priority == pr)
            .OrderBy(i => i.Item.Priority).ThenBy(i => i.ProjectId, StringComparer.Ordinal).ToList();
        return await Write(o, json, items.Select(i => new { i.ProjectId, i.Item.Id, i.Item.Title, i.Item.Priority, i.Item.Category, i.Item.Fields, i.Item.Section }),
            string.Join('\n', items.Select(i => $"{i.Item.Priority} {i.ProjectId,-24} {i.Item.Id,-9} {i.Item.Title}")).Or("no open pending items")).ConfigureAwait(false);
    }

    private static async Task<int> LearnAsync(HubApp hub, Args a, TextWriter o, bool json, CancellationToken ct)
    {
        var sub = a.At(0, "subcomando (add|list|review|promote|reject)");
        switch (sub)
        {
            case "add":
            {
                var c = hub.Learning.Add(a.Require("project"), a.Require("title"), a.Get("scope") ?? "global", a.Require("body"), a.Get("evidence") ?? "");
                return await Write(o, json, c, $"candidate {c.Id} registered (local); review with `aet learn review {c.Id}`").ConfigureAwait(false);
            }
            case "list":
                return await Write(o, json, hub.Learning.List(), string.Join('\n', hub.Learning.List().Select(v => $"{v.Candidate.Id,-28} {v.State,-11} {v.Candidate.Scope,-10} {v.Candidate.Title}{(v.PromotedTo is null ? "" : " → " + v.PromotedTo)}")).Or("no lessons")).ConfigureAwait(false);
            case "review":
            {
                var report = hub.Learning.Review(a.At(1, "id"));
                await Write(o, json, report, report.Passed ? "sanitization OK: can be promoted" : "failed:\n- " + string.Join("\n- ", report.Problems)).ConfigureAwait(false);
                return report.Passed ? 0 : 1;
            }
            case "promote":
            {
                var target = await hub.Learning.PromoteAsync(a.At(1, "id"), a.Get("target"), ct).ConfigureAwait(false);
                return await Write(o, json, new { target }, $"promoted to {target}; publish with `aet release`").ConfigureAwait(false);
            }
            case "reject":
                hub.Learning.Reject(a.At(1, "id"), a.Require("reason"));
                return await Write(o, json, new { rejected = a.Positional[1] }, "rejected").ConfigureAwait(false);
            default:
                throw new UsageException($"unknown subcommand: learn {sub}");
        }
    }

    private static async Task<int> UsageAsync(HubApp hub, Args a, TextWriter o, bool json, CancellationToken ct)
    {
        if (a.Has("ingest"))
        {
            var r = await hub.Usage.IngestAsync(ct).ConfigureAwait(false);
            await o.WriteLineAsync($"ingest: {Plural.Count(r.Files, "new log")}, {Plural.Count(r.Messages, "message")} with usage, {Plural.Count(r.Skipped, "unreadable line")}").ConfigureAwait(false);
        }
        var days = int.TryParse(a.Get("days"), CultureInfo.InvariantCulture, out var d) ? d : 30;
        var s = await hub.Usage.SummaryAsync(DateTimeOffset.Now.AddDays(-days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), hub.Settings, ct).ConfigureAwait(false);
        var text = $"{days} days (measured from local Claude Code logs): input {s.Input:N0}, output {s.Output:N0}, cache read {s.CacheRead:N0}, cache write {s.CacheWrite:N0}, {s.Messages} msgs, {s.Sessions} sessions\n"
            + $"cost: {(s.TheoreticalCostUsd is { } c ? c.ToString("0.00", CultureInfo.InvariantCulture) + " USD" : "NOT MEASURED")} — {s.CostBasis}\n"
            + string.Join('\n', s.ByProject.Take(10).Select(g => $"  {g.Key,-24} in {g.Input,12:N0} out {g.Output,10:N0} cache {g.CacheRead,14:N0} sessions {g.Sessions}"))
            + "\n" + string.Join('\n', s.ByModel.Select(g => $"  {g.Key,-28} in {g.Input,12:N0} out {g.Output,10:N0}"));
        return await Write(o, json, s, text).ConfigureAwait(false);
    }

    private static async Task<int> EfficiencyAsync(HubApp hub, Args a, TextWriter o, bool json, CancellationToken ct)
    {
        var eff = hub.Efficiency;
        switch (a.Positional.FirstOrDefault())
        {
            case "list":
            {
                var list = eff.List();
                return await Write(o, json, list.Select(s => new { s.At, s.Since, s.Sessions, s.InitialPromptP50, s.PromptPerRequestAvg, s.ClaudeVersions }).ToList(),
                    list.Count == 0 ? "no snapshot; run: aet efficiency --save" : string.Join('\n', list.Select(s => $"{s.At:yyyy-MM-dd HH:mm}  since {s.Since}  {s.Sessions,4} sessions  initial p50 {s.InitialPromptP50,7} tok  per request {s.PromptPerRequestAvg,8} tok"))).ConfigureAwait(false);
            }
            case "compare":
            {
                var list = eff.List();
                if (list.Count < 2)
                {
                    throw new UsageException("compare needs two saved snapshots (aet efficiency --save)");
                }
                var (baseline, current) = (list[0], list[^1]);
                var deltas = Application.Usage.EfficiencyService.Compare(baseline, current);
                var text = $"baseline {baseline.At:yyyy-MM-dd HH:mm} ({baseline.Sessions} sessions) → current {current.At:yyyy-MM-dd HH:mm} ({current.Sessions} sessions)\n"
                    + string.Join('\n', deltas.Select(d => $"  {d.Metric,-44} {Fmt(d.Baseline),10} → {Fmt(d.Current),10} {d.Unit,-3} {(d.ChangePercent is { } p ? $"{p:+0.0;-0.0;0}%" : "")}"))
                    + "\n  tokens per accepted task: NOT MEASURED (the logs do not mark acceptance)";
                return await Write(o, json, new { baseline = baseline.At, current = current.At, deltas }, text).ConfigureAwait(false);
            }
        }
        var days = int.TryParse(a.Get("days"), CultureInfo.InvariantCulture, out var d) && d > 0 ? d : 14;
        var scope = a.Get("path")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var from = DateTimeOffset.TryParse(a.Get("since"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var since) ? since : DateTimeOffset.Now.AddDays(-days);
        var s = await Task.Run(() => eff.Analyze(from, scope, ct), ct).ConfigureAwait(false);
        var saved = a.Has("save") ? eff.Save(s) : null;
        var body = new System.Text.StringBuilder();
        body.AppendLine(CultureInfo.InvariantCulture, $"since {s.Since}, {s.Scope}; Claude Code {s.ClaudeVersions}");
        body.AppendLine(CultureInfo.InvariantCulture, $"sessions {s.Sessions} + {Plural.Count(s.Subagents, "subagent")}, {s.Requests} requests; usage lines per response {s.UsageLinesPerResponse}");
        body.AppendLine(CultureInfo.InvariantCulture, $"measured: initial context p50 {Fmt(s.InitialPromptP50)} / p95 {Fmt(s.InitialPromptP95)} tok; average prompt per request {Fmt(s.PromptPerRequestAvg)} tok; tokens per session p50 {Fmt(s.TokensPerSessionP50)}");
        body.AppendLine(CultureInfo.InvariantCulture, $"measured: input {s.Input:N0}, cache read {s.CacheRead:N0}, cache write {s.CacheWrite:N0}, output {s.Output:N0} (reasoning {s.Thinking:N0} included in output)");
        body.AppendLine(CultureInfo.InvariantCulture, $"tools {s.ToolCalls} calls, {Plural.Count(s.ToolErrors, "error")}; Read p95 {Fmt(s.ReadResultP95Bytes)} bytes; {Plural.Count(s.Compactions, "compaction")}");
        if (s.ToolErrorCauses is { Count: > 0 } causes)
        {
            body.AppendLine(CultureInfo.InvariantCulture, $"errors by cause: {string.Join(", ", causes.Take(5).Select(c => $"{c.Name} {c.Count}"))}");
        }
        body.AppendLine("session start (p50, estimated tokens):");
        foreach (var c in s.StartContext)
        {
            body.AppendLine(CultureInfo.InvariantCulture, $"  {c.Name,-40} {c.CharsP50,8:N0} chars ≈ {c.TokensEstimate,6:N0} tok  ({c.Sessions} sessions)");
        }
        foreach (var m in s.Mcp)
        {
            body.AppendLine(CultureInfo.InvariantCulture, $"  MCP {m.Server,-34} {m.Names,4} names ≈ {m.TokensEstimate,6:N0} tok  {Plural.Count(m.Calls, "call")} in {m.Sessions} sessions");
        }
        body.AppendLine(CultureInfo.InvariantCulture, $"skills: {s.SkillsListed} listed, {s.SkillsUsed.Count} used ({string.Join(", ", s.SkillsUsed.Take(8).Select(x => $"{x.Name} {x.Count}"))})");
        body.AppendLine(CultureInfo.InvariantCulture, $"agents: {s.AgentsListed} listed, called: {string.Join(", ", s.AgentsUsed.Take(8).Select(x => $"{x.Name} {x.Count}"))}");
        foreach (var h in s.Hooks.Take(8))
        {
            body.AppendLine(CultureInfo.InvariantCulture, $"  hook {h.Event} {h.Hook}: p50 {h.P50Ms} ms, p95 {h.P95Ms} ms (n={h.Samples}, only runs the log records)");
        }
        foreach (var f in s.Findings)
        {
            body.AppendLine(CultureInfo.InvariantCulture, $"[{f.Priority}] {f.Title}: {f.Evidence}. {f.Recommendation}");
        }
        body.Append(s.Basis);
        if (saved is not null)
        {
            body.Append(CultureInfo.InvariantCulture, $"\nsnapshot: {saved}");
        }
        return await Write(o, json, s, body.ToString()).ConfigureAwait(false);

        static string Fmt(double? v) => v is { } x ? x.ToString("N0", CultureInfo.InvariantCulture) : "NOT MEASURED";
    }

    private static async Task<int> PerfAsync(HubApp hub, Args a, TextWriter o, bool json, CancellationToken ct)
    {
        if (a.Positional.FirstOrDefault() != "record")
        {
            throw new UsageException("perf record --project id --metric m --value v [--unit ms]");
        }
        var project = hub.Registry.Get(a.Require("project"));
        var value = double.Parse(a.Require("value"), CultureInfo.InvariantCulture);
        await hub.Store.AddPerfAsync(new PerfSample(project.Id, a.Require("metric"), value, a.Get("unit") ?? "ms", DateTimeOffset.Now, a.Get("source") ?? "manual"), ct).ConfigureAwait(false);
        var samples = await hub.Store.GetPerfAsync(project.Id, a.Require("metric"), 20, ct).ConfigureAwait(false);
        var regression = PerfRegression.Check(samples);
        await Write(o, json, new { samples = samples.Count, regression }, regression is null ? $"recorded ({Plural.Count(samples.Count, "sample")}); no regression" : "REGRESSION: " + regression).ConfigureAwait(false);
        return regression is null ? 0 : 1;
    }

    private static async Task<int> SchedulerAsync(HubApp hub, Args a, TextWriter o, bool json, CancellationToken ct)
    {
        var sub = a.Positional.FirstOrDefault() ?? "status";
        if (sub is "pause" or "resume")
        {
            hub.Settings.SchedulesPaused = sub == "pause";
            hub.Settings.Save(hub.Paths);
            await hub.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "scheduler", sub == "pause" ? "schedule paused" : "schedule resumed", Level: "warning"), ct).ConfigureAwait(false);
            await WorkerPipe.SendAsync(new IpcRequest(IpcCommand.Wake), TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            return await Write(o, json, new { paused = hub.Settings.SchedulesPaused }, sub == "pause" ? "schedule paused (manual jobs continue)" : "schedule resumed").ConfigureAwait(false);
        }
        if (sub == "tick")
        {
            var queued = await hub.Scheduler.TickAsync(ct).ConfigureAwait(false);
            return await Write(o, json, queued, $"{Plural.Count(queued.Count, "due job")} queued (ids {string.Join(", ", queued)})").ConfigureAwait(false);
        }
        var view = await hub.Scheduler.ViewAsync(ct).ConfigureAwait(false);
        var jobs = await hub.Store.GetJobsAsync(10, ct).ConfigureAwait(false);
        return await Write(o, json, new { view, jobs }, string.Join('\n', view.Select(v => $"{v.Name,-22} {v.Expression,-18} last {v.LastRun?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "never",-16} next {v.Next:yyyy-MM-dd HH:mm}  {v.LastResult}"))
            + "\nfila:\n" + string.Join('\n', jobs.Select(j => $"  #{j.Id,-5} {j.Kind,-24} {j.State,-10} attempts {j.Attempts} {j.Message}"))).ConfigureAwait(false);
    }

    private static async Task<int> WorkerAsync(HubApp hub, Args a, TextWriter o, bool json, CancellationToken ct)
    {
        var sub = a.Positional.FirstOrDefault() ?? "status";
        if (sub == "cancel")
        {
            var id = long.Parse(a.At(1, "job id"), CultureInfo.InvariantCulture);
            var viaWorker = await WorkerPipe.SendAsync(new IpcRequest(IpcCommand.Cancel, JobId: id), TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            var ok = viaWorker?.Ok ?? await hub.Store.CancelAsync(id, ct).ConfigureAwait(false);
            await Write(o, json, new { id, cancelled = ok }, ok ? $"job #{id} cancelled" : $"job #{id} is not queued or running").ConfigureAwait(false);
            return ok ? 0 : 1;
        }
        if (sub == "run")
        {
            var kind = Enum.Parse<JobKind>(a.At(1, "kind (SyncAll, ProjectAuditIncremental, ...)"), true);
            var response = await WorkerPipe.SendAsync(new IpcRequest(IpcCommand.Enqueue, new JobRequest(kind, a.Get("project"), "manual (CLI)")), TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            if (response?.Ok == true)
            {
                return await Write(o, json, response, $"job #{response.JobId} sent to the worker").ConfigureAwait(false);
            }
            var id = await hub.Store.EnqueueAsync(new JobRequest(kind, a.Get("project"), "manual (CLI)"), $"manual:{kind}:{DateTimeOffset.Now.Ticks}", null, ct).ConfigureAwait(false);
            return await Write(o, json, new { id }, $"worker stopped: job #{id} stays in the persistent queue and runs when it starts").ConfigureAwait(false);
        }
        var status = await WorkerPipe.SendAsync(new IpcRequest(IpcCommand.Status), TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
        return await Write(o, json, status?.Status ?? (object)new { running = false },
            status?.Status is { } s ? $"worker active pid {s.ProcessId} since {s.StartedAt:yyyy-MM-dd HH:mm}, {s.Running} running, {s.Queued} queued, last cycle {s.LastTick:HH:mm:ss}" : "worker stopped").ConfigureAwait(false);
    }

    private static async Task<int> MaintenanceAsync(HubApp hub, TextWriter o, bool json, CancellationToken ct)
    {
        var report = await hub.Maintenance.RunAsync(ct).ConfigureAwait(false);
        return await Write(o, json, report, report.Describe()).ConfigureAwait(false);
    }

    // The worker and the desktop keep pooled connections open; replacing the file under them would corrupt WAL state.
    private static async Task<int> RestoreAsync(HubApp hub, Args a, TextWriter o, bool json, CancellationToken ct)
    {
        var source = Path.GetFullPath(a.At(0, "backup .db file"));
        if (!File.Exists(source))
        {
            throw new IOException($"backup not found: {source}");
        }
        if (await WorkerPipe.SendAsync(new IpcRequest(IpcCommand.Ping), TimeSpan.FromSeconds(2), ct).ConfigureAwait(false) is { Ok: true })
        {
            throw new InvalidOperationException("worker is running: close the worker (tray → Exit) and the app before restoring");
        }
        var integrity = await SqliteHubStore.CheckIntegrityAsync(source, ct).ConfigureAwait(false);
        if (integrity != "ok")
        {
            throw new InvalidOperationException($"backup failed verification: {integrity}");
        }
        var safety = await hub.Maintenance.BackupAsync(Path.Combine(hub.Paths.Backups, $"before-restore-{DateTimeOffset.Now:yyyyMMdd-HHmmss}.db"), ct).ConfigureAwait(false);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var sidecar in new[] { "-wal", "-shm" })
        {
            File.Delete(hub.Paths.Database + sidecar);
        }
        File.Copy(source, hub.Paths.Database, overwrite: true);
        await hub.Store.InitializeAsync(ct).ConfigureAwait(false);
        await hub.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "maintenance", $"database restored from {Path.GetFileName(source)}; previous saved at {Path.GetFileName(safety)}", Level: "warning"), ct).ConfigureAwait(false);
        return await Write(o, json, new { restored = source, previous = safety }, $"restored from {source}\nprevious state saved at {safety}").ConfigureAwait(false);
    }

    // The secret goes only to the child process environment or to stdout for Claude Code's headersHelper; never to logs.
    private static async Task<int> McpCredentialAsync(HubApp hub, string[] argv, TextWriter o, TextWriter e, CancellationToken ct)
    {
        var split = Array.IndexOf(argv, "--");
        var a = new Args(argv.Skip(2).Take(split < 0 ? int.MaxValue : split - 2));
        var id = a.At(0, "MCP id");
        var secret = hub.Secrets.Load("mcp:" + id);
        if (secret is null)
        {
            await e.WriteLineAsync($"error: credential \"mcp:{id}\" missing; add it under MCPs in the app").ConfigureAwait(false);
            return 1;
        }
        if (argv[1] == "headers")
        {
            var header = a.Get("header") ?? "Authorization";
            var scheme = a.Get("scheme") ?? "Bearer";
            await o.WriteLineAsync(JsonSerializer.Serialize(new Dictionary<string, string> { [header] = scheme.Length > 0 ? $"{scheme} {secret}" : secret })).ConfigureAwait(false);
            return 0;
        }
        if (split < 0 || split == argv.Length - 1)
        {
            throw new UsageException("mcp run <id> [--env VAR] -- <comando> [args]");
        }
        var command = ProcessRunner.Resolve(argv[split + 1]) ?? throw new InvalidOperationException($"command not found: {argv[split + 1]}");
        var start = new System.Diagnostics.ProcessStartInfo(command) { UseShellExecute = false };
        foreach (var arg in argv.Skip(split + 2))
        {
            start.ArgumentList.Add(arg);
        }
        start.Environment[a.Get("env") ?? McpEnvName(id)] = secret;
        using var child = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("failed to start the MCP");
        await child.WaitForExitAsync(ct).ConfigureAwait(false);
        return child.ExitCode;
    }

    public static string McpEnvName(string id) => new string(id.ToUpperInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray()) + "_TOKEN";
}
