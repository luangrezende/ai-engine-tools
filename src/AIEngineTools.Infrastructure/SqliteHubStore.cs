using System.Globalization;
using System.Text.Json;
using AIEngineTools.Application;
using AIEngineTools.Contracts;
using AIEngineTools.Core.Audit;
using Dapper;
using Microsoft.Data.Sqlite;

namespace AIEngineTools.Infrastructure;

// One SQLite file shared by CLI, Worker and Desktop: WAL lets them read while one writes; times are UTC ISO text so
// they compare lexically.
public sealed class SqliteHubStore : IHubStore
{
    private readonly string connectionString;

    public SqliteHubStore(string databasePath)
    {
        SQLitePCL.Batteries_V2.Init();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Cache = SqliteCacheMode.Private, Pooling = true, DefaultTimeout = 15 }.ToString();
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var c = new SqliteConnection(connectionString);
        await c.OpenAsync(ct).ConfigureAwait(false);
        await c.ExecuteAsync("PRAGMA busy_timeout=10000; PRAGMA foreign_keys=ON;").ConfigureAwait(false);
        return c;
    }

    private static string T(DateTimeOffset v) => v.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static string? T(DateTimeOffset? v) => v is { } x ? T(x) : null;

    private static DateTimeOffset P(string v) => DateTimeOffset.Parse(v, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToLocalTime();

    private static DateTimeOffset? P2(string? v) => v is null ? null : P(v);

    public async Task InitializeAsync(CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await c.ExecuteAsync("""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS activities(id INTEGER PRIMARY KEY, at TEXT NOT NULL, kind TEXT NOT NULL, title TEXT NOT NULL, project_id TEXT, level TEXT NOT NULL, detail TEXT);
            CREATE INDEX IF NOT EXISTS ix_activities_at ON activities(at DESC);
            CREATE TABLE IF NOT EXISTS project_state(id TEXT PRIMARY KEY, version TEXT, channel TEXT, status TEXT NOT NULL, last_sync TEXT, last_audit TEXT, health INTEGER,
                health_coverage REAL, last_error TEXT, remote TEXT, stack_json TEXT);
            CREATE TABLE IF NOT EXISTS jobs(id INTEGER PRIMARY KEY, kind TEXT NOT NULL, project_id TEXT, reason TEXT, priority INTEGER NOT NULL, idem_key TEXT NOT NULL UNIQUE,
                state TEXT NOT NULL, attempts INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL, started_at TEXT, finished_at TEXT, not_before TEXT, lease_until TEXT, worker TEXT, message TEXT);
            CREATE INDEX IF NOT EXISTS ix_jobs_state ON jobs(state, priority, id);
            CREATE TABLE IF NOT EXISTS schedules(name TEXT PRIMARY KEY, last_run TEXT, last_result TEXT, next_attempt TEXT, failures INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS audit_runs(id INTEGER PRIMARY KEY, project_id TEXT NOT NULL, mode TEXT NOT NULL, started_at TEXT NOT NULL, finished_at TEXT, status TEXT NOT NULL,
                findings INTEGER NOT NULL DEFAULT 0, auto_fixed INTEGER NOT NULL DEFAULT 0, backlog INTEGER NOT NULL DEFAULT 0, authorizations INTEGER NOT NULL DEFAULT 0, summary TEXT);
            CREATE INDEX IF NOT EXISTS ix_audit_runs_project ON audit_runs(project_id, id DESC);
            CREATE TABLE IF NOT EXISTS findings(id INTEGER PRIMARY KEY, run_id INTEGER NOT NULL REFERENCES audit_runs(id) ON DELETE CASCADE, project_id TEXT NOT NULL, rule TEXT NOT NULL,
                category TEXT NOT NULL, priority TEXT NOT NULL, class TEXT NOT NULL, title TEXT NOT NULL, local TEXT NOT NULL, evidence TEXT NOT NULL, fix TEXT, status TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_findings_run ON findings(run_id);
            CREATE TABLE IF NOT EXISTS health(id INTEGER PRIMARY KEY, project_id TEXT NOT NULL, at TEXT NOT NULL, score INTEGER, coverage REAL NOT NULL, categories TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_health_project ON health(project_id, at DESC);
            CREATE TABLE IF NOT EXISTS perf(id INTEGER PRIMARY KEY, project_id TEXT NOT NULL, metric TEXT NOT NULL, value REAL NOT NULL, unit TEXT NOT NULL, at TEXT NOT NULL, source TEXT);
            CREATE INDEX IF NOT EXISTS ix_perf ON perf(project_id, metric, at DESC);
            CREATE TABLE IF NOT EXISTS usage(day TEXT NOT NULL, project TEXT NOT NULL, model TEXT NOT NULL, session TEXT NOT NULL, input INTEGER NOT NULL, output INTEGER NOT NULL,
                cache_read INTEGER NOT NULL, cache_write INTEGER NOT NULL, messages INTEGER NOT NULL, PRIMARY KEY(day, project, model, session));
            CREATE TABLE IF NOT EXISTS kv(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            """).ConfigureAwait(false);
        if (await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM pragma_table_info('audit_runs') WHERE name = 'owner'").ConfigureAwait(false) == 0)
        {
            await c.ExecuteAsync("ALTER TABLE audit_runs ADD COLUMN owner TEXT").ConfigureAwait(false);
        }
    }

    // pid alone is reused by Windows; pid plus process start time identifies the process that owns a running audit.
    private static string CurrentOwner()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        return $"{self.Id}:{self.StartTime.ToUniversalTime().Ticks}";
    }

    private static bool OwnerAlive(string? owner)
    {
        if (owner?.Split(':') is not [var pidText, var ticksText] || !int.TryParse(pidText, out var pid) || !long.TryParse(ticksText, out var ticks))
        {
            return false;
        }
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.HasExited && p.StartTime.ToUniversalTime().Ticks == ticks;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    public async Task<int> RecoverInterruptedAuditsAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        var running = await c.QueryAsync<(long id, string? owner)>("SELECT id, owner FROM audit_runs WHERE status = 'running'").ConfigureAwait(false);
        var dead = running.Where(r => !OwnerAlive(r.owner)).Select(r => r.id).ToList();
        if (dead.Count == 0)
        {
            return 0;
        }
        return await c.ExecuteAsync("UPDATE audit_runs SET status = 'interrupted', finished_at = @now, summary = COALESCE(summary, 'interrupted: the process ended before it finished') WHERE id IN @dead",
            new { now = T(now), dead }).ConfigureAwait(false);
    }

    public async Task<int> CloseOwnRunningAuditsAsync(string projectId, string status, string summary, DateTimeOffset now, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        return await c.ExecuteAsync("UPDATE audit_runs SET status = @status, finished_at = @now, summary = @summary WHERE project_id = @projectId AND status = 'running' AND owner = @owner",
            new { projectId, status, now = T(now), summary, owner = CurrentOwner() }).ConfigureAwait(false);
    }

    // Keeps the latest succeeded run of each project so health, findings and comparisons survive any retention window.
    public async Task<RetentionResult> PurgeAsync(DateTimeOffset before, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        var cutoff = T(before);
        var day = before.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var activities = await c.ExecuteAsync("DELETE FROM activities WHERE at < @cutoff", new { cutoff }, tx).ConfigureAwait(false);
        var jobs = await c.ExecuteAsync("DELETE FROM jobs WHERE state IN ('Succeeded', 'Failed', 'Cancelled') AND COALESCE(finished_at, created_at) < @cutoff", new { cutoff }, tx).ConfigureAwait(false);
        var runs = await c.ExecuteAsync("""
            DELETE FROM audit_runs WHERE started_at < @cutoff AND status <> 'running'
              AND id NOT IN (SELECT MAX(id) FROM audit_runs WHERE status = 'succeeded' GROUP BY project_id)
            """, new { cutoff }, tx).ConfigureAwait(false);
        await c.ExecuteAsync("DELETE FROM findings WHERE run_id NOT IN (SELECT id FROM audit_runs)", transaction: tx).ConfigureAwait(false);
        var health = await c.ExecuteAsync("DELETE FROM health WHERE at < @cutoff AND id NOT IN (SELECT MAX(id) FROM health GROUP BY project_id)", new { cutoff }, tx).ConfigureAwait(false);
        var perf = await c.ExecuteAsync("DELETE FROM perf WHERE at < @cutoff", new { cutoff }, tx).ConfigureAwait(false);
        var usage = await c.ExecuteAsync("DELETE FROM usage WHERE day < @day", new { day }, tx).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new RetentionResult(activities, jobs, runs, health, perf, usage);
    }

    public async Task BackupAsync(string destination, CancellationToken ct)
    {
        if (File.Exists(destination))
        {
            throw new IOException($"destination already exists: {destination}");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await c.ExecuteAsync("VACUUM INTO @destination", new { destination }).ConfigureAwait(false);
    }

    public static async Task<string> CheckIntegrityAsync(string databasePath, CancellationToken ct)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
        await using var c = new SqliteConnection(cs);
        await c.OpenAsync(ct).ConfigureAwait(false);
        var result = await c.ExecuteScalarAsync<string>("PRAGMA integrity_check").ConfigureAwait(false) ?? "no response";
        var tables = await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('audit_runs', 'jobs', 'activities')").ConfigureAwait(false);
        return result == "ok" && tables == 3 ? "ok" : tables < 3 ? "not an AI Engine Tools database" : result;
    }

    public async Task AddActivityAsync(Activity a, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await c.ExecuteAsync("INSERT INTO activities(at, kind, title, project_id, level, detail) VALUES(@at, @kind, @title, @project, @level, @detail)",
            new { at = T(a.At), kind = a.Kind, title = a.Title, project = a.ProjectId, level = a.Level, detail = a.Detail }).ConfigureAwait(false);
    }

    private sealed record ActivityRow(string at, string kind, string title, string? project_id, string level, string? detail);

    public async Task<IReadOnlyList<Activity>> GetActivitiesAsync(int limit, string? kind, string? projectId, string? search, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        var rows = await c.QueryAsync<ActivityRow>("""
            SELECT at, kind, title, project_id, level, detail FROM activities
            WHERE (@kind IS NULL OR kind = @kind) AND (@project IS NULL OR project_id = @project) AND (@search IS NULL OR title LIKE '%' || @search || '%' OR detail LIKE '%' || @search || '%')
            ORDER BY at DESC, id DESC LIMIT @limit
            """, new { kind, project = projectId, search, limit }).ConfigureAwait(false);
        return rows.Select(r => new Activity(P(r.at), r.kind, r.title, r.project_id, r.level, r.detail)).ToList();
    }

    private sealed record StateRow(string id, string? version, string? channel, string status, string? last_sync, string? last_audit, long? health, double? health_coverage,
        string? last_error, string? remote, string? stack_json);

    private static ProjectState Map(StateRow r) => new(r.id, r.version, r.channel, r.status, P2(r.last_sync), P2(r.last_audit), r.health is { } h ? (int)h : null, r.health_coverage,
        r.last_error, r.remote, r.stack_json);

    public async Task UpsertProjectStateAsync(ProjectState s, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await c.ExecuteAsync("""
            INSERT INTO project_state(id, version, channel, status, last_sync, last_audit, health, health_coverage, last_error, remote, stack_json)
            VALUES(@Id, @Version, @Channel, @Status, @sync, @audit, @Health, @HealthCoverage, @LastError, @Remote, @StackJson)
            ON CONFLICT(id) DO UPDATE SET version=excluded.version, channel=excluded.channel, status=excluded.status, last_sync=excluded.last_sync, last_audit=excluded.last_audit,
                health=excluded.health, health_coverage=excluded.health_coverage, last_error=excluded.last_error, remote=excluded.remote, stack_json=excluded.stack_json
            """, new { s.Id, s.Version, s.Channel, s.Status, sync = T(s.LastSync), audit = T(s.LastAudit), s.Health, s.HealthCoverage, s.LastError, s.Remote, s.StackJson }).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ProjectState>> GetProjectStatesAsync(CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        return (await c.QueryAsync<StateRow>("SELECT * FROM project_state ORDER BY id").ConfigureAwait(false)).Select(Map).ToList();
    }

    public async Task<ProjectState?> GetProjectStateAsync(string id, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        var row = await c.QuerySingleOrDefaultAsync<StateRow>("SELECT * FROM project_state WHERE id = @id", new { id }).ConfigureAwait(false);
        return row is null ? null : Map(row);
    }

    public async Task<long> EnqueueAsync(JobRequest r, string idempotencyKey, DateTimeOffset? notBefore, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await c.ExecuteAsync("""
            INSERT OR IGNORE INTO jobs(kind, project_id, reason, priority, idem_key, state, created_at, not_before)
            VALUES(@kind, @project, @reason, @priority, @key, 'Queued', @now, @notBefore)
            """, new { kind = r.Kind.ToString(), project = r.ProjectId, reason = r.Reason, priority = r.Priority, key = idempotencyKey, now = T(DateTimeOffset.Now), notBefore = T(notBefore) }).ConfigureAwait(false);
        return await c.ExecuteScalarAsync<long>("SELECT id FROM jobs WHERE idem_key = @key", new { key = idempotencyKey }).ConfigureAwait(false);
    }

    private sealed record JobRow(long id, string kind, string? project_id, string state, long attempts, string created_at, string? started_at, string? finished_at, string? not_before,
        string? reason, string? message);

    private static JobInfo Map(JobRow r) => new(r.id, Enum.Parse<JobKind>(r.kind), r.project_id, Enum.Parse<JobState>(r.state), (int)r.attempts, P(r.created_at), P2(r.started_at),
        P2(r.finished_at), P2(r.not_before), r.reason, r.message);

    // BEGIN IMMEDIATE takes the write lock before the SELECT, so two workers can never claim the same job.
    public async Task<JobInfo?> ClaimNextAsync(string worker, DateTimeOffset now, TimeSpan lease, IReadOnlyCollection<JobKind> allowed, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await c.ExecuteAsync("BEGIN IMMEDIATE").ConfigureAwait(false);
        try
        {
            var kinds = allowed.Select(k => k.ToString()).ToArray();
            var id = await c.ExecuteScalarAsync<long?>("""
                SELECT id FROM jobs WHERE state = 'Queued' AND (not_before IS NULL OR not_before <= @now) AND kind IN @kinds ORDER BY priority, id LIMIT 1
                """, new { now = T(now), kinds }).ConfigureAwait(false);
            if (id is null)
            {
                await c.ExecuteAsync("COMMIT").ConfigureAwait(false);
                return null;
            }
            await c.ExecuteAsync("UPDATE jobs SET state = 'Running', started_at = @now, lease_until = @lease, worker = @worker, attempts = attempts + 1 WHERE id = @id",
                new { id, now = T(now), lease = T(now + lease), worker }).ConfigureAwait(false);
            var row = await c.QuerySingleAsync<JobRow>("SELECT id, kind, project_id, state, attempts, created_at, started_at, finished_at, not_before, reason, message FROM jobs WHERE id = @id", new { id }).ConfigureAwait(false);
            await c.ExecuteAsync("COMMIT").ConfigureAwait(false);
            return Map(row);
        }
        catch
        {
            await c.ExecuteAsync("ROLLBACK").ConfigureAwait(false);
            throw;
        }
    }

    public async Task CompleteAsync(long id, JobState state, string? message, DateTimeOffset? notBefore, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        var next = state == JobState.Deferred ? "Queued" : state.ToString();
        await c.ExecuteAsync("UPDATE jobs SET state = @next, finished_at = @now, message = @message, not_before = @notBefore, lease_until = NULL WHERE id = @id",
            new { id, next, now = state == JobState.Deferred ? null : T(DateTimeOffset.Now), message, notBefore = T(notBefore) }).ConfigureAwait(false);
    }

    public async Task<bool> CancelAsync(long id, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        return await c.ExecuteAsync("UPDATE jobs SET state = 'Cancelled', finished_at = @now WHERE id = @id AND state = 'Queued'", new { id, now = T(DateTimeOffset.Now) }).ConfigureAwait(false) > 0;
    }

    public async Task<IReadOnlyList<JobInfo>> GetJobsAsync(int limit, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        return (await c.QueryAsync<JobRow>("SELECT id, kind, project_id, state, attempts, created_at, started_at, finished_at, not_before, reason, message FROM jobs ORDER BY id DESC LIMIT @limit", new { limit }).ConfigureAwait(false))
            .Select(Map).ToList();
    }

    public static string CurrentWorkerId() => $"{Environment.MachineName}:{CurrentOwner()}";

    // A heavy lease lasts hours; a worker killed mid-job on this machine is detected by its process identity instead.
    public async Task<int> RecoverExpiredLeasesAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        var leased = await c.QueryAsync<(long id, string? worker)>("SELECT id, worker FROM jobs WHERE state = 'Running' AND lease_until >= @now", new { now = T(now) }).ConfigureAwait(false);
        var orphaned = leased.Where(j => OrphanedOnThisMachine(j.worker)).Select(j => j.id).ToList();
        return await c.ExecuteAsync("UPDATE jobs SET state = 'Queued', lease_until = NULL, message = 'resumed after interruption' WHERE state = 'Running' AND (lease_until < @now OR id IN @orphaned)",
            new { now = T(now), orphaned }).ConfigureAwait(false);
    }

    private static bool OrphanedOnThisMachine(string? worker) =>
        worker?.Split(':') is [var machine, var pid, var ticks]
        && string.Equals(machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
        && !OwnerAlive($"{pid}:{ticks}");

    private sealed record ScheduleRow(string name, string? last_run, string? last_result, string? next_attempt, long failures);

    public async Task<ScheduleState?> GetScheduleAsync(string name, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        var r = await c.QuerySingleOrDefaultAsync<ScheduleRow>("SELECT * FROM schedules WHERE name = @name", new { name }).ConfigureAwait(false);
        return r is null ? null : new ScheduleState(r.name, P2(r.last_run), r.last_result, P2(r.next_attempt), (int)r.failures);
    }

    public async Task SetScheduleAsync(ScheduleState s, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await c.ExecuteAsync("""
            INSERT INTO schedules(name, last_run, last_result, next_attempt, failures) VALUES(@Name, @run, @LastResult, @next, @Failures)
            ON CONFLICT(name) DO UPDATE SET last_run=excluded.last_run, last_result=excluded.last_result, next_attempt=excluded.next_attempt, failures=excluded.failures
            """, new { s.Name, run = T(s.LastRun), s.LastResult, next = T(s.NextAttempt), s.Failures }).ConfigureAwait(false);
    }

    public async Task<long> StartAuditAsync(string projectId, string mode, DateTimeOffset at, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        return await c.ExecuteScalarAsync<long>("INSERT INTO audit_runs(project_id, mode, started_at, status, owner) VALUES(@projectId, @mode, @at, 'running', @owner) RETURNING id",
            new { projectId, mode, at = T(at), owner = CurrentOwner() }).ConfigureAwait(false);
    }

    public async Task FinishAuditAsync(long runId, string status, IReadOnlyList<(Finding Finding, string Status)> findings, string summary, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        var project = await c.ExecuteScalarAsync<string>("SELECT project_id FROM audit_runs WHERE id = @runId", new { runId }, tx).ConfigureAwait(false);
        foreach (var (f, s) in findings)
        {
            await c.ExecuteAsync("""
                INSERT INTO findings(run_id, project_id, rule, category, priority, class, title, local, evidence, fix, status)
                VALUES(@runId, @project, @Rule, @category, @Priority, @klass, @Title, @Local, @Evidence, @Fix, @s)
                """, new { runId, project, f.Rule, category = f.Category.ToString(), f.Priority, klass = f.Class.ToString(), f.Title, f.Local, f.Evidence, f.Fix, s }, tx).ConfigureAwait(false);
        }
        await c.ExecuteAsync("""
            UPDATE audit_runs SET finished_at = @now, status = @status, summary = @summary, findings = @count,
                auto_fixed = @fixedCount, backlog = @backlog, authorizations = @auth WHERE id = @runId
            """, new
        {
            runId,
            now = T(DateTimeOffset.Now),
            status,
            summary,
            count = findings.Count,
            fixedCount = findings.Count(x => x.Status == "autofixed"),
            backlog = findings.Count(x => x.Finding.Class == FindingClass.Backlog),
            auth = findings.Count(x => x.Finding.Class == FindingClass.Authorization),
        }, tx).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    private sealed record RunRow(long id, string project_id, string mode, string started_at, string? finished_at, string status, long findings, long auto_fixed, long backlog,
        long authorizations, string? summary);

    public async Task<IReadOnlyList<AuditRun>> GetAuditRunsAsync(string? projectId, int limit, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        var rows = await c.QueryAsync<RunRow>($"SELECT {RunColumns} FROM audit_runs WHERE (@projectId IS NULL OR project_id = @projectId) ORDER BY id DESC LIMIT @limit", new { projectId, limit }).ConfigureAwait(false);
        return rows.Select(MapRun).ToList();
    }

    private const string RunColumns = "id, project_id, mode, started_at, finished_at, status, findings, auto_fixed, backlog, authorizations, summary";

    private static AuditRun MapRun(RunRow r) => new(r.id, r.project_id, r.mode, P(r.started_at), P2(r.finished_at), r.status, (int)r.findings, (int)r.auto_fixed, (int)r.backlog,
        (int)r.authorizations, r.summary);

    public async Task<AuditRun?> GetAuditRunAsync(long runId, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        var row = await c.QuerySingleOrDefaultAsync<RunRow>($"SELECT {RunColumns} FROM audit_runs WHERE id = @runId", new { runId }).ConfigureAwait(false);
        return row is null ? null : MapRun(row);
    }

    public async Task<IReadOnlyList<StoredFinding>> GetFindingsAsync(long runId, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        var rows = await c.QueryAsync<FindingRow>("SELECT run_id, project_id, rule, category, priority, class, title, local, evidence, fix, status FROM findings WHERE run_id = @runId",
            new { runId }).ConfigureAwait(false);
        return rows.Select(MapFinding).ToList();
    }

    private static StoredFinding MapFinding(FindingRow r) => new(r.run_id, r.project_id, new Finding(r.rule, Enum.Parse<AuditCategory>(r.category), r.priority,
        Enum.Parse<FindingClass>(r.@class), r.title, r.local, r.evidence, r.fix), r.status);

    private sealed record FindingRow(long run_id, string project_id, string rule, string category, string priority, string @class, string title, string local, string evidence,
        string? fix, string status);

    public async Task<IReadOnlyList<StoredFinding>> GetLatestFindingsAsync(string projectId, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        var rows = await c.QueryAsync<FindingRow>("""
            SELECT run_id, project_id, rule, category, priority, class, title, local, evidence, fix, status FROM findings
            WHERE run_id = (SELECT id FROM audit_runs WHERE project_id = @projectId AND status = 'succeeded' ORDER BY id DESC LIMIT 1)
            """, new { projectId }).ConfigureAwait(false);
        return rows.Select(MapFinding).ToList();
    }

    public async Task AddHealthAsync(string projectId, HealthPoint p, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await c.ExecuteAsync("INSERT INTO health(project_id, at, score, coverage, categories) VALUES(@projectId, @at, @Score, @Coverage, @CategoriesJson)",
            new { projectId, at = T(p.At), p.Score, p.Coverage, p.CategoriesJson }).ConfigureAwait(false);
    }

    private sealed record HealthRow(string at, long? score, double coverage, string categories);

    public async Task<IReadOnlyList<HealthPoint>> GetHealthAsync(string projectId, int limit, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        return (await c.QueryAsync<HealthRow>("SELECT at, score, coverage, categories FROM health WHERE project_id = @projectId ORDER BY at DESC LIMIT @limit", new { projectId, limit }).ConfigureAwait(false))
            .Select(r => new HealthPoint(P(r.at), r.score is { } s ? (int)s : null, r.coverage, r.categories)).ToList();
    }

    public async Task AddPerfAsync(PerfSample s, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await c.ExecuteAsync("INSERT INTO perf(project_id, metric, value, unit, at, source) VALUES(@ProjectId, @Metric, @Value, @Unit, @at, @Source)",
            new { s.ProjectId, s.Metric, s.Value, s.Unit, at = T(s.At), s.Source }).ConfigureAwait(false);
        var known = await c.ExecuteScalarAsync<string?>("SELECT value FROM kv WHERE key = @k", new { k = "perf-metrics:" + s.ProjectId }).ConfigureAwait(false) ?? "";
        if (!known.Split('\n').Contains(s.Metric))
        {
            await c.ExecuteAsync("INSERT INTO kv(key, value) VALUES(@k, @v) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
                new { k = "perf-metrics:" + s.ProjectId, v = (known + "\n" + s.Metric).Trim('\n') }).ConfigureAwait(false);
        }
    }

    private sealed record PerfRow(string project_id, string metric, double value, string unit, string at, string? source);

    public async Task<IReadOnlyList<PerfSample>> GetPerfAsync(string projectId, string metric, int limit, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        return (await c.QueryAsync<PerfRow>("SELECT project_id, metric, value, unit, at, source FROM perf WHERE project_id = @projectId AND metric = @metric ORDER BY at DESC, id DESC LIMIT @limit",
            new { projectId, metric, limit }).ConfigureAwait(false)).Select(r => new PerfSample(r.project_id, r.metric, r.value, r.unit, P(r.at), r.source)).ToList();
    }

    public async Task AddUsageAsync(IReadOnlyList<UsageRow> rows, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        foreach (var r in rows)
        {
            await c.ExecuteAsync("""
                INSERT INTO usage(day, project, model, session, input, output, cache_read, cache_write, messages) VALUES(@Day, @Project, @Model, @Session, @Input, @Output, @CacheRead, @CacheWrite, @Messages)
                ON CONFLICT(day, project, model, session) DO UPDATE SET input = input + excluded.input, output = output + excluded.output,
                    cache_read = cache_read + excluded.cache_read, cache_write = cache_write + excluded.cache_write, messages = messages + excluded.messages
                """, r, tx).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    private sealed record UsageDbRow(string day, string project, string model, string session, long input, long output, long cache_read, long cache_write, long messages);

    public async Task<IReadOnlyList<UsageRow>> GetUsageAsync(string? fromDay, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        return (await c.QueryAsync<UsageDbRow>("SELECT * FROM usage WHERE @fromDay IS NULL OR day >= @fromDay", new { fromDay }).ConfigureAwait(false))
            .Select(r => new UsageRow(r.day, r.project, r.model, r.session, r.input, r.output, r.cache_read, r.cache_write, (int)r.messages)).ToList();
    }

    public async Task ResetUsageAsync(CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        await c.ExecuteAsync("CREATE TABLE IF NOT EXISTS usage_v1 AS SELECT * FROM usage WHERE 0", transaction: tx).ConfigureAwait(false);
        await c.ExecuteAsync("INSERT INTO usage_v1 SELECT * FROM usage", transaction: tx).ConfigureAwait(false);
        await c.ExecuteAsync("DELETE FROM usage", transaction: tx).ConfigureAwait(false);
        await c.ExecuteAsync("DELETE FROM kv WHERE key LIKE 'usage-offset:%' OR key LIKE 'usage-seen:%'", transaction: tx).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<string?> GetValueAsync(string key, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        return await c.ExecuteScalarAsync<string?>("SELECT value FROM kv WHERE key = @key", new { key }).ConfigureAwait(false);
    }

    public async Task SetValueAsync(string key, string value, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await c.ExecuteAsync("INSERT INTO kv(key, value) VALUES(@key, @value) ON CONFLICT(key) DO UPDATE SET value = excluded.value", new { key, value }).ConfigureAwait(false);
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json.Options);
}
