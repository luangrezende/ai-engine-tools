using System.Text.Json.Serialization;
using AIEngineTools.Core.Text;

namespace AIEngineTools.Core.Audit;

[JsonConverter(typeof(JsonStringEnumConverter<AuditCategory>))]
public enum AuditCategory
{
    Security,
    Quality,
    Performance,
    Tests,
    Dependencies,
    UiUx,
    Accessibility,
    Architecture,
    Infrastructure,
    Documentation,
    Ai,
}

[JsonConverter(typeof(JsonStringEnumConverter<FindingClass>))]
public enum FindingClass
{
    AutoFix,
    Backlog,
    Authorization,
}

public sealed record Finding(
    string Rule,
    AuditCategory Category,
    string Priority,
    FindingClass Class,
    string Title,
    string Local,
    string Evidence,
    string? Fix = null)
{
    // One manifest can carry several majors; the package name (title prefix) keeps each one apart and stable across versions.
    public string Key => Rule == "dep-major" ? $"{Rule}|{Local}|{Title.Split(':')[0]}" : $"{Rule}|{Local}";
}

[JsonConverter(typeof(JsonStringEnumConverter<MeasureStatus>))]
public enum MeasureStatus
{
    Measured,
    NotMeasured,
    NotApplicable,
}

public sealed record CategoryResult(AuditCategory Category, MeasureStatus Status, int? Score, string Basis);

public sealed record HealthResult(int? Score, double Coverage, IReadOnlyList<CategoryResult> Categories)
{
    public string Display => Score is { } s ? $"{s} (coverage {Coverage:P0})" : "NOT MEASURED";
}

public static class HealthScore
{
    public static readonly IReadOnlyDictionary<AuditCategory, double> DefaultWeights = new Dictionary<AuditCategory, double>
    {
        [AuditCategory.Security] = 20,
        [AuditCategory.Quality] = 15,
        [AuditCategory.Performance] = 15,
        [AuditCategory.Tests] = 15,
        [AuditCategory.Dependencies] = 10,
        [AuditCategory.UiUx] = 7,
        [AuditCategory.Accessibility] = 3,
        [AuditCategory.Architecture] = 5,
        [AuditCategory.Infrastructure] = 5,
        [AuditCategory.Documentation] = 5,
        [AuditCategory.Ai] = 0,
    };

    public const double MinimumCoverage = 0.5;

    // Unknown categories and negative values are ignored so a typo in settings never silences a category.
    public static IReadOnlyDictionary<AuditCategory, double> WithOverrides(IReadOnlyDictionary<string, double>? overrides)
    {
        var merged = new Dictionary<AuditCategory, double>(DefaultWeights);
        foreach (var (name, value) in overrides ?? new Dictionary<string, double>())
        {
            if (Enum.TryParse<AuditCategory>(name, true, out var category) && value >= 0 && double.IsFinite(value))
            {
                merged[category] = value;
            }
        }
        return merged;
    }

    private static int Penalty(string priority) => priority switch
    {
        "P1" => 40,
        "P2" => 20,
        "P3" => 8,
        _ => 2,
    };

    // Not-applicable weight is redistributed; not-measured weight is not, so the score never rewards missing evidence.
    public static HealthResult Compute(
        IReadOnlyDictionary<AuditCategory, MeasureStatus> status,
        IEnumerable<Finding> findings,
        IReadOnlyDictionary<AuditCategory, double>? weights = null)
    {
        weights ??= DefaultWeights;
        var byCategory = findings.GroupBy(f => f.Category).ToDictionary(g => g.Key, g => g.ToList());
        var results = new List<CategoryResult>();
        double applicable = 0, measuredWeight = 0, weighted = 0;
        foreach (var category in Enum.GetValues<AuditCategory>())
        {
            var weight = weights.GetValueOrDefault(category, 0);
            var st = status.GetValueOrDefault(category, MeasureStatus.NotMeasured);
            if (st == MeasureStatus.NotApplicable)
            {
                results.Add(new CategoryResult(category, st, null, "not applicable"));
                continue;
            }
            applicable += weight;
            if (st == MeasureStatus.NotMeasured)
            {
                results.Add(new CategoryResult(category, st, null, "not measured"));
                continue;
            }
            var list = byCategory.GetValueOrDefault(category) ?? [];
            var score = Math.Max(0, 100 - list.Sum(f => Penalty(f.Priority)));
            results.Add(new CategoryResult(category, st, score, list.Count == 0 ? "no findings" : $"{Plural.Count(list.Count, "finding")}"));
            measuredWeight += weight;
            weighted += score * weight;
        }
        var coverage = applicable == 0 ? 0 : measuredWeight / applicable;
        int? total = measuredWeight == 0 || coverage < MinimumCoverage ? null : (int)Math.Round(weighted / measuredWeight);
        return new HealthResult(total, coverage, results);
    }
}
