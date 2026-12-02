using System.Text.RegularExpressions;
using AIEngineTools.Application.Framework;
using AIEngineTools.Core.Audit;
using AIEngineTools.Core.Text;

namespace AIEngineTools.Application.Insights;

public sealed record ProjectMemoryFile(string Scope, string Name, string Path, DateTime Modified, int Tokens);

public sealed record ProjectDependency(string Priority, string Title, string Local, string Evidence, string Status);

public static class ProjectInsights
{
    // Findings of the dependency collector from the latest audit run; empty list means no run yet or nothing reported.
    public static async Task<IReadOnlyList<ProjectDependency>> DependenciesAsync(IHubStore store, string projectId, CancellationToken ct) =>
        (await store.GetLatestFindingsAsync(projectId, ct).ConfigureAwait(false))
        .Where(f => f.Finding.Category == AuditCategory.Dependencies)
        .Select(f => new ProjectDependency(f.Finding.Priority, f.Finding.Title, f.Finding.Local, f.Finding.Evidence, f.Status))
        .ToList();

    public static IReadOnlyList<SkillInfo> InstalledSkills(FrameworkCatalog catalog, string projectDir)
    {
        var manifest = Sync.ProjectInstaller.ReadManifest(projectDir);
        return manifest is null ? [] : catalog.Skills(manifest.Plugins);
    }

    public static IReadOnlyList<ProjectMemoryFile> Memory(HubPaths paths, string projectDir)
    {
        var list = new List<ProjectMemoryFile>();
        void Add(string scope, string file)
        {
            if (File.Exists(file))
            {
                var text = File.ReadAllText(file);
                list.Add(new ProjectMemoryFile(scope, System.IO.Path.GetRelativePath(projectDir, file) is { } rel && !rel.StartsWith("..", StringComparison.Ordinal) ? rel : System.IO.Path.GetFileName(file),
                    file, File.GetLastWriteTime(file), Tokens.Estimate(text)));
            }
        }
        Add("project instructions", System.IO.Path.Combine(projectDir, "CLAUDE.md"));
        Add("local instructions", System.IO.Path.Combine(projectDir, "CLAUDE.local.md"));
        var own = System.IO.Path.Combine(projectDir, ".claude", "rules");
        if (Directory.Exists(own))
        {
            foreach (var f in Directory.EnumerateFiles(own, "*.md", SearchOption.TopDirectoryOnly))
            {
                Add("project rule", f);
            }
        }
        var projects = System.IO.Path.Combine(paths.ClaudeConfigDir, "projects");
        var encoded = Regex.Replace(System.IO.Path.GetFullPath(projectDir), "[^A-Za-z0-9]", "-");
        if (Directory.Exists(projects))
        {
            var dir = Directory.EnumerateDirectories(projects).FirstOrDefault(d => string.Equals(System.IO.Path.GetFileName(d), encoded, StringComparison.OrdinalIgnoreCase));
            var memory = dir is null ? null : System.IO.Path.Combine(dir, "memory");
            if (memory is not null && Directory.Exists(memory))
            {
                foreach (var f in Directory.EnumerateFiles(memory, "*.md", SearchOption.AllDirectories))
                {
                    Add("auto memory", f);
                }
            }
        }
        return list;
    }
}
