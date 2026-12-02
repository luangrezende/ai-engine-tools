using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AIEngineTools.Core.Text;

public static class Hashing
{
    public static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    // Git with core.autocrlf checks the same file out as LF on one machine and CRLF on another; hashing LF keeps
    // manifests written on either machine valid on both.
    public static string TextSha256(string text) => Sha256(NormalizeNewlines(text));

    public static string NormalizeNewlines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
}

public static class Tokens
{
    // Heuristic for pt-BR/English markdown; real counts come from Claude Code usage logs when available.
    // Line endings depend on the checkout (core.autocrlf), not on the content the model reads.
    public static int Estimate(string? text) => (int)Math.Ceiling((text?.Replace("\r\n", "\n", StringComparison.Ordinal).Length ?? 0) / 3.6);
}

public static class ManagedBlock
{
    public const string Begin = "<!-- BEGIN:ai-engine-tools -->";
    public const string End = "<!-- END:ai-engine-tools -->";

    public static string Upsert(string? text, string body)
    {
        var block = $"{Begin}\n{body.Trim()}\n{End}";
        var current = text ?? "";
        var start = current.IndexOf(Begin, StringComparison.Ordinal);
        var end = current.IndexOf(End, StringComparison.Ordinal);
        if (start >= 0 && end > start)
        {
            return current[..start] + block + current[(end + End.Length)..];
        }
        return current.TrimEnd() + (current.Trim().Length > 0 ? "\n\n" : "") + block + "\n";
    }

    public static string Remove(string text)
    {
        var start = text.IndexOf(Begin, StringComparison.Ordinal);
        var end = text.IndexOf(End, StringComparison.Ordinal);
        if (start < 0 || end < start)
        {
            return text;
        }
        return Regex.Replace(text[..start] + text[(end + End.Length)..], "\n{3,}", "\n\n").Trim() + "\n";
    }

    public static string? Body(string? text)
    {
        if (text is null)
        {
            return null;
        }
        var start = text.IndexOf(Begin, StringComparison.Ordinal);
        var end = text.IndexOf(End, StringComparison.Ordinal);
        return start < 0 || end < start ? null : text[(start + Begin.Length)..end].Trim();
    }
}

public static partial class PathTemplate
{
    public static string Expand(string template, IReadOnlyDictionary<string, string> roots) =>
        Path.GetFullPath(Variable().Replace(template, m => roots.TryGetValue(m.Groups[1].Value, out var v)
            ? v
            : Environment.GetEnvironmentVariable(m.Groups[1].Value) ?? throw new InvalidOperationException($"raiz ${{{m.Groups[1].Value}}} is not set")));

    // Longest matching root wins, so the shared catalog never stores a machine path.
    public static string? Contract(string absolute, IReadOnlyDictionary<string, string> roots)
    {
        var target = Path.GetFullPath(absolute).Replace('\\', '/').TrimEnd('/');
        (string Name, string Root)? best = null;
        foreach (var (name, root) in roots)
        {
            var r = Path.GetFullPath(root).Replace('\\', '/').TrimEnd('/');
            var inside = target.Equals(r, StringComparison.OrdinalIgnoreCase) || target.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase);
            if (inside && (best is null || r.Length > best.Value.Root.Length))
            {
                best = (name, r);
            }
        }
        return best is { } b ? "${" + b.Name + "}" + target[b.Root.Length..] : null;
    }

    [GeneratedRegex(@"\$\{(\w+)\}")]
    private static partial Regex Variable();
}

public readonly record struct SemVer(int Major, int Minor, int Patch, string? Pre) : IComparable<SemVer>
{
    public static SemVer Parse(string text)
    {
        var m = Regex.Match(text.Trim().TrimStart('^', '~', '=', '>', '<', ' ', 'v', 'V'),@"^(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:[-+]([0-9A-Za-z.-]+))?");
        if (!m.Success)
        {
            throw new FormatException($"invalid version: {text}");
        }
        int G(int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture) : 0;
        return new SemVer(G(1), G(2), G(3), m.Groups[4].Success ? m.Groups[4].Value : null);
    }

    public static bool TryParse(string? text, out SemVer version)
    {
        try
        {
            version = Parse(text ?? "");
            return true;
        }
        catch (FormatException)
        {
            version = default;
            return false;
        }
    }

    public int CompareTo(SemVer other)
    {
        var c = Major.CompareTo(other.Major);
        if (c == 0) c = Minor.CompareTo(other.Minor);
        if (c == 0) c = Patch.CompareTo(other.Patch);
        if (c == 0) c = (Pre is null ? 1 : 0).CompareTo(other.Pre is null ? 1 : 0);
        if (c == 0 && Pre is not null && other.Pre is not null) c = string.CompareOrdinal(Pre, other.Pre);
        return c;
    }

    public static bool operator <(SemVer a, SemVer b) => a.CompareTo(b) < 0;
    public static bool operator >(SemVer a, SemVer b) => a.CompareTo(b) > 0;
    public static bool operator <=(SemVer a, SemVer b) => a.CompareTo(b) <= 0;
    public static bool operator >=(SemVer a, SemVer b) => a.CompareTo(b) >= 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}" + (Pre is null ? "" : "-" + Pre);
}

public enum UpdateKind
{
    None,
    Patch,
    Minor,
    Major,
    Unknown,
}

public static class VersionDelta
{
    public static UpdateKind Classify(string current, string latest)
    {
        if (!SemVer.TryParse(current, out var a) || !SemVer.TryParse(latest, out var b))
        {
            return UpdateKind.Unknown;
        }
        if (b <= a) return UpdateKind.None;
        if (b.Major != a.Major) return UpdateKind.Major;
        // Below 1.0 SemVer promises nothing across minors (npm's ^0.2 stops before 0.3), so an auto-update would break.
        if (b.Minor != a.Minor) return a.Major == 0 ? UpdateKind.Major : UpdateKind.Minor;
        return UpdateKind.Patch;
    }
}
