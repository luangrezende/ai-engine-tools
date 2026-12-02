using System.Text.Json.Nodes;
using AIEngineTools.Application.Framework;
using AIEngineTools.Core.Text;

namespace AIEngineTools.Application.Sync;

public sealed class ChannelsFile
{
    public string? Stable { get; set; }
    public string? Preview { get; set; }
    public List<ChannelEvent> History { get; set; } = [];
}

public sealed record ChannelEvent(DateTimeOffset At, string Channel, string? From, string To, string Action);

public sealed class ReleaseManifest
{
    public string Version { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public string Channel { get; set; } = "preview";
    public string? Previous { get; set; }
    public Dictionary<string, string> Files { get; set; } = new(StringComparer.Ordinal);
    public List<string> Added { get; set; } = [];
    public List<string> Changed { get; set; } = [];
    public List<string> Removed { get; set; } = [];
    public Dictionary<string, string> Compatibility { get; set; } = [];
    public List<string> Evidence { get; set; } = [];
    public string? Changelog { get; set; }
}

public sealed record ReleaseResult(bool Ok, string Version, string Channel, IReadOnlyList<string> Messages, ReleaseManifest? Manifest);

// Releases are immutable snapshots of framework/ under the data folder; a channel is a pointer plus a marketplace
// directory that Claude Code reads. Swapping the directory never touches plugin copies already cached by running sessions.
public sealed class ReleaseService(HubPaths paths)
{
    public static readonly string[] Channels = ["stable", "preview", "development"];

    public ChannelsFile LoadChannels() => Json.Read<ChannelsFile>(paths.ChannelsFile) ?? new ChannelsFile();

    public static Func<string, CancellationToken, Task<(bool Ok, string Evidence)>> HookTests(IProcessRunner runner) => async (root, ct) =>
    {
        var tests = Path.Combine(root, "plugins", "engineering-core", "tests");
        if (!Directory.Exists(tests))
        {
            return (false, "hook tests missing");
        }
        var r = await runner.RunAsync("node", ["--test", Files.Posix(Path.Combine(tests, "*.test.mjs"))], root, TimeSpan.FromMinutes(5), ct).ConfigureAwait(false);
        var output = (r.StdOut + r.StdErr).Trim();
        var summary = string.Join(" ", output.Split('\n').Where(l => l.StartsWith("ℹ tests", StringComparison.Ordinal) || l.StartsWith("ℹ pass", StringComparison.Ordinal) || l.StartsWith("ℹ fail", StringComparison.Ordinal)).Select(l => l.Trim()));
        var failures = string.Join(" | ", output.Split('\n').Where(l => l.TrimStart().StartsWith('✖')).Select(l => l.Trim()).Distinct().Take(6));
        return (r.Ok, r.Ok ? "node --test ok: " + summary : $"failed ({summary}): {failures}");
    };

    public string ReleaseDir(string version) => Path.Combine(paths.Releases, version);

    public string ChannelDir(string channel) => Path.Combine(paths.Channels, channel);

    public IReadOnlyList<ReleaseManifest> ListReleases() =>
        Directory.Exists(paths.Releases)
            ? Directory.EnumerateDirectories(paths.Releases).Select(d => Json.Read<ReleaseManifest>(Path.Combine(d, "release.json"))).OfType<ReleaseManifest>()
                .OrderBy(r => SemVer.Parse(r.Version)).ToList()
            : [];

    public (string FrameworkRoot, string Version) SourceFor(string channel)
    {
        if (channel == "development")
        {
            return (paths.Framework, paths.Version);
        }
        var channels = LoadChannels();
        var version = channel == "preview" ? channels.Preview ?? channels.Stable : channels.Stable;
        if (version is null || !File.Exists(Path.Combine(ReleaseDir(version), "release.json")))
        {
            throw new InvalidOperationException($"channel {channel} has no published release; run `aet release` and `aet promote`");
        }
        return (Path.Combine(ReleaseDir(version), "framework"), version);
    }

    public static Dictionary<string, string> HashTree(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToDictionary(f => Files.Posix(Path.GetRelativePath(root, f)), f => Hashing.Sha256(File.ReadAllBytes(f)), StringComparer.Ordinal);

    // Validation, hook tests and a sandbox install must pass; a failed step leaves channels and previous releases untouched.
    public async Task<ReleaseResult> CreateAsync(Func<string, CancellationToken, Task<(bool Ok, string Evidence)>>? hookTests, CancellationToken ct)
    {
        var version = paths.Version;
        var messages = new List<string>();
        var report = FrameworkValidator.Validate(paths.Framework, version);
        if (!report.Ok)
        {
            messages.AddRange(report.Issues.Where(i => i.IsError).Select(i => $"{i.Path}: {i.Message}"));
            return new ReleaseResult(false, version, "preview", ["validation failed", .. messages], null);
        }
        var hashes = HashTree(paths.Framework);
        var existing = Json.Read<ReleaseManifest>(Path.Combine(ReleaseDir(version), "release.json"));
        if (existing is not null)
        {
            var same = existing.Files.Count == hashes.Count && existing.Files.All(kv => hashes.TryGetValue(kv.Key, out var h) && h == kv.Value);
            return same
                ? new ReleaseResult(true, version, existing.Channel, ["release already exists with the same content"], existing)
                : new ReleaseResult(false, version, "preview", [$"VERSION {version} already published with different content; bump the version (SemVer)"], null);
        }
        var previous = ListReleases().LastOrDefault();
        if (previous is not null && SemVer.Parse(version) <= SemVer.Parse(previous.Version))
        {
            return new ReleaseResult(false, version, "preview", [$"VERSION {version} is not greater than the last release {previous.Version}"], null);
        }
        var evidence = new List<string> { $"validation: 0 errors, {report.Warnings} warnings" };
        if (hookTests is not null)
        {
            var (ok, ev) = await hookTests(paths.Framework, ct).ConfigureAwait(false);
            evidence.Add($"hook tests: {ev}");
            if (!ok)
            {
                return new ReleaseResult(false, version, "preview", ["hook tests failed", ev], null);
            }
        }

        var staging = Path.Combine(paths.Releases, $".staging-{version}-{Guid.NewGuid():N}");
        try
        {
            Files.CopyDirectory(paths.Framework, Path.Combine(staging, "framework"));
            var sandbox = SandboxCheck(Path.Combine(staging, "framework"), version);
            evidence.Add($"sandbox: {sandbox}");
            var manifest = new ReleaseManifest
            {
                Version = version,
                CreatedAt = DateTimeOffset.Now,
                Channel = "preview",
                Previous = previous?.Version,
                Files = hashes,
                Added = previous is null ? [.. hashes.Keys] : hashes.Keys.Except(previous.Files.Keys).ToList(),
                Changed = previous is null ? [] : hashes.Where(kv => previous.Files.TryGetValue(kv.Key, out var h) && h != kv.Value).Select(kv => kv.Key).ToList(),
                Removed = previous is null ? [] : previous.Files.Keys.Except(hashes.Keys).ToList(),
                Compatibility = Json.Read<Dictionary<string, string>>(Path.Combine(paths.Repository, "registry", "compatibility.json")) ?? [],
                Evidence = evidence,
                Changelog = ChangelogSection(version),
            };
            Json.Write(Path.Combine(staging, "release.json"), manifest);
            Directory.CreateDirectory(paths.Releases);
            Directory.Move(staging, ReleaseDir(version));
            Point("preview", version, "release");
            messages.Add($"release {version} published to preview ({manifest.Added.Count} added, {manifest.Changed.Count} changed, {manifest.Removed.Count} removed)");
            return new ReleaseResult(true, version, "preview", messages, manifest);
        }
        catch
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, true);
            }
            throw;
        }
    }

    private static string SandboxCheck(string frameworkRoot, string version)
    {
        var sandbox = Path.Combine(Path.GetTempPath(), "aiet-sandbox-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
        try
        {
            File.WriteAllText(Path.Combine(sandbox, "package.json"), "{\"dependencies\":{\"react\":\"19.0.0\",\"next\":\"16.0.0\"}}");
            File.WriteAllText(Path.Combine(sandbox, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\"></Project>");
            var first = ProjectInstaller.Apply(sandbox, new ApplyOptions(frameworkRoot, version, "preview"));
            var second = ProjectInstaller.Apply(sandbox, new ApplyOptions(frameworkRoot, version, "preview"));
            if (second.Changed.Count != 0)
            {
                throw new InvalidOperationException($"sandbox: second apply was not idempotent ({string.Join(", ", second.Changed)})");
            }
            var drift = ProjectInstaller.Drift(sandbox).Where(d => d.State != "ok").ToList();
            if (drift.Count > 0)
            {
                throw new InvalidOperationException($"sandbox: managed files drifted ({string.Join(", ", drift.Select(d => d.Rel))})");
            }
            return $"init+sync idempotent, {first.Changed.Count} files, profiles {string.Join(",", first.Manifest.Profiles)}";
        }
        finally
        {
            Directory.Delete(sandbox, true);
        }
    }

    private string? ChangelogSection(string version)
    {
        var text = Files.ReadOrNull(Path.Combine(paths.Repository, "CHANGELOG.md"));
        if (text is null)
        {
            return null;
        }
        var start = text.IndexOf($"## {version}", StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }
        var next = text.IndexOf("\n## ", start + 3, StringComparison.Ordinal);
        return (next < 0 ? text[start..] : text[start..next]).Trim();
    }

    public ReleaseResult Promote(string version, string channel = "stable")
    {
        if (channel is not ("stable" or "preview"))
        {
            throw new ArgumentException("target channel: stable or preview");
        }
        var manifest = Json.Read<ReleaseManifest>(Path.Combine(ReleaseDir(version), "release.json")) ?? throw new InvalidOperationException($"release does not exist: {version}");
        var integrity = HashTree(Path.Combine(ReleaseDir(version), "framework"));
        var corrupted = manifest.Files.Where(kv => !integrity.TryGetValue(kv.Key, out var h) || h != kv.Value).Select(kv => kv.Key).ToList();
        if (corrupted.Count > 0 || integrity.Count != manifest.Files.Count)
        {
            return new ReleaseResult(false, version, channel, [$"integrity check failed: {Plural.Count(corrupted.Count, "file")} changed since the release"], manifest);
        }
        Point(channel, version, "promote");
        return new ReleaseResult(true, version, channel, [$"{version} promoted to {channel}"], manifest);
    }

    // Global rollback moves the channel pointer back; releases stay on disk, so rolling forward again is a promote.
    public ReleaseResult Rollback(string channel = "stable", string? toVersion = null)
    {
        var channels = LoadChannels();
        var current = channel == "stable" ? channels.Stable : channels.Preview;
        var promoted = channels.History.Where(h => h.Channel == channel && h.Action != "rollback").Select(h => h.To).Distinct().ToList();
        var index = current is null ? -1 : promoted.LastIndexOf(current);
        var target = toVersion ?? (index > 0 ? promoted[index - 1] : null);
        if (target is null)
        {
            return new ReleaseResult(false, current ?? "-", channel, ["no previous version in the channel history"], null);
        }
        if (!File.Exists(Path.Combine(ReleaseDir(target), "release.json")))
        {
            return new ReleaseResult(false, target, channel, [$"release {target} no longer exists on disk"], null);
        }
        Point(channel, target, "rollback");
        return new ReleaseResult(true, target, channel, [$"{channel}: {current} → {target}"], null);
    }

    private void Point(string channel, string version, string action) => Files.WithLock(paths.ChannelsFile, () =>
    {
        var channels = LoadChannels();
        var from = channel == "stable" ? channels.Stable : channels.Preview;
        if (channel == "stable")
        {
            channels.Stable = version;
        }
        else
        {
            channels.Preview = version;
        }
        channels.History.Add(new ChannelEvent(DateTimeOffset.Now, channel, from, version, action));
        PublishChannelDirectory(channel, version);
        Json.Write(paths.ChannelsFile, channels);
    });

    private void PublishChannelDirectory(string channel, string version)
    {
        var target = ChannelDir(channel);
        var staging = target + ".next-" + Guid.NewGuid().ToString("N");
        Files.CopyDirectory(Path.Combine(ReleaseDir(version), "framework"), staging);
        File.WriteAllText(Path.Combine(staging, "RELEASE"), version + "\n");
        var old = target + ".old-" + Guid.NewGuid().ToString("N");
        if (Directory.Exists(target))
        {
            Directory.Move(target, old);
        }
        Directory.Move(staging, target);
        if (Directory.Exists(old))
        {
            try
            {
                Directory.Delete(old, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public IReadOnlyList<string> VerifyAll()
    {
        var problems = new List<string>();
        foreach (var release in ListReleases())
        {
            var tree = HashTree(Path.Combine(ReleaseDir(release.Version), "framework"));
            if (tree.Count != release.Files.Count || release.Files.Any(kv => !tree.TryGetValue(kv.Key, out var h) || h != kv.Value))
            {
                problems.Add($"release {release.Version}: hashes do not match");
            }
        }
        foreach (var channel in new[] { "stable", "preview" })
        {
            var marker = Path.Combine(ChannelDir(channel), "RELEASE");
            var expected = channel == "stable" ? LoadChannels().Stable : LoadChannels().Preview;
            if (expected is not null && Files.ReadOrNull(marker)?.Trim() != expected)
            {
                problems.Add($"channel {channel}: marketplace directory does not match {expected}");
            }
        }
        return problems;
    }

    public static JsonObject Describe(ReleaseManifest m) => new()
    {
        ["version"] = m.Version,
        ["createdAt"] = m.CreatedAt.ToString("O"),
        ["added"] = m.Added.Count,
        ["changed"] = m.Changed.Count,
        ["removed"] = m.Removed.Count,
    };
}
