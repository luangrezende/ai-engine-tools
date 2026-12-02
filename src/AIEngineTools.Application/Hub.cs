using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace AIEngineTools.Application;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static T? Read<T>(string path) where T : class =>
        File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path).TrimStart('﻿'), Options) : null;

    public static JsonObject? ReadNode(string path) =>
        File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path).TrimStart('﻿'), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject : null;

    public static void Write<T>(string path, T value) => Files.WriteAtomic(path, JsonSerializer.Serialize(value, Options) + "\n");

    public static void WriteNode(string path, JsonNode node) => Files.WriteAtomic(path, node.ToJsonString(Options) + "\n");
}

public static class Files
{
    public static void WriteAtomic(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmp, content);
        try
        {
            // Windows refuses to replace a file another process holds open (an editor, the antivirus, a Claude Code
            // session reading it); those reads are short, so a few retries ride them out.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tmp, path, overwrite: true);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < MoveAttempts)
                {
                    Thread.Sleep(MoveRetryDelay);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"{path} is in use by another process; close whatever holds it open and try again", ex);
        }
        finally
        {
            if (File.Exists(tmp))
            {
                File.Delete(tmp);
            }
        }
    }

    private const int MoveAttempts = 20;
    private static readonly TimeSpan MoveRetryDelay = TimeSpan.FromMilliseconds(100);

    public static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    // CreateNew is atomic on every OS; a lock left by a crashed process expires after staleAfter.
    public static T WithLock<T>(string target, Func<T> body, TimeSpan? timeout = null, TimeSpan? staleAfter = null)
    {
        var lockPath = target + ".lock";
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(15));
        var stale = staleAfter ?? TimeSpan.FromSeconds(60);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(lockPath))!);
        FileStream? held = null;
        while (held is null)
        {
            try
            {
                held = new FileStream(lockPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
                held.Write(System.Text.Encoding.UTF8.GetBytes($"{Environment.ProcessId}"));
                held.Flush();
            }
            catch (Exception e) when (e is UnauthorizedAccessException || (e is IOException && e is not DirectoryNotFoundException && e is not PathTooLongException))
            {
                TryBreakStale(lockPath, stale);
                if (DateTime.UtcNow > deadline)
                {
                    throw new TimeoutException($"file is locked by another process: {target}");
                }
                Thread.Sleep(Random.Shared.Next(20, 80));
            }
        }
        using (held)
        {
            return body();
        }
    }

    public static void WithLock(string target, Action body, TimeSpan? timeout = null) => WithLock(target, () =>
    {
        body();
        return true;
    }, timeout);

    private static void TryBreakStale(string lockPath, TimeSpan stale)
    {
        try
        {
            var info = new FileInfo(lockPath);
            if (info.Exists && DateTime.UtcNow - info.LastWriteTimeUtc > stale)
            {
                info.Delete();
            }
            else if (Directory.Exists(lockPath) && DateTime.UtcNow - Directory.GetLastWriteTimeUtc(lockPath) > stale)
            {
                Directory.Delete(lockPath, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public static IEnumerable<string> Walk(string root, int maxDepth = 6)
    {
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".git", "node_modules", "bin", "obj", "dist", "build", ".next", "coverage", "target", ".venv", "venv", "__pycache__", "TestResults", "artifacts", ".hub", ".vs", ".idea" };
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root, 0));
        while (stack.Count > 0)
        {
            var (dir, depth) = stack.Pop();
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var entry in entries)
            {
                var name = Path.GetFileName(entry);
                if (Directory.Exists(entry))
                {
                    if (!skip.Contains(name) && depth < maxDepth && !new FileInfo(entry).Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        stack.Push((entry, depth + 1));
                    }
                }
                else
                {
                    yield return entry;
                }
            }
        }
    }

    public static void CopyDirectory(string source, string destination, Func<string, bool>? include = null)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(source, file);
            if (include is not null && !include(rel))
            {
                continue;
            }
            var dest = Path.Combine(destination, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }
    }

    public static string Posix(string path) => path.Replace('\\', '/');
}

public sealed class HubPaths
{
    public HubPaths(string dataDir, string repository, string? claudeConfigDir = null, string? homeDir = null)
    {
        DataDir = Path.GetFullPath(dataDir);
        Repository = Path.GetFullPath(repository);
        HomeDir = homeDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        ClaudeConfigDir = Path.GetFullPath(claudeConfigDir ?? Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") ?? Path.Combine(HomeDir, ".claude"));
        Directory.CreateDirectory(DataDir);
    }

    public string DataDir { get; }
    public string Repository { get; }
    public string HomeDir { get; }
    public string ClaudeConfigDir { get; }
    public string Framework => Path.Combine(Repository, "framework");
    public string Database => Path.Combine(DataDir, "hub.db");
    public string Settings => Path.Combine(DataDir, "settings.json");
    public string LocalRegistry => Path.Combine(DataDir, "registry.local.json");
    // The project catalog is personal data, so it lives with the hub data unless settings.json points elsewhere
    // (for example a private repository shared between machines).
    public string Catalog => Json.ReadNode(Settings)?["catalog"]?.GetValue<string>() is { Length: > 0 } custom
        ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(custom))
        : Path.Combine(DataDir, "projects.json");
    public string Releases => Path.Combine(DataDir, "releases");
    public string Channels => Path.Combine(DataDir, "channels");
    public string ChannelsFile => Path.Combine(DataDir, "channels.json");
    public string Learning => Path.Combine(DataDir, "learning");
    public string Reports => Path.Combine(DataDir, "reports");
    public string Logs => Path.Combine(DataDir, "logs");
    public string Worktrees => Path.Combine(DataDir, "worktrees");
    public string Backups => Path.Combine(DataDir, "backups");
    public string Pointer => Path.Combine(HomeDir, ".ai-engine-tools", "hub.json");
    public string GuardState => Path.Combine(HomeDir, ".ai-engine-tools", "state");
    public string Version => File.Exists(Path.Combine(Repository, "VERSION")) ? File.ReadAllText(Path.Combine(Repository, "VERSION")).Trim() : "0.0.0";

    public static HubPaths Discover(string? dataDir = null, string? repository = null)
    {
        var data = dataDir ?? Environment.GetEnvironmentVariable("AIET_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIEngineTools");
        var repo = repository ?? Environment.GetEnvironmentVariable("AIET_REPO") ?? FromSettings(data) ?? FindRepository(AppContext.BaseDirectory) ?? FindRepository(Environment.CurrentDirectory)
            ?? throw new InvalidOperationException("ai-engine-tools repository not found: set AIET_REPO or 'repository' in settings.json");
        return new HubPaths(data, repo);
    }

    private static string? FromSettings(string dataDir)
    {
        var node = Json.ReadNode(Path.Combine(dataDir, "settings.json"));
        var repo = node?["repository"]?.GetValue<string>();
        return repo is not null && File.Exists(Path.Combine(repo, "framework", ".claude-plugin", "marketplace.json")) ? repo : null;
    }

    public static string? FindRepository(string start)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "framework", ".claude-plugin", "marketplace.json")))
            {
                return dir.FullName;
            }
        }
        return null;
    }
}

public sealed class HubSettings
{
    public string? Repository { get; set; }
    public string Mode { get; set; } = "auto";
    public string DefaultChannel { get; set; } = "stable";
    public int MaxConcurrentJobs { get; set; } = 1;
    public double MaxCpuPercent { get; set; } = 80;
    public double MinFreeRamPercent { get; set; } = 12;
    public double MaxGpuPercent { get; set; } = 70;
    public bool AiAuditsEnabled { get; set; }
    public double MonthlyAiBudgetUsd { get; set; }
    public string Billing { get; set; } = "subscription";
    public Dictionary<string, double[]> PricePerMTokUsd { get; set; } = [];
    public bool Notifications { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public int RetentionDays { get; set; } = 90;
    public int BackupsToKeep { get; set; } = 7;
    public bool SchedulesPaused { get; set; }
    public Dictionary<string, double> HealthWeights { get; set; } = [];
    public string Theme { get; set; } = "Dark";
    public List<string> DiscoveryRoots { get; set; } = [];
    public static IReadOnlyDictionary<string, string> DefaultSchedules { get; } = new Dictionary<string, string>
    {
        ["sync-check"] = "hourly :05",
        ["framework-update"] = "daily 09:00",
        ["usage-ingest"] = "hourly :20",
        ["framework-audit"] = "weekly mon 10:00",
        ["projects-incremental"] = "weekly mon 11:00",
        ["projects-deep"] = "monthly 1 12:00",
        ["maintenance"] = "daily 03:30",
        ["efficiency-weekly"] = "weekly mon 10:30",
    };

    public Dictionary<string, string> Schedules { get; set; } = new(DefaultSchedules);

    // A settings file written by an older version replaces the whole dictionary, so schedules added later are merged in.
    public static HubSettings Load(HubPaths paths)
    {
        var settings = Json.Read<HubSettings>(paths.Settings) ?? new HubSettings();
        foreach (var (name, expression) in DefaultSchedules)
        {
            settings.Schedules.TryAdd(name, expression);
        }
        return settings;
    }

    public void Save(HubPaths paths) => Json.Write(paths.Settings, this);
}
