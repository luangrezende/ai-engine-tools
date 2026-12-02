using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIEngineTools.Core.Stack;

public sealed record StackInfo(
    IReadOnlyList<string> Languages,
    IReadOnlyList<string> Frameworks,
    IReadOnlyList<string> Tests,
    IReadOnlyList<string> Tools,
    IReadOnlyList<string> Architecture,
    IReadOnlyList<string> Signals)
{
    public static readonly StackInfo Empty = new([], [], [], [], [], []);

    public string Summary => string.Join(", ", Languages.Concat(Frameworks)) is { Length: > 0 } s ? s : "not identified";
}

// Pure detection: receives relative paths and a reader, so tests use fixtures and the app uses the real disk.
public static partial class StackDetector
{
    private static readonly Regex AiText = AiRegex();
    private static readonly Regex MessagingText = MessagingRegex();
    private static readonly Regex SaasText = SaasRegex();

    public static StackInfo Detect(IReadOnlyCollection<string> relativePaths, Func<string, string?> read)
    {
        var rel = relativePaths.Select(p => p.Replace('\\', '/')).ToList();
        var langs = new SortedSet<string>();
        var fw = new SortedSet<string>();
        var tests = new SortedSet<string>();
        var tools = new SortedSet<string>();
        var arch = new SortedSet<string>();
        var signals = new SortedSet<string>();

        var deps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pkg in rel.Where(r => Path.GetFileName(r) == "package.json"))
        {
            foreach (var dep in PackageDependencies(read(pkg)))
            {
                deps.Add(dep);
            }
        }

        bool Has(params string[] names) => names.Any(n => deps.Contains(n) || deps.Any(d => d.StartsWith(n + "/", StringComparison.OrdinalIgnoreCase)));

        if (rel.Any(r => Path.GetFileName(r) == "package.json"))
        {
            langs.Add("javascript");
        }
        if (Has("typescript") || rel.Any(r => r.EndsWith("tsconfig.json", StringComparison.OrdinalIgnoreCase)))
        {
            langs.Add("typescript");
        }
        if (Has("next")) { fw.Add("nextjs"); fw.Add("react"); }
        else if (Has("react", "react-dom")) { fw.Add("react"); }
        if (Has("@angular/core")) fw.Add("angular");
        if (Has("vue", "nuxt")) fw.Add("vue");
        if (Has("react-native", "expo")) fw.Add("react-native");
        if (Has("electron", "@tauri-apps/api")) fw.Add("desktop-web");
        if (Has("express", "fastify", "@nestjs/core", "hono", "koa")) fw.Add("node-server");
        if (Has("tailwindcss")) tools.Add("tailwind");
        if (Has("@playwright/test", "playwright")) tests.Add("playwright");
        if (Has("vitest")) tests.Add("vitest");
        if (Has("jest")) tests.Add("jest");
        if (Has("cypress")) tests.Add("cypress");
        if (Has("pg", "postgres", "@prisma/client", "drizzle-orm", "typeorm", "knex")) tools.Add("sql");
        if (Has("redis", "ioredis")) tools.Add("redis");
        var depText = string.Join(' ', deps);
        if (AiText.IsMatch(depText) || Has("@anthropic-ai/sdk", "openai", "ai")) signals.Add("ai");
        if (MessagingText.IsMatch(depText)) signals.Add("messaging");
        if (SaasText.IsMatch(depText)) signals.Add("saas");

        var projectFiles = rel.Where(r => Regex.IsMatch(r, @"\.(csproj|fsproj|sln|slnx)$", RegexOptions.IgnoreCase)).ToList();
        if (projectFiles.Count > 0)
        {
            langs.Add("csharp");
            var text = string.Join('\n', projectFiles.Where(f => f.EndsWith("proj", StringComparison.OrdinalIgnoreCase)).Select(f => read(f) ?? ""));
            var props = string.Join('\n', rel.Where(r => r.EndsWith("Directory.Packages.props", StringComparison.OrdinalIgnoreCase)).Select(f => read(f) ?? ""));
            var all = text + "\n" + props;
            if (all.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase) || all.Contains("Microsoft.AspNetCore.App", StringComparison.OrdinalIgnoreCase)) fw.Add("aspnetcore");
            if (Regex.IsMatch(all, "Avalonia|UseWPF|UseWindowsForms|Microsoft\\.Maui|WindowsAppSDK", RegexOptions.IgnoreCase)) fw.Add("dotnet-desktop");
            if (all.Contains("Microsoft.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase)) tools.Add("efcore");
            if (all.Contains("xunit", StringComparison.OrdinalIgnoreCase)) tests.Add("xunit");
            if (all.Contains("NUnit", StringComparison.OrdinalIgnoreCase)) tests.Add("nunit");
            if (all.Contains("Testcontainers", StringComparison.OrdinalIgnoreCase)) tests.Add("testcontainers");
            if (all.Contains("Dapper", StringComparison.OrdinalIgnoreCase) || all.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) || all.Contains("Sqlite", StringComparison.OrdinalIgnoreCase)) tools.Add("sql");
            if (AiText.IsMatch(all)) signals.Add("ai");
            if (MessagingText.IsMatch(all)) signals.Add("messaging");
            if (SaasText.IsMatch(all)) signals.Add("saas");
        }

        if (rel.Contains("go.mod"))
        {
            langs.Add("go");
            if (MessagingText.IsMatch(read("go.mod") ?? "")) signals.Add("messaging");
        }

        var pyFiles = rel.Where(r => Regex.IsMatch(r, @"(^|/)(pyproject\.toml|requirements[^/]*\.txt|setup\.py|uv\.lock)$")).ToList();
        if (pyFiles.Count > 0)
        {
            langs.Add("python");
            var text = string.Join('\n', pyFiles.Select(f => read(f) ?? ""));
            if (AiText.IsMatch(text)) signals.Add("ai");
            if (text.Contains("pytest", StringComparison.OrdinalIgnoreCase)) tests.Add("pytest");
        }

        if (fw.Count == 0 && !langs.Contains("csharp") && !langs.Contains("go") && !langs.Contains("python") && HasStaticIndex(rel))
        {
            fw.Add("static-site");
        }

        if (rel.Any(r => Regex.IsMatch(r, @"(^|/)Dockerfile[^/]*$"))) tools.Add("docker");
        var compose = rel.Where(r => Regex.IsMatch(r, @"(^|/)(docker-)?compose\.ya?ml$")).ToList();
        if (compose.Count > 0)
        {
            tools.Add("compose");
            var text = string.Join('\n', compose.Select(f => read(f) ?? ""));
            if (Regex.IsMatch(text, "kafka|rabbitmq|nats|localstack", RegexOptions.IgnoreCase)) signals.Add("messaging");
            if (text.Contains("postgres", StringComparison.OrdinalIgnoreCase)) tools.Add("sql");
            if (text.Contains("redis", StringComparison.OrdinalIgnoreCase)) tools.Add("redis");
        }
        if (rel.Any(r => r.StartsWith(".github/workflows/", StringComparison.Ordinal))) tools.Add("github-actions");
        if (rel.Any(r => r.EndsWith(".tf", StringComparison.OrdinalIgnoreCase))) tools.Add("terraform");
        if (rel.Any(r => Regex.IsMatch(r, @"(^|/)(k8s|kubernetes|helm|charts)/"))) tools.Add("kubernetes");
        if (rel.Any(r => Regex.IsMatch(r, @"(^|/)playwright\.config\.[cm]?[jt]s$"))) tests.Add("playwright");
        if (rel.Any(r => r.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))) tools.Add("sql");

        var dirs = rel.SelectMany(r => r.Split('/').SkipLast(1)).ToHashSet(StringComparer.Ordinal);
        bool HasDir(string d) => dirs.Any(x => x == d || x.EndsWith("." + d, StringComparison.Ordinal));
        if (HasDir("Domain") && HasDir("Application") && HasDir("Infrastructure")) arch.Add("clean-architecture");
        if (dirs.Contains("Features") || dirs.Contains("features") || dirs.Contains("Slices")) arch.Add("vertical-slice");
        if (dirs.Contains("services") || dirs.Contains("apps")) arch.Add("multi-service");

        return new StackInfo([.. langs], [.. fw], [.. tests], [.. tools], [.. arch], [.. signals]);
    }

    public static IReadOnlyList<string> SelectProfiles(StackInfo stack)
    {
        var fw = stack.Frameworks.ToHashSet();
        var langs = stack.Languages.ToHashSet();
        var profiles = new List<string> { "minimal" };
        if (langs.Contains("csharp")) profiles.Add("dotnet");
        if (langs.Contains("go")) profiles.Add("go");
        if (langs.Contains("python")) profiles.Add("python");
        if (fw.Contains("static-site")) profiles.Add("static-site");
        var front = fw.Contains("react") || fw.Contains("angular") || fw.Contains("vue");
        if (fw.Contains("node-server") || (langs.Contains("javascript") && !front)) profiles.Add("node");
        if (fw.Contains("nextjs")) profiles.Add("nextjs");
        else if (fw.Contains("react")) profiles.Add("react");
        if (fw.Contains("angular")) profiles.Add("angular");
        var back = fw.Contains("aspnetcore") || fw.Contains("node-server") || langs.Contains("go");
        if (front && back) profiles.Add("fullstack");
        if (fw.Contains("dotnet-desktop") || fw.Contains("desktop-web")) profiles.Add("desktop");
        if (fw.Contains("react-native")) profiles.Add("mobile");
        if (stack.Signals.Contains("messaging") || stack.Architecture.Contains("multi-service") || stack.Tools.Contains("kubernetes")) profiles.Add("distributed-systems");
        if (stack.Signals.Contains("saas")) profiles.Add("saas");
        if (stack.Signals.Contains("ai")) profiles.Add("ai");
        if (stack.Tools.Any(t => t is "docker" or "github-actions" or "terraform" or "kubernetes")) profiles.Add("infra");
        return profiles.Distinct().ToList();
    }

    private static bool HasStaticIndex(List<string> rel) =>
        rel.Any(r => r is "index.html" or "public/index.html" or "site/index.html" or "docs/index.html");

    private static IEnumerable<string> PackageDependencies(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            yield break;
        }
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException)
        {
            yield break;
        }
        using (doc)
        {
            foreach (var key in new[] { "dependencies", "devDependencies", "peerDependencies" })
            {
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(key, out var section) && section.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in section.EnumerateObject())
                    {
                        yield return p.Name;
                    }
                }
            }
        }
    }

    [GeneratedRegex(@"\b(openai|anthropic|ollama|OllamaSharp|langchain|llama|whisper|Whisper\.net|semantic[-.]?kernel|transformers|sentence-transformers|qdrant|pinecone|pgvector|chromadb|Microsoft\.Extensions\.AI)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AiRegex();

    [GeneratedRegex(@"\b(kafkajs|amqplib|MassTransit|Confluent\.Kafka|RabbitMQ\.Client|NServiceBus|@aws-sdk/client-sqs|AWSSDK\.SQS|bullmq|segmentio/kafka-go|rabbitmq/amqp091-go)\b", RegexOptions.IgnoreCase)]
    private static partial Regex MessagingRegex();

    [GeneratedRegex(@"\b(stripe|Stripe\.net|paddle|lemonsqueezy|chargebee)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SaasRegex();
}
