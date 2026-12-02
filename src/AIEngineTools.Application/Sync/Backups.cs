using System.Globalization;
using System.Text.Json.Nodes;

namespace AIEngineTools.Application.Sync;

public sealed record BackupInfo(string Id, string Operation, DateTimeOffset CreatedAt, int Files);

// A backup records which files existed before an operation, so restoring also removes files the operation created.
public static class Backups
{
    private const int Keep = 15;

    public static string Create(string baseDir, string root, string op, IEnumerable<string> files)
    {
        var id = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + op;
        var dir = Path.Combine(root, id);
        var entries = new JsonArray();
        foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var rel = Path.GetRelativePath(baseDir, file);
            var existed = File.Exists(file);
            if (existed)
            {
                var dest = Path.Combine(dir, "files", rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest, true);
            }
            entries.Add(new JsonObject { ["rel"] = Files.Posix(rel), ["existed"] = existed });
        }
        Json.WriteNode(Path.Combine(dir, "manifest.json"), new JsonObject { ["id"] = id, ["op"] = op, ["createdAt"] = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture), ["entries"] = entries });
        foreach (var old in List(root).SkipLast(Keep))
        {
            Directory.Delete(Path.Combine(root, old.Id), true);
        }
        return id;
    }

    public static IReadOnlyList<BackupInfo> List(string root)
    {
        if (!Directory.Exists(root))
        {
            return [];
        }
        return Directory.EnumerateDirectories(root)
            .Where(d => !d.EndsWith(".rolled-back", StringComparison.Ordinal) && File.Exists(Path.Combine(d, "manifest.json")))
            .Select(d =>
            {
                var m = Json.ReadNode(Path.Combine(d, "manifest.json"))!;
                return new BackupInfo(Path.GetFileName(d), m["op"]?.GetValue<string>() ?? "?",
                    DateTimeOffset.Parse(m["createdAt"]!.GetValue<string>(), CultureInfo.InvariantCulture), m["entries"]?.AsArray().Count ?? 0);
            })
            .OrderBy(b => b.Id, StringComparer.Ordinal)
            .ToList();
    }

    public static IReadOnlyList<string> Restore(string baseDir, string root, string? id)
    {
        var all = List(root);
        var target = id ?? all.LastOrDefault()?.Id ?? throw new InvalidOperationException("no backup to restore");
        if (all.All(b => b.Id != target))
        {
            throw new InvalidOperationException($"backup not found: {target}");
        }
        var dir = Path.Combine(root, target);
        var manifest = Json.ReadNode(Path.Combine(dir, "manifest.json"))!;
        var done = new List<string>();
        foreach (var entry in manifest["entries"]!.AsArray())
        {
            var rel = entry!["rel"]!.GetValue<string>();
            var dest = Path.Combine(baseDir, rel);
            if (entry["existed"]!.GetValue<bool>())
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(Path.Combine(dir, "files", rel), dest, true);
                done.Add($"restored {rel}");
            }
            else if (File.Exists(dest))
            {
                File.Delete(dest);
                done.Add($"removed {rel}");
            }
        }
        Directory.Move(dir, dir + ".rolled-back");
        return done;
    }
}
