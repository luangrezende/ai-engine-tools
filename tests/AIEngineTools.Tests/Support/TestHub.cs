using System.Collections.Concurrent;
using AIEngineTools.Application;
using AIEngineTools.Infrastructure;

namespace AIEngineTools.Tests.Support;

public sealed class TempDir : IDisposable
{
    public TempDir(string prefix = "aiet-test")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Sub(params string[] parts)
    {
        var full = System.IO.Path.Combine([Path, .. parts]);
        Directory.CreateDirectory(full);
        return full;
    }

    public string File(string relative, string content)
    {
        var full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
            {
                System.IO.File.SetAttributes(file, FileAttributes.Normal);
            }
            Directory.Delete(Path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

public sealed class FakeRunner : IProcessRunner
{
    private readonly ProcessRunner real = new();
    public ConcurrentDictionary<string, ProcessResult> Scripted { get; } = new(StringComparer.Ordinal);
    public ConcurrentQueue<string> Calls { get; } = new();
    public ConcurrentQueue<(string Call, string Directory)> Invocations { get; } = new();
    public TimeSpan Delay { get; set; }

    public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> args, string workingDirectory, TimeSpan timeout, CancellationToken ct,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var key = fileName + " " + string.Join(' ', args);
        Calls.Enqueue(key);
        Invocations.Enqueue((key, workingDirectory));
        if (Delay > TimeSpan.Zero)
        {
            return DelayedAsync(fileName, args, workingDirectory, timeout, ct, environment);
        }
        foreach (var (prefix, result) in Scripted)
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal))
            {
                return Task.FromResult(result);
            }
        }
        if (fileName is "npm" or "dotnet" or "go" or "uv" or "claude" or "nvidia-smi")
        {
            return Task.FromResult(new ProcessResult(1, "", $"{fileName} not simulated in the test", false));
        }
        if (fileName == "git" && args.Count > 0 && args[0] == "ls-remote")
        {
            return Task.FromResult(new ProcessResult(128, "", "git ls-remote not simulated in the test (no network)", false));
        }
        return real.RunAsync(fileName, args, workingDirectory, timeout, ct, environment);
    }

    private async Task<ProcessResult> DelayedAsync(string fileName, IReadOnlyList<string> args, string workingDirectory, TimeSpan timeout, CancellationToken ct,
        IReadOnlyDictionary<string, string>? environment)
    {
        await Task.Delay(Delay, ct);
        var delay = Delay;
        Delay = TimeSpan.Zero;
        try
        {
            return await RunAsync(fileName, args, workingDirectory, timeout, ct, environment);
        }
        finally
        {
            Delay = delay;
        }
    }
}

public sealed class FakeMonitor : ISystemMonitor
{
    public SystemSnapshot Snapshot { get; set; } = new(10, 32000, 16000, 5, 1000, 24000, 500, []);

    public Task<SystemSnapshot> SnapshotAsync(CancellationToken ct) => Task.FromResult(Snapshot);
}

public sealed class MemorySecrets : ISecretStore
{
    private readonly Dictionary<string, string> data = [];

    public void Save(string name, string secret) => data[name] = secret;
    public string? Load(string name) => data.GetValueOrDefault(name);
    public bool Exists(string name) => data.ContainsKey(name);
    public void Delete(string name) => data.Remove(name);
}

public sealed class FixedClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset Now { get; set; } = now;
}

// A disposable hub: copy of the real framework as repository, its own data folder, Claude config and home.
public sealed class TestHub : IAsyncDisposable
{
    public static string RealRepository { get; } = HubPaths.FindRepository(AppContext.BaseDirectory) ?? throw new InvalidOperationException("repository not found");

    public static string RealVersion { get; } = File.ReadAllText(Path.Combine(RealRepository, "VERSION")).Trim();

    // A release must be newer than the last one, so tests that publish a second release derive it from VERSION.
    public static string NextVersion { get; } = Version.Parse(RealVersion) is var v ? $"{v.Major}.{v.Minor + 1}.0" : RealVersion;

    private TestHub(TempDir temp, HubApp app, FakeRunner runner, FakeMonitor monitor)
    {
        Temp = temp;
        App = app;
        Runner = runner;
        Monitor = monitor;
    }

    public TempDir Temp { get; }
    public HubApp App { get; }
    public FakeRunner Runner { get; }
    public FakeMonitor Monitor { get; }
    public HubPaths Paths => App.Paths;

    public static async Task<TestHub> CreateAsync(IClock? clock = null, Action<HubSettings>? configure = null)
    {
        var temp = new TempDir("aiet-hub");
        var repo = temp.Sub("repo");
        Application.Files.CopyDirectory(Path.Combine(RealRepository, "framework"), Path.Combine(repo, "framework"),
            rel => !rel.Contains("node_modules", StringComparison.Ordinal));
        File.Copy(Path.Combine(RealRepository, "VERSION"), Path.Combine(repo, "VERSION"));
        Directory.CreateDirectory(Path.Combine(repo, "registry"));
        File.Copy(Path.Combine(RealRepository, "registry", "compatibility.json"), Path.Combine(repo, "registry", "compatibility.json"));
        File.WriteAllText(Path.Combine(repo, "CHANGELOG.md"), "# Changelog\n\n## 0.1.0\n- inicial\n");
        var paths = new HubPaths(temp.Sub("data"), repo, temp.Sub("claude"), temp.Sub("home"));
        var settings = new HubSettings();
        configure?.Invoke(settings);
        settings.Save(paths);
        var store = new SqliteHubStore(paths.Database);
        await store.InitializeAsync(CancellationToken.None);
        var runner = new FakeRunner();
        var monitor = new FakeMonitor();
        var app = new HubApp(paths, store, runner, monitor, new MemorySecrets(), new NullNotifier(), clock);
        return new TestHub(temp, app, runner, monitor);
    }

    public void SetVersion(string version)
    {
        File.WriteAllText(Path.Combine(Paths.Repository, "VERSION"), version + "\n");
        foreach (var manifest in Directory.EnumerateFiles(Paths.Framework, "plugin.json", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(manifest);
            File.WriteAllText(manifest, System.Text.RegularExpressions.Regex.Replace(text, "\"version\": \"[^\"]+\"", $"\"version\": \"{version}\""));
        }
        var market = Path.Combine(Paths.Framework, ".claude-plugin", "marketplace.json");
        File.WriteAllText(market, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(market), "\"version\": \"[^\"]+\"", $"\"version\": \"{version}\""));
        File.AppendAllText(Path.Combine(Paths.Repository, "CHANGELOG.md"), $"\n## {version}\n- teste\n");
    }

    public async Task<Application.Sync.ReleaseResult> ReleaseAndPromoteAsync()
    {
        var release = await App.Releases.CreateAsync(null, CancellationToken.None);
        Assert.True(release.Ok, string.Join("; ", release.Messages));
        var promoted = App.Releases.Promote(release.Version);
        Assert.True(promoted.Ok, string.Join("; ", promoted.Messages));
        return release;
    }

    public string DotnetProject(string name)
    {
        var dir = Temp.Sub("projects", name);
        File.WriteAllText(Path.Combine(dir, $"{name}.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><ItemGroup><PackageReference Include=\"Microsoft.EntityFrameworkCore\" Version=\"10.0.0\" /></ItemGroup></Project>");
        File.WriteAllText(Path.Combine(dir, "Program.cs"), "var app = WebApplication.Create();\napp.Run();\n");
        return dir;
    }

    public string GoProject(string name)
    {
        var dir = Temp.Sub("projects", name);
        File.WriteAllText(Path.Combine(dir, "go.mod"), "module example.com/" + name + "\n\ngo 1.23\n");
        File.WriteAllText(Path.Combine(dir, "main.go"), "package main\n\nfunc main() {}\n");
        return dir;
    }

    public async ValueTask DisposeAsync()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        await Task.Yield();
        Temp.Dispose();
    }
}
