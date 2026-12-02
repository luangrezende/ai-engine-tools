using AIEngineTools.Contracts;
using AIEngineTools.Core.Audit;

namespace AIEngineTools.Application.Audit;

public sealed record AuditComparison(AuditRun Older, AuditRun Newer, IReadOnlyList<Finding> Added, IReadOnlyList<Finding> Resolved, IReadOnlyList<Finding> Kept)
{
    // Evidence changes between runs (line numbers, counts), so identity is rule + place + title.
    public static string KeyOf(Finding f) => $"{f.Rule}\u0000{f.Local}\u0000{f.Title}";

    public static AuditComparison Build(AuditRun older, IEnumerable<StoredFinding> olderFindings, AuditRun newer, IEnumerable<StoredFinding> newerFindings)
    {
        var before = olderFindings.Select(f => f.Finding).GroupBy(KeyOf).ToDictionary(g => g.Key, g => g.First());
        var after = newerFindings.Select(f => f.Finding).GroupBy(KeyOf).ToDictionary(g => g.Key, g => g.First());
        return new AuditComparison(older, newer,
            after.Where(kv => !before.ContainsKey(kv.Key)).Select(kv => kv.Value).ToList(),
            before.Where(kv => !after.ContainsKey(kv.Key)).Select(kv => kv.Value).ToList(),
            after.Where(kv => before.ContainsKey(kv.Key)).Select(kv => kv.Value).ToList());
    }

    public static async Task<AuditComparison?> CompareAsync(IHubStore store, string projectId, long? olderId, long? newerId, CancellationToken ct)
    {
        AuditRun? older, newer;
        if (olderId is { } o && newerId is { } n)
        {
            older = await store.GetAuditRunAsync(o, ct).ConfigureAwait(false);
            newer = await store.GetAuditRunAsync(n, ct).ConfigureAwait(false);
        }
        else
        {
            var runs = (await store.GetAuditRunsAsync(projectId, 50, ct).ConfigureAwait(false)).Where(r => r.Status == "succeeded").ToList();
            if (runs.Count < 2)
            {
                return null;
            }
            (newer, older) = (runs[0], runs[1]);
        }
        if (older is null || newer is null || older.ProjectId != newer.ProjectId)
        {
            return null;
        }
        if (older.Id > newer.Id)
        {
            (older, newer) = (newer, older);
        }
        return Build(older, await store.GetFindingsAsync(older.Id, ct).ConfigureAwait(false), newer, await store.GetFindingsAsync(newer.Id, ct).ConfigureAwait(false));
    }

    public static JobKind RetryKindOf(AuditRun run) => run.Mode == "deep" ? JobKind.ProjectAuditDeep : JobKind.ProjectAuditIncremental;
}
