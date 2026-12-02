namespace AIEngineTools.Application.Operations;

public sealed record Notice(string Category, string Title, string Message, string Level, string? Key);

// Several events of the same kind inside one worker cycle become one toast, and a repeated key (the same failing job,
// the same pending authorization) is announced once per quiet window instead of on every cycle.
public sealed class NoticeQueue(INotifier notifier, HubSettings settings, IClock clock)
{
    public static readonly TimeSpan QuietWindow = TimeSpan.FromMinutes(30);
    private readonly Lock gate = new();
    private readonly List<Notice> pending = [];
    private readonly Dictionary<string, DateTimeOffset> announced = new(StringComparer.Ordinal);

    public void Add(string category, string title, string message, string level = "info", string? key = null)
    {
        lock (gate)
        {
            pending.Add(new Notice(category, title, message, level, key));
        }
    }

    public IReadOnlyList<Notice> Flush()
    {
        List<Notice> batch;
        lock (gate)
        {
            batch = [.. pending];
            pending.Clear();
            var now = clock.Now;
            batch = batch.Where(n => n.Key is null || !announced.TryGetValue(n.Key, out var at) || now - at >= QuietWindow).ToList();
            foreach (var n in batch.Where(n => n.Key is not null))
            {
                announced[n.Key!] = now;
            }
        }
        var sent = new List<Notice>();
        foreach (var group in batch.GroupBy(n => n.Category))
        {
            var items = group.ToList();
            var level = items.Any(n => n.Level == "error") ? "error" : items.Any(n => n.Level == "warning") ? "warning" : "info";
            var notice = items.Count == 1
                ? items[0]
                : new Notice(group.Key, $"{items[0].Title} (+{items.Count - 1})", string.Join("\n", items.Take(3).Select(n => n.Message)) + (items.Count > 3 ? $"\n… and {items.Count - 3} more" : ""), level, null);
            sent.Add(notice);
            if (settings.Notifications)
            {
                notifier.Notify(notice.Title, notice.Message, notice.Level);
            }
        }
        return sent;
    }
}
