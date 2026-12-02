using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIEngineTools.Core.Text;

namespace AIEngineTools.Infrastructure;

public sealed record McpProbeResult(bool Ok, string Detail, string? ServerName, string? ServerVersion, int? Tools, long ElapsedMs);

// Real handshake over stdio (initialize → initialized → tools/list), then the process tree is killed: the probe never
// leaves a server running and never sends a tool call.
public static class McpProbe
{
    public static async Task<McpProbeResult> ProbeCatalogAsync(Application.Framework.McpInfo entry, string frameworkRoot, TimeSpan timeout, CancellationToken ct)
    {
        var template = entry.Template is null ? null : JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(frameworkRoot, entry.Template), ct).ConfigureAwait(false));
        if (template?["command"]?.GetValue<string>() is { } command)
        {
            var args = (template["args"] as JsonArray)?.Select(a => a!.GetValue<string>()).ToList() ?? [];
            return await ProbeStdioAsync(command, args, timeout, ct).ConfigureAwait(false);
        }
        var url = template?["url"]?.GetValue<string>() ?? entry.Source.Split(' ')[0];
        if (!url.StartsWith("https://", StringComparison.Ordinal))
        {
            return new McpProbeResult(false, "no stdio template or https URL to test", null, null, null, 0);
        }
        var sw = Stopwatch.StartNew();
        using var http = new HttpClient { Timeout = timeout };
        try
        {
            using var response = await http.SendAsync(new HttpRequestMessage(HttpMethod.Get, url), ct).ConfigureAwait(false);
            return new McpProbeResult(true, $"{url}: HTTP {(int)response.StatusCode} (reachable; handshake and authentication are not tested over http)", null, null, null, sw.ElapsedMilliseconds);
        }
        catch (HttpRequestException e)
        {
            return new McpProbeResult(false, $"{url}: {e.Message}", null, null, null, sw.ElapsedMilliseconds);
        }
    }

    public static async Task<McpProbeResult> ProbeStdioAsync(string command, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var file = ProcessRunner.Resolve(command);
        if (file is null)
        {
            return new McpProbeResult(false, $"command not found: {command}", null, null, null, 0);
        }
        var start = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException("failed to start the MCP");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        _ = process.StandardError.ReadToEndAsync(limit.Token);
        try
        {
            await SendAsync(process, new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 1,
                ["method"] = "initialize",
                ["params"] = new JsonObject
                {
                    ["protocolVersion"] = "2025-06-18",
                    ["capabilities"] = new JsonObject(),
                    ["clientInfo"] = new JsonObject { ["name"] = "aet-probe", ["version"] = "1" },
                },
            }).ConfigureAwait(false);
            var init = await ReadResponseAsync(process, 1, limit.Token).ConfigureAwait(false);
            if (init?["error"] is { } error)
            {
                return new McpProbeResult(false, "initialize rejected: " + error.ToJsonString(), null, null, null, sw.ElapsedMilliseconds);
            }
            var info = init?["result"]?["serverInfo"];
            await SendAsync(process, new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }).ConfigureAwait(false);
            await SendAsync(process, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/list" }).ConfigureAwait(false);
            var tools = await ReadResponseAsync(process, 2, limit.Token).ConfigureAwait(false);
            var count = (tools?["result"]?["tools"] as JsonArray)?.Count;
            return new McpProbeResult(true, $"handshake ok; {(count is { } n ? Plural.Count(n, "tool") : "unknown tool count")}",
                info?["name"]?.GetValue<string>(), info?["version"]?.GetValue<string>(), count, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new McpProbeResult(false, $"no response in {timeout.TotalSeconds:0} s (the first run may be downloading the package)", null, null, null, sw.ElapsedMilliseconds);
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException)
        {
            return new McpProbeResult(false, "protocol failure: " + e.Message, null, null, null, sw.ElapsedMilliseconds);
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    private static async Task SendAsync(Process process, JsonObject message)
    {
        await process.StandardInput.WriteLineAsync(message.ToJsonString()).ConfigureAwait(false);
        await process.StandardInput.FlushAsync().ConfigureAwait(false);
    }

    // Servers may log or send notifications on stdout before answering; only the response with the matching id counts.
    private static async Task<JsonNode?> ReadResponseAsync(Process process, int id, CancellationToken ct)
    {
        while (true)
        {
            var line = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) ?? throw new IOException("the server closed its output");
            if (!line.TrimStart().StartsWith('{'))
            {
                continue;
            }
            var node = JsonNode.Parse(line);
            if (node?["id"] is JsonValue value && value.TryGetValue<int>(out var got) && got == id)
            {
                return node;
            }
        }
    }
}
