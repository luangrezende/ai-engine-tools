using AIEngineTools.Application.Registry;
using AIEngineTools.Core.Pending;

namespace AIEngineTools.Application;

public sealed record IndexedPending(string ProjectId, string File, PendingItem Item);

// Each project's pending file (PENDING.md, or the legacy PENDENCIAS.md) is the only source of truth; the hub indexes it and writes through the same file lock.
public sealed class PendingService(ProjectRegistry registry, IClock clock)
{
    public const string DefaultFile = "PENDING.md";
    private static readonly string[] LookupOrder = [DefaultFile, "docs/PENDING.md", "PENDENCIAS.md", "docs/PENDENCIAS.md"];

    // First existing file in lookup order; a project with none gets PENDING.md (created on first write, in English).
    public static string LocateRelative(string projectDirectory) =>
        LookupOrder.FirstOrDefault(rel => File.Exists(Path.Combine(projectDirectory, rel))) ?? DefaultFile;

    public static string FileFor(RegisteredProject project)
    {
        var directory = project.Directory ?? throw new InvalidOperationException($"project {project.Id} has no resolved folder");
        return Path.Combine(directory, project.Entry.Settings.PendingFile ?? LocateRelative(directory));
    }

    public static PendingChange AddToFile(string file, PendingEntry entry, DateOnly today) => Files.WithLock(file, () =>
    {
        var doc = PendingDocument.Parse(Files.ReadOrNull(file));
        var change = doc.Add(entry, today);
        Files.WriteAtomic(file, doc.Render());
        return change;
    });

    public static PendingChange ResolveInFile(string file, string id, string evidence, DateOnly today) => Files.WithLock(file, () =>
    {
        var doc = PendingDocument.Parse(Files.ReadOrNull(file));
        var change = doc.Resolve(id, evidence, today);
        Files.WriteAtomic(file, doc.Render());
        return change;
    });

    public PendingChange Add(RegisteredProject project, PendingEntry entry) => AddToFile(FileFor(project), entry, DateOnly.FromDateTime(clock.Now.DateTime));

    public PendingChange Resolve(RegisteredProject project, string id, string evidence) => ResolveInFile(FileFor(project), id, evidence, DateOnly.FromDateTime(clock.Now.DateTime));

    public IReadOnlyList<IndexedPending> Index(bool includeResolved = false)
    {
        var list = new List<IndexedPending>();
        foreach (var project in registry.List().Where(p => p.Exists))
        {
            var file = FileFor(project);
            var text = Files.ReadOrNull(file);
            if (text is null)
            {
                continue;
            }
            list.AddRange(PendingDocument.Parse(text).Items.Where(i => includeResolved || i.IsOpen).Select(i => new IndexedPending(project.Id, file, i)));
        }
        return list;
    }
}
