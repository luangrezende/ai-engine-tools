using System.Text.Json;
using System.Text.RegularExpressions;
using AIEngineTools.Core.Stack;
using AIEngineTools.Core.Text;

namespace AIEngineTools.Application.Registry;

public sealed class SyncPolicy
{
    public bool Enabled { get; set; } = true;
    public string Channel { get; set; } = "stable";
    public bool Auto { get; set; } = true;
}

public sealed class AuditPolicy
{
    public bool Enabled { get; set; } = true;
    public string Frequency { get; set; } = "weekly";
    public string Deep { get; set; } = "monthly";
    public string AutoFix { get; set; } = "off";
    public string AutoUpdate { get; set; } = "none";
    public int TimeoutMinutes { get; set; } = 30;
}

public sealed class Exclusion
{
    public string Resource { get; set; } = "";
    public string Reason { get; set; } = "";
}

public sealed class ProjectCommands
{
    public string? Build { get; set; }
    public string? Test { get; set; }
    public string? Lint { get; set; }
}

public sealed class ProjectPermissions
{
    public List<string> Deny { get; set; } = [];
    public List<string> Ask { get; set; } = [];
}

public sealed class ProjectSettings
{
    public string? PendingFile { get; set; }
    public string? Scope { get; set; }
    public List<string> Mcp { get; set; } = [];
    public ProjectPermissions Permissions { get; set; } = new();
    public ProjectCommands Commands { get; set; } = new();
}

public sealed class ProjectEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Confidentiality { get; set; } = "personal";
    public List<string> Profiles { get; set; } = [];
    public List<string> Environments { get; set; } = ["local"];
    public SyncPolicy Sync { get; set; } = new();
    public AuditPolicy Audit { get; set; } = new();
    public List<string> Restrictions { get; set; } = [];
    public List<Exclusion> Exclusions { get; set; } = [];
    public ProjectSettings Settings { get; set; } = new();
}

public sealed class CatalogFile
{
    public int Version { get; set; } = 1;
    public List<ProjectEntry> Projects { get; set; } = [];
}

public sealed class LocalRegistryFile
{
    public Dictionary<string, string> Roots { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Overrides { get; set; } = new(StringComparer.Ordinal);
    // Per-machine on/off for catalog projects: a folder missing on this machine must not switch the project off on others.
    public Dictionary<string, bool> Enabled { get; set; } = new(StringComparer.Ordinal);
    public List<ProjectEntry> Projects { get; set; } = [];
}

public sealed record RegisteredProject(ProjectEntry Entry, string? Directory, bool Local, string? ResolveError)
{
    public string Id => Entry.Id;

    // The folder is the source of the name, so a renamed folder shows up without touching the registry.
    public string Name => Directory is { Length: > 0 } dir && System.IO.Path.GetFileName(dir.TrimEnd('\\', '/')) is { Length: > 0 } folder ? folder : Entry.Name;

    public bool Exists => Directory is not null && System.IO.Directory.Exists(Directory);
}

public sealed record DiscoveredProject(string Path, bool Registered, bool Worktree, IReadOnlyList<string> SuggestedProfiles, StackInfo Stack);

// Two files: the versioned catalog (no machine paths, no professional projects) and the machine-local registry.
public sealed partial class ProjectRegistry(HubPaths paths)
{
    public IReadOnlyList<RegisteredProject> List()
    {
        var catalog = Json.Read<CatalogFile>(paths.Catalog) ?? new CatalogFile();
        var local = Json.Read<LocalRegistryFile>(paths.LocalRegistry) ?? new LocalRegistryFile();
        return catalog.Projects.Select(p => Resolve(p, local, false))
            .Concat(local.Projects.Select(p => Resolve(p, local, true)))
            .OrderBy(p => p.Id, StringComparer.Ordinal)
            .ToList();
    }

    public RegisteredProject Get(string id) => List().FirstOrDefault(p => p.Id == id) ?? throw new InvalidOperationException($"project not registered: {id}");

    public RegisteredProject? FindByPath(string directory)
    {
        var full = System.IO.Path.GetFullPath(directory).TrimEnd('\\', '/');
        return List().FirstOrDefault(p => p.Directory is not null && string.Equals(p.Directory.TrimEnd('\\', '/'), full, StringComparison.OrdinalIgnoreCase));
    }

    private static RegisteredProject Resolve(ProjectEntry entry, LocalRegistryFile local, bool isLocal)
    {
        if (!isLocal && local.Enabled.TryGetValue(entry.Id, out var enabled))
        {
            entry.Enabled = enabled;
        }
        try
        {
            var dir = local.Overrides.TryGetValue(entry.Id, out var o) ? System.IO.Path.GetFullPath(o) : PathTemplate.Expand(entry.Path, local.Roots);
            return new RegisteredProject(entry, dir, isLocal, null);
        }
        catch (InvalidOperationException e)
        {
            return new RegisteredProject(entry, null, isLocal, e.Message);
        }
    }

    public RegisteredProject Add(string directory, string? id = null, string? profiles = null, string confidentiality = "personal", string? rootName = null, string? channel = null)
    {
        var abs = System.IO.Path.GetFullPath(directory);
        if (!System.IO.Directory.Exists(abs))
        {
            throw new DirectoryNotFoundException($"folder does not exist: {abs}");
        }
        if (IsWorktree(abs))
        {
            throw new InvalidOperationException("the folder is a worktree; register the main repository");
        }
        if (confidentiality is not ("personal" or "commercial" or "professional"))
        {
            throw new ArgumentException("confidentiality: personal, commercial or professional");
        }
        return Files.WithLock(paths.LocalRegistry, () =>
        {
            var catalog = Json.Read<CatalogFile>(paths.Catalog) ?? new CatalogFile();
            var local = Json.Read<LocalRegistryFile>(paths.LocalRegistry) ?? new LocalRegistryFile();
            if (List().Any(p => p.Directory is not null && string.Equals(p.Directory, abs, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"folder already registered: {abs}");
            }
            var template = PathTemplate.Contract(abs, local.Roots);
            if (template is null)
            {
                var name = rootName ?? "PROJECTS_ROOT";
                if (!local.Roots.ContainsKey(name))
                {
                    local.Roots[name] = System.IO.Path.GetDirectoryName(abs)!;
                }
                template = PathTemplate.Contract(abs, local.Roots) ?? throw new InvalidOperationException($"the folder is not under root {name}; use --root with another name");
            }
            var newId = id ?? Slug(System.IO.Path.GetFileName(abs));
            if (List().Any(p => p.Id == newId))
            {
                throw new InvalidOperationException($"id already registered: {newId}");
            }
            var stack = DetectStack(abs);
            var entry = new ProjectEntry
            {
                Id = newId,
                Name = System.IO.Path.GetFileName(abs),
                Path = template,
                Confidentiality = confidentiality,
                Profiles = profiles is not null ? [.. profiles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)] : [.. StackDetector.SelectProfiles(stack).Where(p => p != "minimal")],
            };
            if (channel is not null)
            {
                entry.Sync.Channel = channel;
            }
            if (confidentiality == "professional")
            {
                local.Projects.Add(entry);
            }
            else
            {
                catalog.Projects.Add(entry);
                catalog.Projects.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
                Json.Write(paths.Catalog, catalog);
            }
            Json.Write(paths.LocalRegistry, local);
            return new RegisteredProject(entry, abs, confidentiality == "professional", null);
        });
    }

    public void Remove(string id) => Mutate(id, (list, entry) => list.Remove(entry));

    // Catalog projects keep the shared value and record the switch only in the local registry; machine-local projects
    // already live there.
    public void SetEnabled(string id, bool enabled) => Files.WithLock(paths.LocalRegistry, () =>
    {
        var catalog = Json.Read<CatalogFile>(paths.Catalog) ?? new CatalogFile();
        var local = Json.Read<LocalRegistryFile>(paths.LocalRegistry) ?? new LocalRegistryFile();
        if (catalog.Projects.FirstOrDefault(p => p.Id == id) is { } shared)
        {
            if (shared.Enabled == enabled)
            {
                local.Enabled.Remove(id);
            }
            else
            {
                local.Enabled[id] = enabled;
            }
        }
        else
        {
            var own = local.Projects.FirstOrDefault(p => p.Id == id) ?? throw new InvalidOperationException($"project not registered: {id}");
            own.Enabled = enabled;
        }
        Json.Write(paths.LocalRegistry, local);
    });

    public void Update(string id, Action<ProjectEntry> change) => Mutate(id, (_, entry) => change(entry));

    private void Mutate(string id, Action<List<ProjectEntry>, ProjectEntry> change) => Files.WithLock(paths.LocalRegistry, () =>
    {
        var catalog = Json.Read<CatalogFile>(paths.Catalog) ?? new CatalogFile();
        var local = Json.Read<LocalRegistryFile>(paths.LocalRegistry) ?? new LocalRegistryFile();
        var inCatalog = catalog.Projects.FirstOrDefault(p => p.Id == id);
        if (inCatalog is not null)
        {
            change(catalog.Projects, inCatalog);
            Json.Write(paths.Catalog, catalog);
            return;
        }
        var inLocal = local.Projects.FirstOrDefault(p => p.Id == id) ?? throw new InvalidOperationException($"project not registered: {id}");
        change(local.Projects, inLocal);
        Json.Write(paths.LocalRegistry, local);
    });

    public void SetRoot(string name, string directory) => Files.WithLock(paths.LocalRegistry, () =>
    {
        var local = Json.Read<LocalRegistryFile>(paths.LocalRegistry) ?? new LocalRegistryFile();
        local.Roots[name] = System.IO.Path.GetFullPath(directory);
        Json.Write(paths.LocalRegistry, local);
    });

    public IReadOnlyDictionary<string, string> Roots() => (Json.Read<LocalRegistryFile>(paths.LocalRegistry) ?? new LocalRegistryFile()).Roots;

    public IReadOnlyList<DiscoveredProject> Discover(IEnumerable<string> roots)
    {
        var known = List().Where(p => p.Directory is not null).Select(p => p.Directory!.TrimEnd('\\')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new List<DiscoveredProject>();
        foreach (var root in roots.Where(System.IO.Directory.Exists))
        {
            foreach (var dir in System.IO.Directory.EnumerateDirectories(root).Order(StringComparer.OrdinalIgnoreCase))
            {
                if (!System.IO.Path.Exists(System.IO.Path.Combine(dir, ".git")))
                {
                    continue;
                }
                var stack = DetectStack(dir);
                found.Add(new DiscoveredProject(dir, known.Contains(dir), IsWorktree(dir), [.. StackDetector.SelectProfiles(stack).Where(p => p != "minimal")], stack));
            }
        }
        return found;
    }

    public static StackInfo DetectStack(string directory)
    {
        var files = Files.Walk(directory, 4).Select(f => System.IO.Path.GetRelativePath(directory, f)).Take(20000).ToList();
        return StackDetector.Detect(files, rel =>
        {
            var full = System.IO.Path.Combine(directory, rel);
            try
            {
                return new FileInfo(full).Length < 2_000_000 ? File.ReadAllText(full) : null;
            }
            catch (IOException)
            {
                return null;
            }
        });
    }

    public static bool IsWorktree(string dir) => File.Exists(System.IO.Path.Combine(dir, ".git"));

    public static string Slug(string name) => SlugChars().Replace(Core.Pending.PendingDocument.Normalize(name), "-").Trim('-');

    public static string StackJson(StackInfo stack) => JsonSerializer.Serialize(stack, Json.Options);

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex SlugChars();
}
