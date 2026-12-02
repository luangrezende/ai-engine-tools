using System.Globalization;
using System.Text;
using System.Text.Json;
using AIEngineTools.Application.Registry;
using AIEngineTools.Core.Text;

namespace AIEngineTools.Application.Usage;

public sealed record UsageSummary(long Input, long Output, long CacheRead, long CacheWrite, int Messages, int Sessions, IReadOnlyList<UsageGroup> ByProject,
    IReadOnlyList<UsageGroup> ByModel, double? TheoreticalCostUsd, string CostBasis);

public sealed record UsageGroup(string Key, long Input, long Output, long CacheRead, long CacheWrite, int Messages, int Sessions, double? CostUsd);

public sealed record IngestResult(int Files, int Lines, int Messages, int Skipped);

// Reads token usage that Claude Code records in its local session logs (assistant messages with "usage"). Only counts
// leave the file: no prompt text, no paths; the working directory is mapped to a registered project id or "other".
public sealed class UsageService(HubPaths paths, IHubStore store, ProjectRegistry registry)
{
    // Claude Code writes one log line per content block of a response, each repeating the same usage; a response is
    // counted once by message id. Rows ingested before this rule counted every block; they move to usage_v1 (logs
    // Claude Code already deleted cannot be read again) and the totals are rebuilt once from the logs still on disk.
    private const string SchemaKey = "usage-schema";
    private const string Schema = "2";
    private const int SeenWindow = 256;

    public async Task<IngestResult> IngestAsync(CancellationToken ct)
    {
        var root = Path.Combine(paths.ClaudeConfigDir, "projects");
        if (!Directory.Exists(root))
        {
            return new IngestResult(0, 0, 0, 0);
        }
        if (await store.GetValueAsync(SchemaKey, ct).ConfigureAwait(false) != Schema)
        {
            await store.ResetUsageAsync(ct).ConfigureAwait(false);
            await store.SetValueAsync(SchemaKey, Schema, ct).ConfigureAwait(false);
        }
        var projects = registry.List().Where(p => p.Directory is not null).Select(p => (p.Id, Dir: p.Directory!.TrimEnd('\\', '/'))).OrderByDescending(p => p.Dir.Length).ToList();
        int files = 0, lines = 0, messages = 0, skipped = 0;
        foreach (var file in Directory.EnumerateFiles(root, "*.jsonl", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var key = "usage-offset:" + Hashing.Sha256(file)[..16];
            var offset = long.TryParse(await store.GetValueAsync(key, ct).ConfigureAwait(false), CultureInfo.InvariantCulture, out var o) ? o : 0;
            var info = new FileInfo(file);
            if (info.Length <= offset)
            {
                continue;
            }
            files++;
            var seenKey = "usage-seen:" + Hashing.Sha256(file)[..16];
            var recent = new List<string>((await store.GetValueAsync(seenKey, ct).ConfigureAwait(false) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries));
            var seen = new HashSet<string>(recent, StringComparer.Ordinal);
            var rows = new Dictionary<(string, string, string, string), UsageRow>();
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Seek(offset, SeekOrigin.Begin);
            var consumed = offset;
            await foreach (var (line, end) in CompleteLinesAsync(stream, offset, ct).ConfigureAwait(false))
            {
                consumed = end;
                lines++;
                if (!line.Contains("\"usage\"", StringComparison.Ordinal))
                {
                    continue;
                }
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var r = doc.RootElement;
                    if (!r.TryGetProperty("message", out var message) || !message.TryGetProperty("usage", out var usage))
                    {
                        continue;
                    }
                    long L(string name) => usage.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
                    var model = message.TryGetProperty("model", out var m) ? m.GetString() ?? "?" : "?";
                    if (model == "<synthetic>")
                    {
                        continue;
                    }
                    var id = message.TryGetProperty("id", out var mid) ? mid.GetString() : null;
                    if (id is not null)
                    {
                        if (!seen.Add(id))
                        {
                            continue;
                        }
                        recent.Add(id);
                    }
                    var day = r.TryGetProperty("timestamp", out var ts) && DateTimeOffset.TryParse(ts.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                        ? at.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        : DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    var cwd = r.TryGetProperty("cwd", out var c) ? (c.GetString() ?? "").TrimEnd('\\', '/') : "";
                    var project = projects.FirstOrDefault(p => cwd.Equals(p.Dir, StringComparison.OrdinalIgnoreCase) || cwd.StartsWith(p.Dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).Id ?? "other";
                    var session = r.TryGetProperty("sessionId", out var s) ? Hashing.Sha256(s.GetString() ?? "")[..12] : "?";
                    var k = (day, project, model, session);
                    var prev = rows.GetValueOrDefault(k) ?? new UsageRow(day, project, model, session, 0, 0, 0, 0, 0);
                    rows[k] = prev with
                    {
                        Input = prev.Input + L("input_tokens"),
                        Output = prev.Output + L("output_tokens"),
                        CacheRead = prev.CacheRead + L("cache_read_input_tokens"),
                        CacheWrite = prev.CacheWrite + L("cache_creation_input_tokens"),
                        Messages = prev.Messages + 1,
                    };
                    messages++;
                }
                catch (JsonException)
                {
                    skipped++;
                }
            }
            if (rows.Count > 0)
            {
                await store.AddUsageAsync([.. rows.Values], ct).ConfigureAwait(false);
            }
            await store.SetValueAsync(seenKey, string.Join('\n', recent.TakeLast(SeenWindow)), ct).ConfigureAwait(false);
            await store.SetValueAsync(key, consumed.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
        }
        return new IngestResult(files, lines, messages, skipped);
    }

    // Memory stays bounded by the longest line; a trailing line without '\n' is still being written and is left for the next run.
    internal static async IAsyncEnumerable<(string Line, long End)> CompleteLinesAsync(Stream stream, long start,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var buffer = new byte[1 << 16];
        using var pending = new MemoryStream();
        var position = start;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            var from = 0;
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] != (byte)'\n')
                {
                    continue;
                }
                pending.Write(buffer, from, i - from);
                position += pending.Length + 1;
                var text = Encoding.UTF8.GetString(pending.GetBuffer(), 0, (int)pending.Length).TrimEnd('\r');
                pending.SetLength(0);
                from = i + 1;
                yield return (text, position);
            }
            pending.Write(buffer, from, read - from);
        }
    }

    public async Task<UsageSummary> SummaryAsync(string? fromDay, HubSettings settings, CancellationToken ct)
    {
        var rows = await store.GetUsageAsync(fromDay, ct).ConfigureAwait(false);
        double? Cost(IEnumerable<UsageRow> list)
        {
            double total = 0;
            foreach (var row in list)
            {
                var price = settings.PricePerMTokUsd.FirstOrDefault(p => row.Model.Contains(p.Key, StringComparison.OrdinalIgnoreCase)).Value;
                if (price is not { Length: 4 })
                {
                    return null;
                }
                total += (row.Input * price[0] + row.Output * price[1] + row.CacheRead * price[2] + row.CacheWrite * price[3]) / 1_000_000d;
            }
            return total;
        }
        UsageGroup Group(string key, IEnumerable<UsageRow> list)
        {
            var l = list.ToList();
            return new UsageGroup(key, l.Sum(r => r.Input), l.Sum(r => r.Output), l.Sum(r => r.CacheRead), l.Sum(r => r.CacheWrite), l.Sum(r => r.Messages),
                l.Select(r => r.Session).Distinct().Count(), Cost(l));
        }
        var cost = Cost(rows);
        var basis = settings.PricePerMTokUsd.Count == 0
            ? "theoretical cost NOT MEASURED: set prices per MTok in Settings"
            : settings.Billing == "subscription"
                ? "theoretical cost at API prices; usage covered by the subscription is not a real charge"
                : "estimate at the configured API price";
        return new UsageSummary(rows.Sum(r => r.Input), rows.Sum(r => r.Output), rows.Sum(r => r.CacheRead), rows.Sum(r => r.CacheWrite), rows.Sum(r => r.Messages),
            rows.Select(r => r.Session).Distinct().Count(),
            rows.GroupBy(r => r.Project).Select(g => Group(g.Key, g)).OrderByDescending(g => g.Input + g.Output + g.CacheRead).ToList(),
            rows.GroupBy(r => r.Model).Select(g => Group(g.Key, g)).OrderByDescending(g => g.Input + g.Output + g.CacheRead).ToList(),
            cost, basis);
    }
}
