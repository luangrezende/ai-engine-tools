using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AIEngineTools.Application.Registry;
using AIEngineTools.Application.Sync;
using AIEngineTools.Core.Audit;
using AIEngineTools.Core.Pending;
using AIEngineTools.Core.Security;
using AIEngineTools.Core.Stack;
using AIEngineTools.Core.Text;

namespace AIEngineTools.Application.Audit;

public sealed record AuditOptions(string Mode = "incremental", IReadOnlyCollection<AuditCategory>? Only = null, bool RegisterBacklog = true, bool ApplyAutoFix = true);

public sealed record AuditReport(string ProjectId, long RunId, string Mode, IReadOnlyList<Finding> Findings, HealthResult Health, IReadOnlyDictionary<AuditCategory, string> Notes,
    int ChangedFiles, int ScannedFiles, IReadOnlyList<string> AutoFixed, IReadOnlyList<string> Registered, TimeSpan Duration)
{
    public int Backlog => Findings.Count(f => f.Class == FindingClass.Backlog);
    public int Authorizations => Findings.Count(f => f.Class == FindingClass.Authorization);
}

internal sealed class FileCacheEntry
{
    public long Size { get; set; }
    public long Ticks { get; set; }
    public string Hash { get; set; } = "";
}

internal sealed class AuditCache
{
    // Module ids of the rule assemblies: a new build with other rules must re-scan files whose content did not change.
    public static readonly string CurrentEngine = $"{typeof(AuditCache).Module.ModuleVersionId:N}:{typeof(Core.Security.SecretScanner).Module.ModuleVersionId:N}";

    public string? Engine { get; set; }
    public Dictionary<string, FileCacheEntry> Files { get; set; } = new(StringComparer.Ordinal);
    public string? DependencyHash { get; set; }
    public DateTimeOffset? DependencyCheckedAt { get; set; }
    public DateTimeOffset? LastDeep { get; set; }
}

// Deterministic collectors first; anything that needs judgement (UX, architecture review) arrives as imported findings
// from a specialist agent with evidence, and an unmeasured category stays NOT MEASURED.
public sealed partial class AuditEngine(IHubStore store, IProcessRunner runner, PendingService pending, SyncEngine sync, AutoFixer fixer, IClock clock)
{
    public IReadOnlyDictionary<AuditCategory, double>? Weights { get; set; }

    private static readonly string[] TextExtensions = [".cs", ".ts", ".tsx", ".js", ".jsx", ".mjs", ".go", ".py", ".json", ".yml", ".yaml", ".xml", ".config", ".env", ".ps1", ".sh", ".sql", ".md", ".html", ".css", ".scss", ".axaml", ".xaml", ".toml", ".ini", ".properties", ".tf", ".csproj", ".props"];
    private static readonly string[] SourceExtensions = [".cs", ".ts", ".tsx", ".js", ".jsx", ".go", ".py", ".axaml", ".xaml"];
    private static readonly TimeSpan DependencyTtl = TimeSpan.FromDays(7);

    public async Task<AuditReport> AuditAsync(RegisteredProject project, AuditOptions options, CancellationToken ct)
    {
        if (!project.Exists)
        {
            throw new InvalidOperationException($"folder of project {project.Id} not found");
        }
        var started = clock.Now;
        var dir = project.Directory!;
        var deep = options.Mode == "deep";
        var runId = await store.StartAuditAsync(project.Id, options.Mode, started, ct).ConfigureAwait(false);
        var cacheKey = "audit-cache:" + project.Id;
        var cache = (await store.GetValueAsync(cacheKey, ct).ConfigureAwait(false)) is { } raw ? JsonSerializer.Deserialize<AuditCache>(raw, Json.Options) ?? new() : new AuditCache();
        if (cache.Engine != AuditCache.CurrentEngine)
        {
            cache = new AuditCache { LastDeep = cache.LastDeep };
        }
        var previous = await store.GetLatestFindingsAsync(project.Id, ct).ConfigureAwait(false);

        var tracked = await TrackedFilesAsync(dir, ct).ConfigureAwait(false);
        var changed = new HashSet<string>(StringComparer.Ordinal);
        var newCache = new Dictionary<string, FileCacheEntry>(StringComparer.Ordinal);
        foreach (var rel in tracked)
        {
            var info = new FileInfo(Path.Combine(dir, rel));
            if (!info.Exists)
            {
                continue;
            }
            if (cache.Files.TryGetValue(rel, out var old) && old.Size == info.Length && old.Ticks == info.LastWriteTimeUtc.Ticks && !deep)
            {
                newCache[rel] = old;
                continue;
            }
            var hash = info.Length < 5_000_000 ? Hashing.Sha256(await File.ReadAllBytesAsync(info.FullName, ct).ConfigureAwait(false)) : $"size:{info.Length}";
            newCache[rel] = new FileCacheEntry { Size = info.Length, Ticks = info.LastWriteTimeUtc.Ticks, Hash = hash };
            if (deep || !cache.Files.TryGetValue(rel, out var prior) || prior.Hash != hash)
            {
                changed.Add(rel);
            }
        }
        var removed = cache.Files.Keys.Where(k => !newCache.ContainsKey(k)).ToHashSet(StringComparer.Ordinal);

        var stack = ProjectRegistry.DetectStack(dir);
        var status = new Dictionary<AuditCategory, MeasureStatus>();
        var notes = new Dictionary<AuditCategory, string>();
        var findings = new List<Finding>();
        bool Wanted(AuditCategory c) => options.Only is null || options.Only.Contains(c);
        void Measured(AuditCategory c, string note)
        {
            status[c] = MeasureStatus.Measured;
            notes[c] = note;
        }
        void NotMeasured(AuditCategory c, string note)
        {
            status[c] = MeasureStatus.NotMeasured;
            notes[c] = note;
        }
        void NotApplicable(AuditCategory c, string note)
        {
            status[c] = MeasureStatus.NotApplicable;
            notes[c] = note;
        }

        var fileScoped = new HashSet<AuditCategory> { AuditCategory.Security, AuditCategory.Quality, AuditCategory.Ai };
        var scanSet = deep ? tracked.ToHashSet(StringComparer.Ordinal) : changed;
        foreach (var carried in previous.Select(p => p.Finding).Where(f => fileScoped.Contains(f.Category) && f.Local.Length > 0 && !scanSet.Contains(f.Local) && !removed.Contains(f.Local) && newCache.ContainsKey(f.Local)))
        {
            if (Wanted(carried.Category))
            {
                findings.Add(carried);
            }
        }

        if (Wanted(AuditCategory.Documentation))
        {
            findings.AddRange(DocumentationFindings(dir, project));
            Measured(AuditCategory.Documentation, "README, CLAUDE.md and framework version");
        }
        if (Wanted(AuditCategory.Security))
        {
            findings.AddRange(await SecurityFindingsAsync(dir, tracked, scanSet, ct).ConfigureAwait(false));
            Measured(AuditCategory.Security, $"static scan for secrets and sensitive files in {Plural.Count(scanSet.Count, "changed file")}; no SAST/DAST");
        }
        if (Wanted(AuditCategory.Quality))
        {
            findings.AddRange(await QualityFindingsAsync(dir, tracked, scanSet, newCache, ct).ConfigureAwait(false));
            Measured(AuditCategory.Quality, "TODO/FIXME, large files, duplicates, CI");
        }
        if (Wanted(AuditCategory.Tests))
        {
            var (testFindings, note, measured) = TestFindings(tracked);
            findings.AddRange(testFindings);
            if (measured) Measured(AuditCategory.Tests, note); else NotApplicable(AuditCategory.Tests, note);
        }
        if (Wanted(AuditCategory.Dependencies))
        {
            var depFiles = tracked.Where(IsDependencyManifest).ToList();
            var depHash = Hashing.Sha256(string.Join("|", depFiles.Select(f => f + ":" + (newCache.TryGetValue(f, out var e) ? e.Hash : ""))));
            var fresh = cache.DependencyHash == depHash && cache.DependencyCheckedAt is { } at && clock.Now - at < DependencyTtl;
            if (depFiles.Count == 0)
            {
                NotApplicable(AuditCategory.Dependencies, "no dependency manifest");
            }
            else if (fresh && !deep)
            {
                findings.AddRange(previous.Select(p => p.Finding).Where(f => f.Category == AuditCategory.Dependencies));
                Measured(AuditCategory.Dependencies, $"reused from {cache.DependencyCheckedAt:yyyy-MM-dd} (manifests unchanged)");
            }
            else
            {
                var (depFindings, note, measured) = await DependencyFindingsAsync(dir, stack, project.Entry.Audit, ct).ConfigureAwait(false);
                findings.AddRange(depFindings);
                if (measured)
                {
                    Measured(AuditCategory.Dependencies, note);
                    cache.DependencyHash = depHash;
                    cache.DependencyCheckedAt = clock.Now;
                }
                else
                {
                    NotMeasured(AuditCategory.Dependencies, note);
                }
            }
        }
        if (Wanted(AuditCategory.Architecture))
        {
            var (archFindings, note, measured) = ArchitectureFindings(dir, tracked, stack);
            findings.AddRange(archFindings);
            if (measured) Measured(AuditCategory.Architecture, note); else NotMeasured(AuditCategory.Architecture, note);
        }
        if (Wanted(AuditCategory.Infrastructure))
        {
            var docker = tracked.Where(f => Regex.IsMatch(Path.GetFileName(f), @"^Dockerfile", RegexOptions.IgnoreCase)).ToList();
            if (docker.Count == 0)
            {
                NotApplicable(AuditCategory.Infrastructure, "no Dockerfile/IaC");
            }
            else
            {
                findings.AddRange(DockerFindings(dir, docker));
                Measured(AuditCategory.Infrastructure, "Dockerfile: pinned tag and HEALTHCHECK; no production resource measurement");
            }
        }
        if (Wanted(AuditCategory.Performance))
        {
            var (perf, note, measured) = await PerformanceFindingsAsync(project.Id, ct).ConfigureAwait(false);
            findings.AddRange(perf);
            if (measured) Measured(AuditCategory.Performance, note); else NotMeasured(AuditCategory.Performance, note);
        }
        var hasUi = stack.Frameworks.Any(f => f is "react" or "nextjs" or "angular" or "vue" or "react-native" or "dotnet-desktop" or "desktop-web");
        foreach (var category in new[] { AuditCategory.UiUx, AuditCategory.Accessibility })
        {
            if (!Wanted(category))
            {
                continue;
            }
            var imported = previous.Select(p => p.Finding).Where(f => f.Category == category && f.Rule.StartsWith("agent:", StringComparison.Ordinal)).ToList();
            findings.AddRange(imported);
            if (!hasUi) NotApplicable(category, "project has no UI");
            else if (imported.Count > 0) Measured(category, "findings imported from an agent, with evidence");
            else NotMeasured(category, "needs real navigation (Playwright/UI Automation) by the visual-qa agent; import with `aet audit import`");
        }
        if (Wanted(AuditCategory.Ai))
        {
            if (!stack.Signals.Contains("ai"))
            {
                NotApplicable(AuditCategory.Ai, "project has no AI");
            }
            else
            {
                findings.AddRange(await AiFindingsAsync(dir, scanSet, ct).ConfigureAwait(false));
                Measured(AuditCategory.Ai, "models pinned in code; cost/latency only with project telemetry");
            }
        }

        var unique = findings.GroupBy(f => f.Key).Select(g => g.First()).ToList();
        var autoFixed = new List<string>();
        var registered = new List<string>();
        var stored = new List<(Finding, string)>();
        foreach (var finding in unique)
        {
            var state = "open";
            if (finding.Class == FindingClass.AutoFix && options.ApplyAutoFix)
            {
                var outcome = await ApplyAutoFixAsync(project, finding, ct).ConfigureAwait(false);
                if (outcome is not null)
                {
                    autoFixed.Add($"{finding.Title}: {outcome}");
                    state = "autofixed";
                }
            }
            if (state == "open" && options.RegisterBacklog && finding.Class != FindingClass.AutoFix && finding.Priority is "P1" or "P2" or "P3")
            {
                var change = pending.Add(project, new PendingEntry(finding.Title, finding.Priority, finding.Local.Length > 0 ? finding.Local : ".", finding.Evidence,
                    finding.Category.ToString(), finding.Class == FindingClass.Authorization ? "needs owner approval (APPROVE)" : null, finding.Evidence, finding.Fix,
                    $"{options.Mode} audit {runId}"));
                registered.Add($"{change.Id} ({change.Status})");
                state = finding.Class == FindingClass.Authorization ? "authorization" : "backlog";
            }
            stored.Add((finding, state));
        }

        var remaining = stored.Where(s => s.Item2 != "autofixed").Select(s => s.Item1).ToList();
        var health = HealthScore.Compute(status, remaining, Weights);
        var summary = $"{Plural.Count(unique.Count, "finding")}: {autoFixed.Count} auto-fix, {remaining.Count(f => f.Class == FindingClass.Backlog)} backlog, {remaining.Count(f => f.Class == FindingClass.Authorization)} approval";
        await store.FinishAuditAsync(runId, "succeeded", stored, summary, ct).ConfigureAwait(false);
        await store.AddHealthAsync(project.Id, new HealthPoint(clock.Now, health.Score, health.Coverage, JsonSerializer.Serialize(health.Categories, Json.Options)), ct).ConfigureAwait(false);
        if (deep)
        {
            cache.LastDeep = clock.Now;
        }
        cache.Files = newCache;
        cache.Engine = AuditCache.CurrentEngine;
        await store.SetValueAsync(cacheKey, JsonSerializer.Serialize(cache, Json.Options), ct).ConfigureAwait(false);
        var st = await store.GetProjectStateAsync(project.Id, ct).ConfigureAwait(false) ?? new ProjectState(project.Id, null, null, "registered", null, null, null, null, null, null, null);
        await store.UpsertProjectStateAsync(st with { LastAudit = clock.Now, Health = health.Score, HealthCoverage = health.Coverage }, ct).ConfigureAwait(false);
        await store.AddActivityAsync(new Activity(clock.Now, "audit", $"{options.Mode} audit: {summary}; health {health.Display}", project.Id,
            remaining.Any(f => f.Priority == "P1") ? "error" : "info"), ct).ConfigureAwait(false);
        return new AuditReport(project.Id, runId, options.Mode, unique, health, notes, changed.Count, scanSet.Count, autoFixed, registered, clock.Now - started);
    }

    private async Task<string?> ApplyAutoFixAsync(RegisteredProject project, Finding finding, CancellationToken ct)
    {
        if (finding.Fix == "aet:sync")
        {
            var result = await sync.SyncAsync(project.Id, null, false, false, false, null, ct).ConfigureAwait(false);
            return result.FirstOrDefault()?.Status is "updated" or "unchanged" ? "framework synced" : null;
        }
        if (finding.Fix is null || project.Entry.Audit.AutoFix == "off")
        {
            return null;
        }
        var outcome = await fixer.RunAsync(project, finding.Title, [finding.Fix], ct).ConfigureAwait(false);
        return outcome.Applied ? outcome.Summary : null;
    }

    public async Task<int> ImportFindingsAsync(RegisteredProject project, string file, CancellationToken ct)
    {
        var node = JsonNode.Parse(await File.ReadAllTextAsync(file, ct).ConfigureAwait(false))?.AsArray() ?? throw new InvalidOperationException("file must be a JSON array of findings");
        var findings = new List<(Finding, string)>();
        foreach (var item in node)
        {
            var evidence = item?["evidence"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(evidence))
            {
                throw new InvalidOperationException("a finding without evidence is not accepted");
            }
            var category = Enum.Parse<AuditCategory>(item!["category"]!.GetValue<string>(), true);
            findings.Add((new Finding("agent:" + (item["rule"]?.GetValue<string>() ?? "review"), category, item["priority"]?.GetValue<string>() ?? "P3", FindingClass.Backlog,
                item["title"]!.GetValue<string>(), item["local"]?.GetValue<string>() ?? "", evidence, item["fix"]?.GetValue<string>()), "open"));
        }
        var runId = await store.StartAuditAsync(project.Id, "import", clock.Now, ct).ConfigureAwait(false);
        var previous = await store.GetLatestFindingsAsync(project.Id, ct).ConfigureAwait(false);
        var merged = previous.Select(p => (p.Finding, p.Status)).Where(p => findings.All(f => f.Item1.Key != p.Finding.Key)).Concat(findings).ToList();
        await store.FinishAuditAsync(runId, "succeeded", merged, $"{Plural.Count(findings.Count, "finding")} imported from an agent", ct).ConfigureAwait(false);
        foreach (var (finding, _) in findings.Where(f => f.Item1.Priority is "P1" or "P2" or "P3"))
        {
            pending.Add(project, new PendingEntry(finding.Title, finding.Priority, finding.Local.Length > 0 ? finding.Local : ".", finding.Evidence, finding.Category.ToString(),
                null, finding.Evidence, finding.Fix, "agent audit"));
        }
        return findings.Count;
    }

    private async Task<IReadOnlyList<string>> TrackedFilesAsync(string dir, CancellationToken ct)
    {
        var git = await runner.RunAsync("git", ["-C", dir, "ls-files", "-z", "--cached", "--others", "--exclude-standard"], dir, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        if (git.Ok)
        {
            return git.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(f => f.Replace('\\', '/')).ToList();
        }
        return OwnFiles(dir).Select(f => Files.Posix(Path.GetRelativePath(dir, f))).ToList();
    }

    // A workspace without git holds other repositories and hub projects; each is audited on its own, with its own
    // ignore rules, so their files (secrets in ignored .env included) are not this project's findings.
    private static IEnumerable<string> OwnFiles(string root)
    {
        var nested = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool InsideOther(string? d)
        {
            if (d is null || string.Equals(Path.TrimEndingDirectorySeparator(d), Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (!nested.TryGetValue(d, out var inside))
            {
                inside = Path.Exists(Path.Combine(d, ".git")) || File.Exists(Path.Combine(d, ".claude", "ai-engine.json")) || InsideOther(Path.GetDirectoryName(d));
                nested[d] = inside;
            }
            return inside;
        }
        return Files.Walk(root).Where(f => !InsideOther(Path.GetDirectoryName(f)));
    }

    private static bool IsText(string rel) => TextExtensions.Contains(Path.GetExtension(rel).ToLowerInvariant()) || Path.GetFileName(rel).StartsWith(".env", StringComparison.Ordinal) || Path.GetFileName(rel).StartsWith("Dockerfile", StringComparison.Ordinal);

    private static bool IsDependencyManifest(string rel) => Regex.IsMatch(Path.GetFileName(rel), @"^(package\.json|package-lock\.json|pnpm-lock\.yaml|yarn\.lock|.*\.csproj|Directory\.Packages\.props|packages\.lock\.json|go\.mod|go\.sum|pyproject\.toml|requirements\.txt|uv\.lock)$", RegexOptions.IgnoreCase);

    private static IEnumerable<Finding> DocumentationFindings(string dir, RegisteredProject project)
    {
        if (!File.Exists(Path.Combine(dir, "README.md")))
        {
            yield return new Finding("doc-readme", AuditCategory.Documentation, "P4", FindingClass.Backlog, "README.md missing", "README.md", "file does not exist at the root");
        }
        if (!File.Exists(Path.Combine(dir, "run.cmd")))
        {
            yield return new Finding("run-cmd-missing", AuditCategory.Documentation, "P3", FindingClass.Backlog, "run.cmd missing", "run.cmd",
                "file does not exist at the root", "create a run.cmd that builds and opens or starts the project");
        }
        var manifest = ProjectInstaller.ReadManifest(dir);
        if (manifest is null || !File.Exists(Path.Combine(dir, "CLAUDE.md")))
        {
            yield return new Finding("framework-missing", AuditCategory.Documentation, "P3", FindingClass.AutoFix, "Project has no AI Engine Tools integration", ProjectInstaller.ManifestPath,
                ".claude/ai-engine.json manifest or CLAUDE.md missing", "aet:sync");
        }
        else if (ProjectInstaller.Drift(dir).Any(d => d.State == "missing"))
        {
            yield return new Finding("framework-drift", AuditCategory.Documentation, "P3", FindingClass.AutoFix, "Framework-managed file missing", ProjectInstaller.ManifestPath,
                "recorded hash has no matching file", "aet:sync");
        }
        var claude = Files.ReadOrNull(Path.Combine(dir, "CLAUDE.md"));
        if (claude is not null && Regex.IsMatch(claude, @"^- (Build|Tests|Testes|Lint):\s*$", RegexOptions.Multiline))
        {
            yield return new Finding("doc-commands", AuditCategory.Documentation, "P4", FindingClass.Backlog, "CLAUDE.md has no build/test commands", "CLAUDE.md",
                "Commands section still has the template\'s empty fields");
        }
        _ = project;
    }

    private static async Task<IEnumerable<Finding>> SecurityFindingsAsync(string dir, IReadOnlyList<string> tracked, IReadOnlySet<string> scan, CancellationToken ct)
    {
        var list = new List<Finding>();
        foreach (var rel in tracked.Where(SecretScanner.IsSecretFileName))
        {
            if (SecretScanner.HasOnlyPublicContent(Files.ReadOrNull(Path.Combine(dir, rel))))
            {
                continue;
            }
            list.Add(new Finding("secret-file-tracked", AuditCategory.Security, "P1", FindingClass.Authorization, $"Credential file is tracked: {Path.GetFileName(rel)}", rel,
                "file with a credential name is in the git index or not ignored", "remove it from git, rotate the credential and ignore the file"));
        }
        foreach (var rel in scan.Where(IsText))
        {
            var full = Path.Combine(dir, rel);
            if (!File.Exists(full) || new FileInfo(full).Length > 1_000_000)
            {
                continue;
            }
            var hits = SecretScanner.Scan(await File.ReadAllTextAsync(full, ct).ConfigureAwait(false));
            if (hits.Count > 0 && (SecretScanner.IsTestPath(rel) || SecretScanner.IsDocumentationPath(rel)))
            {
                var (rule, where) = SecretScanner.IsTestPath(rel) ? ("secret-in-test", "test") : ("secret-in-docs", "documentation");
                list.Add(new Finding(rule, AuditCategory.Security, "P3", FindingClass.Backlog, $"Secret-like value in {where}: {Path.GetFileName(rel)}", rel,
                    $"{string.Join(", ", hits.Select(h => $"{h.Kind} line {h.Line}").Take(5))} (value omitted)", "confirm it is a dummy value and mark the line with aiet:allow-secret"));
            }
            else if (hits.Count > 0)
            {
                list.Add(new Finding("secret-in-file", AuditCategory.Security, "P1", FindingClass.Authorization, $"Possible secret in {Path.GetFileName(rel)}", rel,
                    $"{string.Join(", ", hits.Select(h => $"{h.Kind} line {h.Line}").Take(5))} (value omitted)", "confirm, rotate the credential and move it to a vault/variable"));
            }
        }
        return list;
    }

    private static async Task<IEnumerable<Finding>> QualityFindingsAsync(string dir, IReadOnlyList<string> tracked, IReadOnlySet<string> scan, Dictionary<string, FileCacheEntry> cache, CancellationToken ct)
    {
        var list = new List<Finding>();
        foreach (var rel in scan.Where(r => SourceExtensions.Contains(Path.GetExtension(r).ToLowerInvariant())))
        {
            var full = Path.Combine(dir, rel);
            if (!File.Exists(full) || new FileInfo(full).Length > 2_000_000)
            {
                continue;
            }
            var lines = await File.ReadAllLinesAsync(full, ct).ConfigureAwait(false);
            if (lines.Length > 1500)
            {
                list.Add(new Finding("large-file", AuditCategory.Quality, "P4", FindingClass.Backlog, $"File with {lines.Length} lines", rel, $"{lines.Length} lines (limit 1500)"));
            }
            var markers = lines.Count(l => TodoMarker().IsMatch(l));
            if (markers >= 10)
            {
                list.Add(new Finding("todo-markers", AuditCategory.Quality, "P4", FindingClass.Backlog, $"{markers} TODO/FIXME markers", rel, $"{markers} occurrences"));
            }
        }
        if (!tracked.Any(t => t.StartsWith(".github/workflows/", StringComparison.Ordinal) || t is ".gitlab-ci.yml" or "azure-pipelines.yml" || t.StartsWith("scripts/ci", StringComparison.Ordinal)))
        {
            list.Add(new Finding("no-ci", AuditCategory.Quality, "P3", FindingClass.Backlog, "No versioned CI pipeline", ".github/workflows", "no CI workflow found in tracked files"));
        }
        var duplicates = cache.Where(kv => kv.Value.Size > 2048 && SourceExtensions.Contains(Path.GetExtension(kv.Key).ToLowerInvariant()))
            .GroupBy(kv => kv.Value.Hash).Where(g => g.Count() > 1).ToList();
        if (duplicates.Count > 0)
        {
            list.Add(new Finding("duplicate-files", AuditCategory.Quality, "P4", FindingClass.Backlog, $"{Plural.Count(duplicates.Count, "group")} of identical source files", duplicates[0].First().Key,
                string.Join("; ", duplicates.Take(3).Select(g => string.Join(" = ", g.Select(x => x.Key).Take(3))))));
        }
        return list;
    }

    private static (IEnumerable<Finding>, string, bool) TestFindings(IReadOnlyList<string> tracked)
    {
        var sources = tracked.Count(t => SourceExtensions.Contains(Path.GetExtension(t).ToLowerInvariant()));
        if (sources == 0)
        {
            return ([], "no source code", false);
        }
        var tests = tracked.Count(t => TestFile().IsMatch(t));
        var list = new List<Finding>();
        if (tests == 0)
        {
            list.Add(new Finding("no-tests", AuditCategory.Tests, "P2", FindingClass.Backlog, "No automated tests", "tests", $"0 test files for {sources} source files"));
        }
        else if ((double)tests / sources < 0.08)
        {
            list.Add(new Finding("few-tests", AuditCategory.Tests, "P3", FindingClass.Backlog, "Few tests relative to the code", "tests",
                string.Create(CultureInfo.InvariantCulture, $"{tests} test files / {sources} source files ({(double)tests / sources:P0})")));
        }
        return (list, $"{Plural.Count(tests, "test file")}, {Plural.Count(sources, "source file")}; coverage not measured", true);
    }

    private async Task<(IEnumerable<Finding>, string, bool)> DependencyFindingsAsync(string dir, StackInfo stack, AuditPolicy policy, CancellationToken ct)
    {
        var list = new List<Finding>();
        var measured = new List<string>();
        var failed = new List<string>();
        if (File.Exists(Path.Combine(dir, "package.json")))
        {
            var outdated = await runner.RunAsync("npm", ["outdated", "--json"], dir, TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);
            if (!outdated.TimedOut && outdated.StdOut.TrimStart().StartsWith('{'))
            {
                measured.Add("npm outdated");
                var minor = new List<string>();
                foreach (var (name, info) in JsonNode.Parse(outdated.StdOut)!.AsObject())
                {
                    var current = info?["current"]?.GetValue<string>() ?? info?["wanted"]?.GetValue<string>() ?? "";
                    var latest = info?["latest"]?.GetValue<string>() ?? "";
                    var kind = VersionDelta.Classify(current, latest);
                    if (kind == UpdateKind.Major)
                    {
                        list.Add(new Finding("dep-major", AuditCategory.Dependencies, "P3", FindingClass.Backlog, $"{name}: major available ({current} → {latest})", "package.json",
                            $"npm outdated: {name} {current} → {latest}", "review breaking changes before updating"));
                    }
                    else if (kind is UpdateKind.Minor or UpdateKind.Patch)
                    {
                        minor.Add($"{name}@{latest}");
                    }
                }
                if (minor.Count > 0)
                {
                    var allowed = policy.AutoUpdate is "patch" or "minor";
                    list.Add(new Finding("dep-minor", AuditCategory.Dependencies, "P4", allowed ? FindingClass.AutoFix : FindingClass.Backlog, $"{Plural.Count(minor.Count, "npm package")} with patch/minor updates",
                        "package.json", string.Join(", ", minor.Take(10)), allowed ? "npm install " + string.Join(' ', minor) : null));
                }
            }
            else
            {
                failed.Add($"npm outdated ({FirstLine(outdated.StdErr)})");
            }
            var audit = await runner.RunAsync("npm", ["audit", "--json", "--omit=dev"], dir, TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);
            if (!audit.TimedOut && audit.StdOut.TrimStart().StartsWith('{'))
            {
                measured.Add("npm audit");
                var v = JsonNode.Parse(audit.StdOut)?["metadata"]?["vulnerabilities"];
                int N(string k) => v?[k]?.GetValue<int>() ?? 0;
                if (N("critical") + N("high") > 0)
                {
                    list.Add(new Finding("dep-vuln", AuditCategory.Dependencies, N("critical") > 0 ? "P1" : "P2", FindingClass.Backlog, $"npm vulnerabilities: {N("critical")} critical, {N("high")} high",
                        "package.json", $"npm audit: critical={N("critical")} high={N("high")} moderate={N("moderate")}", "npm audit fix on an isolated branch + tests"));
                }
            }
            else
            {
                failed.Add($"npm audit ({FirstLine(audit.StdErr)})");
            }
        }
        if (stack.Languages.Contains("csharp"))
        {
            var target = Directory.EnumerateFiles(dir, "*.sln*").FirstOrDefault() ?? Directory.EnumerateFiles(dir, "*.csproj", SearchOption.AllDirectories).FirstOrDefault();
            if (target is not null)
            {
                var outdated = await runner.RunAsync("dotnet", ["list", target, "package", "--outdated", "--format", "json"], dir, TimeSpan.FromMinutes(4), ct).ConfigureAwait(false);
                if (DotnetProblem(outdated) is { } problem)
                {
                    failed.Add($"dotnet list --outdated: {problem}");
                }
                else if (outdated.StdOut.TrimStart().StartsWith('{'))
                {
                    measured.Add("dotnet list --outdated");
                    var minor = new HashSet<string>(StringComparer.Ordinal);
                    var updates = new List<DotnetPackage>();
                    foreach (var pkg in DotnetPackages(outdated.StdOut, dir))
                    {
                        var kind = VersionDelta.Classify(pkg.Resolved, pkg.Latest);
                        if (kind == UpdateKind.Major)
                        {
                            list.Add(new Finding("dep-major", AuditCategory.Dependencies, "P3", FindingClass.Backlog, $"{pkg.Id}: major available ({pkg.Resolved} → {pkg.Latest})", pkg.Project,
                                $"dotnet list package --outdated: {pkg.Id} {pkg.Resolved} → {pkg.Latest}", "review breaking changes before updating"));
                        }
                        else if (kind is UpdateKind.Minor or UpdateKind.Patch)
                        {
                            minor.Add($"{pkg.Id} {pkg.Latest}");
                            if (policy.AutoUpdate == "minor" || (policy.AutoUpdate == "patch" && kind == UpdateKind.Patch))
                            {
                                updates.Add(pkg);
                            }
                        }
                    }
                    if (minor.Count > 0)
                    {
                        var fix = updates.Count > 0
                            ? string.Join(" && ", updates.DistinctBy(p => (p.Project, p.Id)).Select(p => $"dotnet add \"{p.Project}\" package {p.Id} --version {p.Latest}"))
                            : null;
                        list.Add(new Finding("dep-minor-nuget", AuditCategory.Dependencies, "P4", fix is null ? FindingClass.Backlog : FindingClass.AutoFix, $"{Plural.Count(minor.Count, "NuGet package")} with patch/minor updates", Path.GetFileName(target),
                            string.Join(", ", minor.Take(10)), fix));
                    }
                }
                else
                {
                    failed.Add($"dotnet list --outdated ({FirstLine(outdated.StdErr + outdated.StdOut)})");
                }
                var vulnerable = await runner.RunAsync("dotnet", ["list", target, "package", "--vulnerable", "--include-transitive", "--format", "json"], dir, TimeSpan.FromMinutes(4), ct).ConfigureAwait(false);
                if (DotnetProblem(vulnerable) is { } problem2)
                {
                    failed.Add($"dotnet list --vulnerable: {problem2}");
                }
                else if (vulnerable.StdOut.TrimStart().StartsWith('{'))
                {
                    measured.Add("dotnet list --vulnerable");
                    var severities = Regex.Matches(vulnerable.StdOut, "\"severity\"\\s*:\\s*\"(\\w+)\"").Select(m => m.Groups[1].Value.ToLowerInvariant()).ToList();
                    var critical = severities.Count(s => s == "critical");
                    var high = severities.Count(s => s == "high");
                    if (critical + high > 0)
                    {
                        list.Add(new Finding("dep-vuln-nuget", AuditCategory.Dependencies, critical > 0 ? "P1" : "P2", FindingClass.Backlog, $"NuGet vulnerabilities: {critical} critical, {high} high",
                            Path.GetFileName(target), $"dotnet list package --vulnerable: {severities.Count} advisory(ies)", "update the affected package on an isolated branch + tests"));
                    }
                }
                else
                {
                    failed.Add($"dotnet list --vulnerable ({FirstLine(vulnerable.StdErr + vulnerable.StdOut)})");
                }
            }
        }
        if (File.Exists(Path.Combine(dir, "go.mod")) && await TryRunAsync("go", ["list", "-m", "-u", "-json", "all"], dir, TimeSpan.FromMinutes(3), ct).ConfigureAwait(false) is { } go)
        {
            if (go.Ok)
            {
                measured.Add("go list -m -u");
                var minor = new List<string>();
                var updates = new List<string>();
                foreach (var (path, current, latest) in GoUpdates(go.StdOut))
                {
                    var kind = VersionDelta.Classify(current.TrimStart('v'), latest.TrimStart('v'));
                    if (kind == UpdateKind.Major)
                    {
                        list.Add(new Finding("dep-major", AuditCategory.Dependencies, "P3", FindingClass.Backlog, $"{path}: major available", "go.mod", $"{current} → {latest}"));
                    }
                    else if (kind is UpdateKind.Minor or UpdateKind.Patch)
                    {
                        minor.Add($"{path} {latest}");
                        if (AutoUpdateAllows(policy, kind))
                        {
                            updates.Add($"go get {path}@{latest}");
                        }
                    }
                }
                if (minor.Count > 0)
                {
                    var fix = updates.Count > 0 ? string.Join(" && ", updates.Append("go mod tidy")) : null;
                    list.Add(new Finding("dep-minor-go", AuditCategory.Dependencies, "P4", fix is null ? FindingClass.Backlog : FindingClass.AutoFix, $"{Plural.Count(minor.Count, "Go module")} with patch/minor updates",
                        "go.mod", string.Join(", ", minor.Take(10)), fix));
                }
            }
            else
            {
                failed.Add($"go list ({FirstLine(go.StdErr)})");
            }
        }
        if (File.Exists(Path.Combine(dir, "pyproject.toml")) && File.Exists(Path.Combine(dir, "uv.lock")) && Directory.Exists(Path.Combine(dir, ".venv"))
            && await TryRunAsync("uv", ["pip", "list", "--outdated", "--format", "json"], dir, TimeSpan.FromMinutes(3), ct).ConfigureAwait(false) is { } uv)
        {
            if (!uv.TimedOut && uv.StdOut.TrimStart().StartsWith('['))
            {
                measured.Add("uv pip list --outdated");
                var minor = new List<string>();
                var updates = new List<string>();
                var direct = PythonDirectDependencies(File.ReadAllText(Path.Combine(dir, "pyproject.toml")));
                foreach (var pkg in JsonNode.Parse(uv.StdOut)!.AsArray())
                {
                    var name = pkg?["name"]?.GetValue<string>() ?? "";
                    if (!direct.Contains(NormalizePythonName(name)))
                    {
                        continue;
                    }
                    var current = pkg?["version"]?.GetValue<string>() ?? "";
                    var latest = pkg?["latest_version"]?.GetValue<string>() ?? "";
                    var kind = VersionDelta.Classify(current, latest);
                    if (kind == UpdateKind.Major)
                    {
                        list.Add(new Finding("dep-major", AuditCategory.Dependencies, "P3", FindingClass.Backlog, $"{name}: major available ({current} → {latest})", "pyproject.toml",
                            $"uv pip list --outdated: {name} {current} → {latest}", "review breaking changes before updating"));
                    }
                    else if (kind is UpdateKind.Minor or UpdateKind.Patch)
                    {
                        minor.Add($"{name}=={latest}");
                        if (AutoUpdateAllows(policy, kind))
                        {
                            updates.Add($"--upgrade-package {name}=={latest}");
                        }
                    }
                }
                if (minor.Count > 0)
                {
                    var fix = updates.Count > 0 ? $"uv lock {string.Join(' ', updates)} && uv sync" : null;
                    list.Add(new Finding("dep-minor-python", AuditCategory.Dependencies, "P4", fix is null ? FindingClass.Backlog : FindingClass.AutoFix, $"{Plural.Count(minor.Count, "Python package")} with patch/minor updates",
                        "pyproject.toml", string.Join(", ", minor.Take(10)), fix));
                }
            }
            else
            {
                failed.Add($"uv pip list --outdated ({FirstLine(uv.StdErr + uv.StdOut)})");
            }
        }
        var note = measured.Count > 0 ? $"measured by {string.Join(", ", measured)}" + (failed.Count > 0 ? $"; failed: {string.Join(", ", failed)}" : "") : $"not measured: {string.Join(", ", failed.DefaultIfEmpty("no applicable tool"))}";
        return (list, note, measured.Count > 0);
    }

    private static bool AutoUpdateAllows(AuditPolicy policy, UpdateKind kind) =>
        policy.AutoUpdate == "minor" || (policy.AutoUpdate == "patch" && kind == UpdateKind.Patch);

    // A missing tool means the ecosystem is not measurable here, not that the audit failed.
    private async Task<ProcessResult?> TryRunAsync(string fileName, IReadOnlyList<string> args, string dir, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            return await runner.RunAsync(fileName, args, dir, timeout, ct).ConfigureAwait(false);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static string NormalizePythonName(string name) => Regex.Replace(name, "[-_.]+", "-").ToLowerInvariant();

    // uv pip list reports transitive packages too; only names declared in pyproject.toml are actionable.
    private static HashSet<string> PythonDirectDependencies(string toml)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var section = "";
        foreach (Match m in Regex.Matches(toml, @"^\s*\[([^\[\]]+)\]\s*$|^\s*([A-Za-z0-9_.-]+)\s*=\s*\[", RegexOptions.Multiline))
        {
            if (m.Groups[1].Success)
            {
                section = m.Groups[1].Value.Trim();
                continue;
            }
            var key = m.Groups[2].Value;
            if (!(section == "project" && key == "dependencies") && section != "dependency-groups" && !(section == "tool.uv" && key == "dev-dependencies"))
            {
                continue;
            }
            foreach (var item in TomlStrings(toml, m.Index + m.Length))
            {
                var name = Regex.Match(item, "^[A-Za-z0-9][A-Za-z0-9._-]*");
                if (name.Success)
                {
                    names.Add(NormalizePythonName(name.Value));
                }
            }
        }
        return names;
    }

    // Quote-aware so extras such as "uvicorn[standard]" do not end the array early.
    private static IEnumerable<string> TomlStrings(string toml, int start)
    {
        var depth = 1;
        for (var i = start; i < toml.Length && depth > 0; i++)
        {
            switch (toml[i])
            {
                case '[':
                    depth++;
                    break;
                case ']':
                    depth--;
                    break;
                case '"' or '\'':
                    var end = toml.IndexOf(toml[i], i + 1);
                    if (end < 0)
                    {
                        yield break;
                    }
                    yield return toml[(i + 1)..end];
                    i = end;
                    break;
            }
        }
    }

    // go list -m -json prints concatenated objects, not an array; top-level objects start at column 0.
    private static List<(string Path, string Current, string Latest)> GoUpdates(string output)
    {
        var result = new List<(string, string, string)>();
        foreach (var chunk in Regex.Split(output.Trim(), @"\r?\n(?=\{)"))
        {
            var module = JsonNode.Parse(chunk);
            if (module?["Main"]?.GetValue<bool>() == true || module?["Indirect"]?.GetValue<bool>() == true || module?["Update"] is not { } update)
            {
                continue;
            }
            result.Add((module["Path"]?.GetValue<string>() ?? "", module["Version"]?.GetValue<string>() ?? "", update["Version"]?.GetValue<string>() ?? ""));
        }
        return result;
    }

    // dotnet list returns JSON with a "problems" array (e.g. assets file missing before restore) and a non-zero exit.
    private static string? DotnetProblem(ProcessResult result)
    {
        if (!result.StdOut.TrimStart().StartsWith('{'))
        {
            return result.Ok ? null : FirstLine(result.StdErr + result.StdOut);
        }
        try
        {
            var problems = JsonNode.Parse(result.StdOut)?["problems"]?.AsArray();
            return problems is { Count: > 0 } ? (problems[0]?["text"]?.GetValue<string>() ?? "problem not described") + " (run dotnet restore)" : null;
        }
        catch (JsonException)
        {
            return "invalid JSON output";
        }
    }

    private sealed record DotnetPackage(string Project, string Id, string Resolved, string Latest);

    // The fix runs inside a worktree, so the project path must be relative to the repository root.
    private static IEnumerable<DotnetPackage> DotnetPackages(string json, string dir)
    {
        var root = JsonNode.Parse(json);
        foreach (var project in root?["projects"]?.AsArray() ?? [])
        {
            var full = project?["path"]?.GetValue<string>() ?? "";
            var path = Path.IsPathRooted(full) ? Path.GetRelativePath(dir, full).Replace('\\', '/') : full.Replace('\\', '/');
            foreach (var framework in project?["frameworks"]?.AsArray() ?? [])
            {
                foreach (var pkg in framework?["topLevelPackages"]?.AsArray() ?? [])
                {
                    yield return new DotnetPackage(path, pkg!["id"]!.GetValue<string>(), pkg["resolvedVersion"]?.GetValue<string>() ?? "", pkg["latestVersion"]?.GetValue<string>() ?? "");
                }
            }
        }
    }

    private static (IEnumerable<Finding>, string, bool) ArchitectureFindings(string dir, IReadOnlyList<string> tracked, StackInfo stack)
    {
        var projects = tracked.Where(t => t.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).ToList();
        var core = projects.Where(p => Regex.IsMatch(Path.GetFileNameWithoutExtension(p), @"\.(Core|Domain)$")).ToList();
        if (core.Count == 0)
        {
            return ([], "no identifiable .NET layers; architecture review needs an agent", false);
        }
        var list = new List<Finding>();
        foreach (var rel in core)
        {
            var text = Files.ReadOrNull(Path.Combine(dir, rel)) ?? "";
            foreach (Match m in Regex.Matches(text, "ProjectReference Include=\"([^\"]+)\""))
            {
                var target = Path.GetFileNameWithoutExtension(m.Groups[1].Value.Replace('\\', '/'));
                if (Regex.IsMatch(target, @"\.(Infrastructure|Desktop|Api|Web|Application|Worker)$"))
                {
                    list.Add(new Finding("layer-violation", AuditCategory.Architecture, "P2", FindingClass.Backlog, $"{Path.GetFileNameWithoutExtension(rel)} depends on {target}", rel,
                        $"ProjectReference {m.Groups[1].Value} in a domain layer", "invert the dependency (port in Core, implementation outside)"));
                }
            }
        }
        _ = stack;
        return (list, $"layer dependencies of {Plural.Count(core.Count, "domain project")}", true);
    }

    private static IEnumerable<Finding> DockerFindings(string dir, IReadOnlyList<string> dockerfiles)
    {
        foreach (var rel in dockerfiles)
        {
            var text = Files.ReadOrNull(Path.Combine(dir, rel)) ?? "";
            foreach (Match m in Regex.Matches(text, @"^FROM\s+(\S+)", RegexOptions.Multiline | RegexOptions.IgnoreCase))
            {
                var image = m.Groups[1].Value;
                if (image.Equals("scratch", StringComparison.OrdinalIgnoreCase) || image.StartsWith('$') || image.Contains('@', StringComparison.Ordinal))
                {
                    continue;
                }
                if (!image.Contains(':', StringComparison.Ordinal) || image.EndsWith(":latest", StringComparison.OrdinalIgnoreCase))
                {
                    yield return new Finding("docker-latest", AuditCategory.Infrastructure, "P3", FindingClass.Backlog, $"Base image without a pinned tag: {image}", rel, $"FROM {image}", "pin a version tag (or digest)");
                }
            }
            if (!Regex.IsMatch(text, @"^HEALTHCHECK\s", RegexOptions.Multiline | RegexOptions.IgnoreCase))
            {
                yield return new Finding("docker-healthcheck", AuditCategory.Infrastructure, "P4", FindingClass.Backlog, "Dockerfile has no HEALTHCHECK", rel, "HEALTHCHECK instruction missing");
            }
        }
    }

    private async Task<(IEnumerable<Finding>, string, bool)> PerformanceFindingsAsync(string projectId, CancellationToken ct)
    {
        var raw = await store.GetValueAsync("perf-metrics:" + projectId, ct).ConfigureAwait(false);
        var metrics = raw?.Split('\n', StringSplitOptions.RemoveEmptyEntries) ?? [];
        if (metrics.Length == 0)
        {
            return ([], "no samples (record with `aet perf record`)", false);
        }
        var list = new List<Finding>();
        foreach (var metric in metrics)
        {
            var samples = await store.GetPerfAsync(projectId, metric, 20, ct).ConfigureAwait(false);
            var regression = PerfRegression.Check(samples);
            if (regression is not null)
            {
                list.Add(new Finding("perf-regression", AuditCategory.Performance, "P2", FindingClass.Backlog, $"Performance regression: {metric}", metric, regression,
                    "investigate the commit/change between the baseline and the latest sample"));
            }
        }
        return (list, $"{Plural.Count(metrics.Length, "metric")} with history", true);
    }

    private static async Task<IEnumerable<Finding>> AiFindingsAsync(string dir, IReadOnlySet<string> scan, CancellationToken ct)
    {
        var list = new List<Finding>();
        foreach (var rel in scan.Where(r => SourceExtensions.Contains(Path.GetExtension(r).ToLowerInvariant())))
        {
            var full = Path.Combine(dir, rel);
            if (!File.Exists(full))
            {
                continue;
            }
            var text = await File.ReadAllTextAsync(full, ct).ConfigureAwait(false);
            var models = HardcodedModel().Matches(text).Select(m => m.Value).Distinct().ToList();
            if (models.Count > 0)
            {
                list.Add(new Finding("ai-hardcoded-model", AuditCategory.Ai, "P4", FindingClass.Backlog, $"Model pinned in code ({string.Join(", ", models.Take(3))})", rel,
                    $"{Plural.Count(models.Count, "literal model ID")}", "centralize model choice in configuration/routing"));
            }
        }
        return list;
    }

    private static string FirstLine(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() is { Length: > 0 } l ? (l.Length > 120 ? l[..120] : l) : "no output";

    [GeneratedRegex(@"\b(TODO|FIXME|HACK|XXX)\b")]
    private static partial Regex TodoMarker();

    [GeneratedRegex(@"(^|/)(tests?|__tests__|spec)/|\.(test|spec)\.[jt]sx?$|_test\.go$|Tests?\.cs$|test_.*\.py$", RegexOptions.IgnoreCase)]
    private static partial Regex TestFile();

    [GeneratedRegex(@"[""'](gpt-4o(-mini)?|gpt-4(\.1)?(-turbo)?|gpt-3\.5-turbo|claude-3[\w.-]*|claude-(opus|sonnet|haiku)-[\d][\w.-]*|gemini-1\.5[\w.-]*|o1(-mini|-preview)?)[""']")]
    private static partial Regex HardcodedModel();
}

public static class PerfRegression
{
    // Lower is better; regression = last sample above the median of the previous five by more than the threshold.
    public static string? Check(IReadOnlyList<PerfSample> newestFirst, double threshold = 0.2)
    {
        if (newestFirst.Count < 6)
        {
            return null;
        }
        var latest = newestFirst[0];
        var baseline = newestFirst.Skip(1).Take(5).Select(s => s.Value).Order().ToList();
        var median = baseline[2];
        if (median <= 0 || latest.Value <= median * (1 + threshold))
        {
            return null;
        }
        return string.Create(CultureInfo.InvariantCulture, $"{latest.Metric}: {latest.Value:0.##} {latest.Unit} at {latest.At:yyyy-MM-dd HH:mm} vs median {median:0.##} {latest.Unit} of the previous 5 (+{(latest.Value / median - 1):P0})");
    }
}
