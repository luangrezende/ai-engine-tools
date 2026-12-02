using System.Text.RegularExpressions;

namespace AIEngineTools.Core.Text;

public sealed record FormatCheck(bool Ok, IReadOnlyList<string> Problems);

// Checks the closing message format of the framework's communication policy (framework/policies/CORE.md).
// Accepts the English block (Done/Partial/Blocked, Pending) and the legacy Portuguese one.
public static partial class FinalResponse
{
    public static FormatCheck Check(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => Plain(l.TrimEnd())).Where(l => l.Length > 0).ToList();
        var problems = new List<string>();
        if (lines.Count == 0)
        {
            return new FormatCheck(false, ["empty response"]);
        }
        if (!Regex.IsMatch(lines[0], @"^(Done|Blocked|Partial|Concluído|Bloqueado|Parcial)\b"))
        {
            problems.Add("first line must be 'Done', 'Partial' or 'Blocked'");
        }
        var pendingIndex = lines.FindIndex(l => l.StartsWith("Pending", StringComparison.OrdinalIgnoreCase) || l.StartsWith("Pendências", StringComparison.OrdinalIgnoreCase));
        if (pendingIndex < 0)
        {
            problems.Add("missing 'Pending' section (or 'Pending: none')");
        }
        else
        {
            var inline = Regex.Match(lines[pendingIndex], @"^(?:Pending|Pendências):?\s*(.*)$", RegexOptions.IgnoreCase).Groups[1].Value.Trim();
            var items = lines.Skip(pendingIndex + 1).ToList();
            if (Regex.IsMatch(inline, @"^(none|nenhuma)\.?$", RegexOptions.IgnoreCase))
            {
                if (items.Count > 0)
                {
                    problems.Add("'Pending: none' takes no items after it");
                }
            }
            else
            {
                var entries = (inline.Length > 0 ? [inline] : Enumerable.Empty<string>()).Concat(items.Select(i => i.StartsWith("- ", StringComparison.Ordinal) ? i[2..] : i)).ToList();
                if (entries.Count == 0 || entries.Any(e => !PendingItem().IsMatch(e)) || items.Any(i => !i.StartsWith("- ", StringComparison.Ordinal)))
                {
                    problems.Add("pending items must be 'PEND-NNN: ...' (or NOT RUN/Blocker/Remaining)");
                }
            }
        }
        var body = lines.Skip(1).Take((pendingIndex < 0 ? lines.Count : pendingIndex) - 1).ToList();
        if (body.Count == 0 || body.Any(l => !l.StartsWith("- ", StringComparison.Ordinal)))
        {
            problems.Add("what was done and the validation go in '- ' items");
        }
        if (Regex.IsMatch(lines[0], @"^(Done|Concluído)\b") && body.Any(l => l.StartsWith("- Remaining", StringComparison.OrdinalIgnoreCase) || l.StartsWith("- Falta", StringComparison.OrdinalIgnoreCase)))
        {
            problems.Add("'Done' takes no 'Remaining': finish it, record it as pending, or use 'Partial'");
        }
        if (lines.Count > 12)
        {
            problems.Add($"response too long ({lines.Count} lines; target 3–6)");
        }
        if (Praise().IsMatch(text))
        {
            problems.Add("contains praise or promotional language");
        }
        return new FormatCheck(problems.Count == 0, problems);
    }

    private static string Plain(string line) => LeadingSymbols().Replace(line.Replace("**", string.Empty, StringComparison.Ordinal), string.Empty);

    [GeneratedRegex(@"^(PEND-\d+|NOT RUN|Blocker|Remaining|Bloqueio|Falta)")]
    private static partial Regex PendingItem();

    [GeneratedRegex(@"^[^\p{L}\p{N}\-]+")]
    private static partial Regex LeadingSymbols();

    [GeneratedRegex(@"\b(ótim[oa]|excelente|fico feliz|perfeito!|incrível|com prazer|great job|happy to|excellent|perfect!|amazing|awesome|glad to)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Praise();
}
