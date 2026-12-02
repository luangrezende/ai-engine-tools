using System.Text.RegularExpressions;
using AIEngineTools.Core.Framework;
using AIEngineTools.Core.Pending;
using AIEngineTools.Core.Security;

namespace AIEngineTools.Core.Learning;

public sealed record LearningCandidate(string Id, string Title, string Scope, string Body, string Evidence, string SourceProjectId, DateTimeOffset CreatedAt);

public sealed record SanitizationReport(bool Passed, IReadOnlyList<string> Problems);

// A lesson leaves its project only when nothing in it identifies the project, its people or its code.
public static partial class LearningSanitizer
{
    private const int MaxCodeLines = 15;

    public static SanitizationReport Check(LearningCandidate candidate, IEnumerable<string> privateTerms, IEnumerable<string> existingTitles)
    {
        var problems = new List<string>();
        var text = candidate.Title + "\n" + candidate.Body;
        if (string.IsNullOrWhiteSpace(candidate.Evidence))
        {
            problems.Add("no evidence (test, measurement or reproduced defect)");
        }
        foreach (var hit in SecretScanner.Scan(text))
        {
            problems.Add($"secret ({hit.Kind}) on line {hit.Line}");
        }
        if (AbsolutePath().IsMatch(text))
        {
            problems.Add("absolute machine path");
        }
        if (Email().IsMatch(text))
        {
            problems.Add("email address");
        }
        foreach (Match url in Url().Matches(text))
        {
            if (!AllowedDocs().IsMatch(url.Value))
            {
                problems.Add($"URL outside public documentation sources: {url.Value}");
            }
        }
        foreach (var term in privateTerms.Where(t => t.Length >= 3))
        {
            if (Regex.IsMatch(text, $@"(?<![\w-]){Regex.Escape(term)}(?![\w-])", RegexOptions.IgnoreCase))
            {
                problems.Add($"registered project name: {term}");
            }
        }
        foreach (Match block in CodeBlock().Matches(candidate.Body))
        {
            if (block.Value.Count(c => c == '\n') - 1 > MaxCodeLines)
            {
                problems.Add($"code block longer than {MaxCodeLines} lines (possibly proprietary code)");
            }
        }
        if (ResourceRules.LooksLikeInjection(text))
        {
            problems.Add("instruction matches a prompt injection pattern");
        }
        var key = PendingDocument.Normalize(candidate.Title);
        if (existingTitles.Any(t => PendingDocument.Normalize(t) == key))
        {
            problems.Add("duplicate of an already validated lesson");
        }
        return new SanitizationReport(problems.Count == 0, problems);
    }

    private static readonly string[] ProtectedTargets =
    [
        "framework/policies/",
        "framework/plugins/engineering-core/hooks/",
        "framework/plugins/engineering-core/lib/",
        "framework/config/permissions/",
        ".claude-plugin/",
    ];

    public static bool IsProtectedTarget(string relativePath) =>
        ProtectedTargets.Any(p => relativePath.Replace('\\', '/').StartsWith(p, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"\b[A-Za-z]:[\\/][^\s`'""]+|(?<![\w.])/(?:home|Users|mnt|var/lib)/[^\s`'""]+")]
    private static partial Regex AbsolutePath();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+\.[\w.-]+")]
    private static partial Regex Email();

    [GeneratedRegex(@"https?://[^\s)\]>""']+")]
    private static partial Regex Url();

    [GeneratedRegex(@"^https://(learn\.microsoft\.com|code\.claude\.com|docs\.anthropic\.com|developer\.mozilla\.org|www\.postgresql\.org|nodejs\.org|go\.dev|react\.dev|nextjs\.org|angular\.dev|playwright\.dev|owasp\.org|cheatsheetseries\.owasp\.org|www\.w3\.org|github\.com/(anthropics|microsoft|dotnet|modelcontextprotocol)/)", RegexOptions.IgnoreCase)]
    private static partial Regex AllowedDocs();

    [GeneratedRegex(@"```[\s\S]*?```")]
    private static partial Regex CodeBlock();
}
