using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIEngineTools.Application.Claude;

public enum ClaudeRunStatus
{
    Ok,
    Disabled,
    BudgetExceeded,
    NotInstalled,
    AuthRequired,
    UsageLimited,
    Failed,
}

public sealed record ClaudeRunResult(ClaudeRunStatus Status, string Output, double? CostUsd, string Detail);

// Non-interactive runs go through the official CLI ("claude -p"), only when the owner enabled AI audits and a budget.
// Authentication and usage limits are reported and rescheduled, never worked around.
public sealed partial class ClaudeCli(IProcessRunner runner, IHubStore store, HubSettings settings, IClock clock)
{
    public string Binary { get; init; } = Environment.GetEnvironmentVariable("AIET_CLAUDE_BIN") ?? "claude";

    public async Task<string?> VersionAsync(CancellationToken ct)
    {
        var r = await runner.RunAsync(Binary, ["--version"], Environment.CurrentDirectory, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
        return r.Ok ? r.StdOut.Trim() : null;
    }

    public async Task<double> SpentThisMonthAsync(CancellationToken ct) =>
        double.TryParse(await store.GetValueAsync(BudgetKey(), ct).ConfigureAwait(false), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private string BudgetKey() => "ai-spend:" + clock.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public async Task<ClaudeRunResult> RunAsync(string prompt, string workingDirectory, string model, int maxTurns, string allowedTools, CancellationToken ct)
    {
        if (!settings.AiAuditsEnabled)
        {
            return new ClaudeRunResult(ClaudeRunStatus.Disabled, "", null, "AI audit is off in Settings");
        }
        var spent = await SpentThisMonthAsync(ct).ConfigureAwait(false);
        if (settings.MonthlyAiBudgetUsd <= 0 || spent >= settings.MonthlyAiBudgetUsd)
        {
            return new ClaudeRunResult(ClaudeRunStatus.BudgetExceeded, "", null, string.Create(CultureInfo.InvariantCulture, $"monthly AI budget reached or zero ({spent:0.00}/{settings.MonthlyAiBudgetUsd:0.00} USD)"));
        }
        ProcessResult r;
        try
        {
            r = await runner.RunAsync(Binary, ["-p", prompt, "--output-format", "json", "--model", model, "--max-turns", maxTurns.ToString(CultureInfo.InvariantCulture),
                "--permission-mode", "plan", "--allowedTools", allowedTools], workingDirectory, TimeSpan.FromMinutes(30), ct).ConfigureAwait(false);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            return new ClaudeRunResult(ClaudeRunStatus.NotInstalled, "", null, e.Message);
        }
        var text = r.StdOut + "\n" + r.StdErr;
        if (AuthPattern().IsMatch(text))
        {
            return new ClaudeRunResult(ClaudeRunStatus.AuthRequired, "", null, "Claude Code has no valid authentication; log in from a terminal (claude /login)");
        }
        if (LimitPattern().IsMatch(text))
        {
            return new ClaudeRunResult(ClaudeRunStatus.UsageLimited, "", null, "usage limit reached; rescheduled");
        }
        if (!r.Ok)
        {
            return new ClaudeRunResult(ClaudeRunStatus.Failed, r.StdErr, null, r.TimedOut ? "timed out" : $"exit {r.ExitCode}");
        }
        double? cost = null;
        var output = r.StdOut;
        try
        {
            using var doc = JsonDocument.Parse(r.StdOut);
            if (doc.RootElement.TryGetProperty("total_cost_usd", out var c) && c.ValueKind == JsonValueKind.Number)
            {
                cost = c.GetDouble();
            }
            if (doc.RootElement.TryGetProperty("result", out var res))
            {
                output = res.GetString() ?? "";
            }
            if (doc.RootElement.TryGetProperty("is_error", out var err) && err.ValueKind == JsonValueKind.True)
            {
                return new ClaudeRunResult(ClaudeRunStatus.Failed, output, cost, "response flagged as an error");
            }
        }
        catch (JsonException)
        {
        }
        if (cost is { } spend)
        {
            await store.SetValueAsync(BudgetKey(), (spent + spend).ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
        }
        return new ClaudeRunResult(ClaudeRunStatus.Ok, output, cost, "ok");
    }

    [GeneratedRegex(@"not logged in|please run /login|invalid api key|authentication (failed|required|error)|oauth token (has )?expired|401", RegexOptions.IgnoreCase)]
    private static partial Regex AuthPattern();

    [GeneratedRegex(@"usage limit|rate limit|limit reached|quota exceeded|too many requests|429|try again (later|at)", RegexOptions.IgnoreCase)]
    private static partial Regex LimitPattern();
}
