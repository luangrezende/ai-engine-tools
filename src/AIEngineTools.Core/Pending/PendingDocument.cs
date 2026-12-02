using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AIEngineTools.Core.Pending;

public sealed class PendingItem
{
    public required string Id { get; init; }
    public required int Number { get; init; }
    public required string Title { get; set; }
    public required string Section { get; set; }
    public Dictionary<string, string> Fields { get; } = new(StringComparer.Ordinal);
    public List<string> Extra { get; } = [];

    public string Priority => Fields.GetValueOrDefault("Priority", "P4");
    public string? Category => Fields.GetValueOrDefault("Category");
    public string? Local => Fields.GetValueOrDefault("Location");
    public string Problem => Fields.GetValueOrDefault("Problem", "");
    public string Evidence => Fields.GetValueOrDefault("Evidence", "");
    public bool IsOpen => Section == PendingDocument.OpenSection;
}

public sealed record PendingEntry(string Title, string Priority, string Local, string Problem, string? Category = null, string? Impact = null,
    string? Evidence = null, string? Solution = null, string? Origin = null);

public sealed record PendingChange(string Id, string Status);

public enum PendingFormat
{
    Framework,
    List,
}

// Format of PENDING.md: "## Open" / "## Resolved" with "### PEND-NNN — Title" items. Text above "## Open"
// and unknown "##" sections belong to the owner and are written back verbatim.
// Legacy PENDENCIAS.md files (Portuguese labels and headings) parse into the same English field names and are
// written back in Portuguese, so a file never mixes languages.
// Repositories that keep the bullet format ("- **Title (date):** text") are read as-is and only ever appended to,
// so the hub never rewrites a file whose layout it does not own.
public sealed partial class PendingDocument
{
    public static readonly string[] Priorities = ["P1", "P2", "P3", "P4"];
    public const string NoPriority = "no priority";
    public const string OpenSection = "Open";
    public const string ResolvedSection = "Resolved";

    // Portuguese legacy label -> canonical English field name. English labels map to themselves.
    private static readonly Dictionary<string, string> LegacyLabels = new(StringComparer.Ordinal)
    {
        ["Prioridade"] = "Priority",
        ["Categoria"] = "Category",
        ["Data"] = "Date",
        ["Local"] = "Location",
        ["Problema"] = "Problem",
        ["Impacto"] = "Impact",
        ["Evidência"] = "Evidence",
        ["Solução sugerida"] = "Suggested fix",
        ["Origem"] = "Source",
        ["Status"] = "Status",
        ["Resolvido"] = "Resolved",
        ["Atualização"] = "Update",
        ["Auditoria"] = "Audit",
    };

    private static readonly string[] EnglishLabels = ["Priority", "Category", "Date", "Location", "Problem", "Impact", "Evidence", "Suggested fix", "Source", "Status", "Resolved", "Update", "Audit"];
    private static readonly Dictionary<string, string> LabelToLegacy = LegacyLabels.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.Ordinal);

    private readonly bool portuguese;
    private readonly string head;
    private readonly List<string> others;
    private readonly List<string> appended = [];

    public List<PendingItem> Items { get; }

    public PendingFormat Format { get; }

    private PendingDocument(string head, List<PendingItem> items, List<string> others, bool portuguese, PendingFormat format = PendingFormat.Framework)
    {
        this.portuguese = portuguese;
        this.head = head;
        Items = items;
        this.others = others;
        Format = format;
    }

    public IEnumerable<PendingItem> Open => Items.Where(i => i.IsOpen);

    private static string? CanonicalLabel(string label) =>
        LegacyLabels.GetValueOrDefault(label) ?? (EnglishLabels.Contains(label) ? label : null);

    public static PendingDocument Parse(string? markdown)
    {
        var text = (markdown ?? "# Pending\n\n").Replace("\r\n", "\n");
        var lines = text.Split('\n');
        var portuguese = LegacyHeading().IsMatch(text);
        if (!OpenHeading().IsMatch(text) && !lines.Any(l => ItemHeading().IsMatch(l))
            && lines.Any(l => ListItem().IsMatch(l) || SectionHeading().Match(l) is { Success: true } s && HeadingItem().IsMatch(s.Groups[1].Value.Trim())))
        {
            return ParseList(text, LegacyListText().IsMatch(text));
        }
        var index = OpenHeading().Match(text) is { Success: true } m ? m.Index : -1;
        var head = index == -1 ? text.TrimEnd() + "\n\n" : text[..index];
        var items = new List<PendingItem>();
        var others = new List<string>();
        string? section = null;
        PendingItem? current = null;
        foreach (var line in text.Split('\n'))
        {
            var heading = SectionHeading().Match(line);
            if (heading.Success)
            {
                var name = heading.Groups[1].Value.Split(' ')[0];
                section = name switch
                {
                    "Abertas" or "Open" => OpenSection,
                    "Resolvidas" or "Resolved" => ResolvedSection,
                    _ => "other",
                };
                current = null;
                if (section == "other")
                {
                    others.Add(line);
                }
                continue;
            }
            if (section is null)
            {
                continue;
            }
            if (section == "other")
            {
                others.Add(line);
                continue;
            }
            var itemHead = ItemHeading().Match(line);
            if (itemHead.Success)
            {
                current = new PendingItem
                {
                    Id = itemHead.Groups[1].Value,
                    Number = int.Parse(itemHead.Groups[2].Value, CultureInfo.InvariantCulture),
                    Title = itemHead.Groups[3].Value.Trim(),
                    Section = section,
                };
                items.Add(current);
                continue;
            }
            if (current is null)
            {
                continue;
            }
            var field = FieldLine().Match(line);
            if (field.Success && CanonicalLabel(field.Groups[1].Value.Trim()) is { } label)
            {
                current.Fields[label] = field.Groups[2].Value;
            }
            else if (line.Trim().Length > 0)
            {
                current.Extra.Add(line);
            }
        }
        return new PendingDocument(head, items, others, portuguese);
    }

    private static PendingDocument ParseList(string text, bool portuguese)
    {
        var items = new List<PendingItem>();
        var heading = "";
        PendingItem? current = null;
        PendingItem? block = null;
        foreach (var line in text.Split('\n'))
        {
            if (SectionHeading().Match(line) is { Success: true } h)
            {
                heading = h.Groups[1].Value.Trim();
                current = null;
                block = null;
                if (HeadingItem().Match(heading) is { Success: true } hi)
                {
                    var number = items.Count + 1;
                    var title = hi.Groups[1].Value.Trim();
                    block = new PendingItem
                    {
                        Id = $"ITEM-{number:000}",
                        Number = number,
                        Title = title,
                        Section = ResolvedTitle().IsMatch(title) ? ResolvedSection : OpenSection,
                    };
                    block.Fields["Priority"] = NoPriority;
                    block.Fields["Category"] = "general";
                    if (DateToken().Match(heading) is { Success: true } d)
                    {
                        block.Fields["Date"] = d.Value;
                    }
                    items.Add(block);
                }
                continue;
            }
            if (block is not null && ReadBlockLine(block, line))
            {
                current = null;
                continue;
            }
            if (ListItem().Match(line) is { Success: true } m)
            {
                var title = m.Groups[1].Value.Trim().TrimEnd(':', '.').Trim();
                var body = m.Groups[2].Value.Trim();
                var number = items.Count + 1;
                current = new PendingItem
                {
                    Id = $"ITEM-{number:000}",
                    Number = number,
                    Title = title,
                    Section = ResolvedHeading().IsMatch(heading) || ResolvedTitle().IsMatch(title) ? ResolvedSection : OpenSection,
                };
                current.Fields["Priority"] = PriorityToken().Match(title + " " + body) is { Success: true } p ? p.Value : NoPriority;
                current.Fields["Category"] = heading.Length > 0 ? heading : "general";
                if (DateToken().Match(title + " " + heading) is { Success: true } d)
                {
                    current.Fields["Date"] = d.Value;
                }
                current.Fields["Problem"] = body;
                items.Add(current);
                continue;
            }
            if (current is not null && line.StartsWith(' ') && line.Trim().Length > 0)
            {
                current.Fields["Problem"] = (current.Fields["Problem"] + " " + line.Trim()).Trim();
            }
            else
            {
                current = null;
            }
        }
        return new PendingDocument(text, items, [], portuguese, PendingFormat.List);
    }

    // Inside a "## PEND-id — title" block, bold labels are fields of that item; a label carrying its own date or
    // priority is an item appended by the hub and is read as a separate list item.
    private static bool ReadBlockLine(PendingItem block, string line)
    {
        if (Checkbox().Match(line) is { Success: true } box)
        {
            block.Section = box.Groups[1].Value.Trim().Length > 0 ? ResolvedSection : block.Section;
            return true;
        }
        if (BoldField().Match(line) is not { Success: true } f)
        {
            return false;
        }
        var label = f.Groups[1].Value.Trim();
        if (DateToken().IsMatch(label) || PriorityToken().IsMatch(label))
        {
            return false;
        }
        var value = f.Groups[2].Value.Trim();
        switch (label)
        {
            case "Prioridade" or "Priority":
                block.Fields["Priority"] = PriorityToken().Match(value) is { Success: true } p ? p.Value : PriorityFromWord(value);
                break;
            case "Local" or "Location":
                block.Fields["Location"] = value;
                break;
            case "Tipo" or "Type":
                block.Fields["Category"] = value;
                break;
            case "Achado" or "Problema" or "Finding" or "Problem":
                block.Fields["Problem"] = value;
                break;
            case "Status" or "Estado" or "State" when ResolvedHeading().IsMatch(value):
                block.Section = ResolvedSection;
                break;
        }
        return true;
    }

    private static string PriorityFromWord(string value) => value.Trim().ToLowerInvariant() switch
    {
        var v when v.StartsWith("crít", StringComparison.Ordinal) || v.StartsWith("crit", StringComparison.Ordinal) => "P1",
        var v when v.StartsWith("alta", StringComparison.Ordinal) || v.StartsWith("high", StringComparison.Ordinal) => "P2",
        var v when v.StartsWith("média", StringComparison.Ordinal) || v.StartsWith("media", StringComparison.Ordinal) => "P3",
        var v when v.StartsWith("baixa", StringComparison.Ordinal) || v.StartsWith("low", StringComparison.Ordinal) => "P4",
        _ => NoPriority,
    };

    private PendingChange AddToList(PendingEntry entry, DateOnly today)
    {
        var key = Normalize(entry.Title);
        if (Open.FirstOrDefault(i => Normalize(i.Title).Contains(key, StringComparison.Ordinal)) is { } existing)
        {
            return new PendingChange(existing.Id, "exists");
        }
        var date = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var line = new StringBuilder($"- **{entry.Title.Trim()} ({date}, {entry.Priority}):** {entry.Problem.Trim().TrimEnd('.')}. {(portuguese ? "Local" : "Location")}: `{entry.Local}`.");
        if (entry.Evidence is { Length: > 0 } evidence)
        {
            line.Append(portuguese ? " Evidência: " : " Evidence: ").Append(evidence.Trim().TrimEnd('.')).Append('.');
        }
        if (entry.Solution is { Length: > 0 } solution)
        {
            line.Append(portuguese ? " Como fechar: " : " How to close: ").Append(solution.Trim().TrimEnd('.')).Append('.');
        }
        if (entry.Origin is { Length: > 0 } origin)
        {
            line.Append(portuguese ? " Origem: " : " Source: ").Append(origin.Trim().TrimEnd('.')).Append('.');
        }
        appended.Add(line.ToString());
        var number = Items.Count + 1;
        var item = new PendingItem { Id = $"ITEM-{number:000}", Number = number, Title = entry.Title.Trim(), Section = OpenSection };
        item.Fields["Priority"] = entry.Priority;
        item.Fields["Date"] = date;
        item.Fields["Problem"] = entry.Problem;
        Items.Add(item);
        return new PendingChange(item.Id, "created");
    }

    public PendingChange Add(PendingEntry entry, DateOnly today)
    {
        if (Format == PendingFormat.List && Priorities.Contains(entry.Priority) && !string.IsNullOrWhiteSpace(entry.Title)
            && !string.IsNullOrWhiteSpace(entry.Local) && !string.IsNullOrWhiteSpace(entry.Problem))
        {
            return AddToList(entry, today);
        }
        if (!Priorities.Contains(entry.Priority))
        {
            throw new ArgumentException($"invalid priority: {entry.Priority} (use P1..P4)");
        }
        if (string.IsNullOrWhiteSpace(entry.Title) || string.IsNullOrWhiteSpace(entry.Local) || string.IsNullOrWhiteSpace(entry.Problem))
        {
            throw new ArgumentException("title, location and problem are required");
        }
        var key = Normalize(entry.Title);
        var duplicate = Open.FirstOrDefault(i => Normalize(i.Title) == key
            || (Normalize(i.Local) == Normalize(entry.Local) && Normalize(i.Fields.GetValueOrDefault("Problem")) == Normalize(entry.Problem)));
        var date = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (duplicate is not null)
        {
            var notes = new List<string>();
            if (Normalize(entry.Problem) != Normalize(duplicate.Fields.GetValueOrDefault("Problem")))
            {
                notes.Add(entry.Problem);
            }
            if (entry.Evidence is { Length: > 0 } ev && Normalize(ev) != Normalize(duplicate.Fields.GetValueOrDefault("Evidence")))
            {
                notes.Add($"{(portuguese ? "evidência" : "evidence")}: {ev}");
            }
            if (notes.Count > 0)
            {
                duplicate.Fields["Update"] = $"{date} {string.Join("; ", notes)}";
            }
            if (Array.IndexOf(Priorities, entry.Priority) < Array.IndexOf(Priorities, duplicate.Priority))
            {
                duplicate.Fields["Priority"] = entry.Priority;
            }
            return new PendingChange(duplicate.Id, "updated");
        }
        var number = Items.Count == 0 ? 1 : Items.Max(i => i.Number) + 1;
        var item = new PendingItem { Id = $"PEND-{number:000}", Number = number, Title = entry.Title.Trim(), Section = OpenSection };
        item.Fields["Priority"] = entry.Priority;
        item.Fields["Category"] = entry.Category ?? (portuguese ? "geral" : "general");
        item.Fields["Date"] = date;
        item.Fields["Location"] = entry.Local;
        item.Fields["Problem"] = entry.Problem;
        item.Fields["Impact"] = entry.Impact ?? (portuguese ? "não avaliado" : "not assessed");
        item.Fields["Evidence"] = entry.Evidence ?? (portuguese ? "não registrada" : "not recorded");
        item.Fields["Suggested fix"] = entry.Solution ?? (portuguese ? "a definir" : "to be decided");
        item.Fields["Source"] = entry.Origin ?? (portuguese ? "preexistente" : "preexisting");
        Items.Add(item);
        return new PendingChange(item.Id, "created");
    }

    public PendingChange Resolve(string id, string evidence, DateOnly today)
    {
        if (string.IsNullOrWhiteSpace(evidence))
        {
            throw new ArgumentException("evidence is required to resolve (command, test or commit)");
        }
        if (Format == PendingFormat.List)
        {
            throw new InvalidOperationException("file uses the repository's list format: mark the item as resolved in the file itself");
        }
        var item = Open.FirstOrDefault(i => i.Id == id) ?? throw new InvalidOperationException($"open pending item not found: {id}");
        item.Section = ResolvedSection;
        item.Fields["Resolved"] = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        item.Fields["Evidence"] = evidence;
        return new PendingChange(id, "resolved");
    }

    public string Render()
    {
        if (Format == PendingFormat.List)
        {
            if (appended.Count == 0)
            {
                return head;
            }
            var lines = head.TrimEnd().Split('\n').ToList();
            var resolvedAt = lines.FindIndex(l => SectionHeading().Match(l) is { Success: true } h && ResolvedHeading().IsMatch(h.Groups[1].Value.Trim()));
            if (resolvedAt < 0)
            {
                return string.Join("\n", lines) + "\n" + string.Join("\n", appended) + "\n";
            }
            var insertAt = resolvedAt;
            while (insertAt > 0 && lines[insertAt - 1].Trim().Length == 0)
            {
                insertAt--;
            }
            lines.InsertRange(insertAt, appended);
            return string.Join("\n", lines) + "\n";
        }
        var sb = new StringBuilder(head);
        sb.Append(portuguese ? "## Abertas\n\n" : "## Open\n\n");
        foreach (var item in Open.OrderBy(i => Array.IndexOf(Priorities, i.Priority)).ThenBy(i => i.Number))
        {
            AppendItem(sb, item, portuguese);
        }
        sb.Append(portuguese ? "## Resolvidas\n\n" : "## Resolved\n\n");
        foreach (var item in Items.Where(i => !i.IsOpen))
        {
            AppendItem(sb, item, portuguese);
        }
        foreach (var line in others)
        {
            sb.Append(line).Append('\n');
        }
        return Regex.Replace(sb.ToString(), "\n{3,}", "\n\n").TrimEnd() + "\n";
    }

    private static void AppendItem(StringBuilder sb, PendingItem item, bool portuguese)
    {
        sb.Append("### ").Append(item.Id).Append(" — ").Append(item.Title).Append('\n');
        foreach (var (k, v) in item.Fields)
        {
            sb.Append("- ").Append(portuguese ? LabelToLegacy.GetValueOrDefault(k, k) : k).Append(": ").Append(v).Append('\n');
        }
        foreach (var line in item.Extra)
        {
            sb.Append(line).Append('\n');
        }
        sb.Append('\n');
    }

    public static string Normalize(string? text)
    {
        var decomposed = (text ?? "").ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }
            sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    [GeneratedRegex(@"^##\s+(?:Abertas|Open)\b", RegexOptions.Multiline)]
    private static partial Regex OpenHeading();

    [GeneratedRegex(@"^##\s+Abertas\b|^##\s+Resolvidas\b|^#\s+Pendências\b", RegexOptions.Multiline)]
    private static partial Regex LegacyHeading();

    [GeneratedRegex(@"pendência|abertas|resolvid|como fechar|\bLocal:", RegexOptions.IgnoreCase)]
    private static partial Regex LegacyListText();

    [GeneratedRegex(@"^##\s+(.+?)\s*$")]
    private static partial Regex SectionHeading();

    [GeneratedRegex(@"^###\s+(PEND-(\d+))\s+[—-]\s+(.+?)\s*$")]
    private static partial Regex ItemHeading();

    [GeneratedRegex(@"^-\s+([^:]+):\s?(.*)$")]
    private static partial Regex FieldLine();

    // A one-word bold label ("- **Type:** Bug") is a field of another layout, not an item title.
    [GeneratedRegex(@"^-\s+\*\*([^*\s][^*]*?\s[^*]*?)\*\*\s*[:.]?\s*(.*)$")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"\bP[1-4]\b")]
    private static partial Regex PriorityToken();

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}")]
    private static partial Regex DateToken();

    [GeneratedRegex(@"\((?:resolvid|fechad|conclu|resolved|closed|done|complet)[^)]*\)|\[(?:resolvid|fechad|conclu|resolved|closed|done|complet)[^\]]*\]|^~~|[,;—–]\s*(?:resolvid|fechad|conclu|resolved|closed|done|complet)", RegexOptions.IgnoreCase)]
    private static partial Regex ResolvedTitle();

    [GeneratedRegex(@"^PEND-[\w.-]+\s+[—–-]\s+(.+)$")]
    private static partial Regex HeadingItem();

    [GeneratedRegex(@"^-\s+\[([ xX]?)\]")]
    private static partial Regex Checkbox();

    [GeneratedRegex(@"^-\s+\*\*([^*]+?):?\*\*\s*:?\s*(.*)$")]
    private static partial Regex BoldField();

    [GeneratedRegex(@"^(?:resolvid|fechad|conclu|resolved|closed|done|complet)", RegexOptions.IgnoreCase)]
    private static partial Regex ResolvedHeading();
}
