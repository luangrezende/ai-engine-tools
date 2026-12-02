using System.Globalization;
using AIEngineTools.Application.Registry;
using AIEngineTools.Core.Framework;
using AIEngineTools.Core.Learning;
using AIEngineTools.Core.Text;

namespace AIEngineTools.Application.Learning;

public sealed record LearningView(LearningCandidate Candidate, string State, SanitizationReport? Report, string? PromotedTo);

// Candidates live in the local data folder (they may still carry project detail); only a sanitized, validated lesson
// is written into the versioned framework, and never into policies, guard hooks or permissions.
public sealed class LearningService(HubPaths paths, ProjectRegistry registry, IHubStore store, IClock clock)
{
    private string Dir(string state) => Path.Combine(paths.Learning, state);

    public LearningCandidate Add(string projectId, string title, string scope, string body, string evidence)
    {
        var id = "L-" + clock.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "-" + Hashing.Sha256(title)[..6];
        var candidate = new LearningCandidate(id, title.Trim(), scope, body.Trim(), evidence.Trim(), projectId, clock.Now);
        Json.Write(Path.Combine(Dir("candidates"), id + ".json"), candidate);
        return candidate;
    }

    public IReadOnlyList<LearningView> List()
    {
        var list = new List<LearningView>();
        foreach (var state in new[] { "candidates", "validated", "rejected" })
        {
            if (!Directory.Exists(Dir(state)))
            {
                continue;
            }
            foreach (var file in Directory.EnumerateFiles(Dir(state), "*.json"))
            {
                if (Json.Read<LearningCandidate>(file) is { } c)
                {
                    list.Add(new LearningView(c, state, null, Files.ReadOrNull(Path.ChangeExtension(file, ".target"))?.Trim()));
                }
            }
        }
        return list.OrderByDescending(v => v.Candidate.CreatedAt).ToList();
    }

    private LearningCandidate Load(string id) => Json.Read<LearningCandidate>(Path.Combine(Dir("candidates"), id + ".json")) ?? throw new InvalidOperationException($"candidate not found: {id}");

    private IEnumerable<string> PrivateTerms() => registry.List().SelectMany(p => new[] { p.Id, p.Entry.Name, p.Name }).Distinct(StringComparer.Ordinal);

    private IEnumerable<string> ValidatedTitles()
    {
        var dir = Path.Combine(paths.Repository, "framework", "memory", "lessons");
        return Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "*.md").Select(f => Frontmatter.Parse(File.ReadAllText(f)).Get("title") ?? "")
            : [];
    }

    public SanitizationReport Review(string id) => LearningSanitizer.Check(Load(id), PrivateTerms(), ValidatedTitles());

    public async Task<string> PromoteAsync(string id, string? targetReference, CancellationToken ct)
    {
        var candidate = Load(id);
        var report = LearningSanitizer.Check(candidate, PrivateTerms(), ValidatedTitles());
        if (!report.Passed)
        {
            throw new InvalidOperationException("sanitization failed: " + string.Join("; ", report.Problems));
        }
        string? target = null;
        if (targetReference is not null)
        {
            if (LearningSanitizer.IsProtectedTarget(targetReference) || targetReference.Contains("..", StringComparison.Ordinal) || !targetReference.Replace('\\', '/').StartsWith("framework/plugins/", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"protected target or outside skills: {targetReference} (policies, hooks and permissions change only through owner review)");
            }
            target = Path.Combine(paths.Repository, targetReference);
            if (!File.Exists(target))
            {
                throw new FileNotFoundException("skill reference does not exist", targetReference);
            }
        }
        var slug = ProjectRegistry.Slug(candidate.Title);
        var lessonRel = $"framework/memory/lessons/{slug}.md";
        var lesson = Path.Combine(paths.Repository, lessonRel);
        var content = $"---\ntitle: {candidate.Title}\nscope: {candidate.Scope}\ntype: lesson\nprovenance: hub-learning {candidate.Id}\nvalidated: {clock.Now:yyyy-MM-dd}\nreview-after: {clock.Now.AddMonths(6):yyyy-MM-dd}\n---\n\n{candidate.Body}\n\nEvidence: {candidate.Evidence}\n";
        Files.WriteAtomic(lesson, content);
        var promotedTo = lessonRel;
        if (target is not null)
        {
            Files.WithLock(target, () =>
            {
                var text = File.ReadAllText(target);
                if (!text.Contains("## Validated lessons", StringComparison.Ordinal))
                {
                    text = text.TrimEnd() + "\n\n## Validated lessons\n";
                }
                Files.WriteAtomic(target, text.TrimEnd() + $"\n- **{candidate.Title}**: {candidate.Body.Split('\n')[0].Trim()} ({candidate.Id})\n");
            });
            promotedTo += " + " + targetReference;
        }
        var source = Path.Combine(Dir("candidates"), id + ".json");
        var dest = Path.Combine(Dir("validated"), id + ".json");
        Directory.CreateDirectory(Dir("validated"));
        File.Move(source, dest, true);
        await File.WriteAllTextAsync(Path.ChangeExtension(dest, ".target"), promotedTo, ct).ConfigureAwait(false);
        await store.AddActivityAsync(new Activity(clock.Now, "learning", $"lesson promoted: {candidate.Title} → {promotedTo} (publish with `aet release`)"), ct).ConfigureAwait(false);
        return promotedTo;
    }

    public void Reject(string id, string reason)
    {
        var source = Path.Combine(Dir("candidates"), id + ".json");
        if (!File.Exists(source))
        {
            throw new InvalidOperationException($"candidate not found: {id}");
        }
        Directory.CreateDirectory(Dir("rejected"));
        var dest = Path.Combine(Dir("rejected"), id + ".json");
        File.Move(source, dest, true);
        File.WriteAllText(Path.ChangeExtension(dest, ".target"), "rejected: " + reason);
    }
}
