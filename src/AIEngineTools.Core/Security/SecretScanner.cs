using System.Text.RegularExpressions;

namespace AIEngineTools.Core.Security;

public sealed record SecretHit(string Kind, int Line);

// Same patterns as the guard hook (framework/plugins/engineering-core/lib/rules.mjs); both are tested on the same fixtures.
public static partial class SecretScanner
{
    private static readonly (string Kind, Regex Pattern)[] Patterns =
    [
        ("private-key", new Regex(@"-----BEGIN (?:RSA |EC |OPENSSH |DSA |PGP )?PRIVATE KEY-----", RegexOptions.Compiled)),
        ("aws-access-key", new Regex(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b", RegexOptions.Compiled)),
        ("github-token", new Regex(@"\b(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{36,}\b|\bgithub_pat_[A-Za-z0-9_]{60,}\b", RegexOptions.Compiled)),
        ("anthropic-key", new Regex(@"\bsk-ant-[A-Za-z0-9_-]{30,}\b", RegexOptions.Compiled)),
        ("openai-key", new Regex(@"\bsk-(?:proj-)?[A-Za-z0-9_-]{32,}\b", RegexOptions.Compiled)),
        ("slack-token", new Regex(@"\bxox[abpors]-[A-Za-z0-9-]{10,}\b", RegexOptions.Compiled)),
        ("google-api-key", new Regex(@"\bAIza[0-9A-Za-z_-]{35}\b", RegexOptions.Compiled)),
        ("stripe-key", new Regex(@"\b(?:sk|rk)_live_[0-9A-Za-z]{20,}\b", RegexOptions.Compiled)),
        ("jwt", new Regex(@"\beyJ[A-Za-z0-9_-]{10,}\.eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\b", RegexOptions.Compiled)),
        ("connection-string-password", new Regex(@"\b(?:postgres(?:ql)?|mysql|mongodb(?:\+srv)?|redis|amqps?)://[^:\s/]+:(?!\$\{|\{\{|<|password\b|senha\b|changeme\b|\*+@)[^@\s]{4,}@", RegexOptions.Compiled | RegexOptions.IgnoreCase)),
        ("password-assignment", new Regex(@"\b(?:password|passwd|pwd|secret|api[_-]?key|token)\s*[:=]\s*[""'](?!\$\{|\{\{|<|changeme|example|dummy|test|xxx|\*+)[^""'\s]{12,}[""']", RegexOptions.Compiled | RegexOptions.IgnoreCase)),
    ];

    public static IReadOnlyList<SecretHit> Scan(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }
        var hits = new List<SecretHit>();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains("aiet:allow-secret", StringComparison.Ordinal))
            {
                continue;
            }
            foreach (var (kind, pattern) in Patterns)
            {
                if (pattern.IsMatch(lines[i]))
                {
                    hits.Add(new SecretHit(kind, i + 1));
                }
            }
        }
        return hits;
    }

    public static bool IsSecretFileName(string path) => SecretFile().IsMatch(path.Replace('\\', '/'));

    // A public key, a certificate or an env file whose variables are all bundled into the client by design
    // (VITE_, NEXT_PUBLIC_...) has a credential-like name but nothing to rotate.
    public static bool HasOnlyPublicContent(string? content)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Contains("PRIVATE KEY", StringComparison.Ordinal))
        {
            return false;
        }
        if (PublicPemBlock().IsMatch(content))
        {
            return true;
        }
        var assignments = content.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToList();
        return assignments.Count > 0 && assignments.All(l => PublicEnvAssignment().IsMatch(l));
    }

    public static bool IsTestPath(string path) => TestPath().IsMatch(path.Replace('\\', '/'));

    public static bool IsDocumentationPath(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".md" or ".mdx" or ".rst" or ".adoc";

    [GeneratedRegex(@"-----BEGIN (?:PUBLIC KEY|RSA PUBLIC KEY|CERTIFICATE)-----")]
    private static partial Regex PublicPemBlock();

    [GeneratedRegex(@"^(?:export\s+)?(?:VITE|NEXT_PUBLIC|NUXT_PUBLIC|REACT_APP|EXPO_PUBLIC|PUBLIC|GATSBY)_[A-Z0-9_]*\s*=")]
    private static partial Regex PublicEnvAssignment();

    [GeneratedRegex(@"(^|/)(tests?|__tests__|specs?)/|(^|/)[^/]*(Tests?\.cs|\.(test|spec)\.[jt]sx?|_test\.(go|py))$|(^|/)test_[^/]*\.py$")]
    private static partial Regex TestPath();

    [GeneratedRegex(@"(^|/)(\.env(\.(?!example$|sample$|template$|dist$|defaults$)[\w.-]+)?|[\w.-]*\.(pem|key|p12|pfx|jks|keystore)|id_(rsa|ed25519|ecdsa|dsa)|credentials(\.json)?|\.netrc|\.pgpass|\.git-credentials|secrets?\.(json|ya?ml|toml))$", RegexOptions.IgnoreCase)]
    private static partial Regex SecretFile();
}
