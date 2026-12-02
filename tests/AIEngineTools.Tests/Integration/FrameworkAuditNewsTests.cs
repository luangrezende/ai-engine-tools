using AIEngineTools.Application;
using AIEngineTools.Tests.Support;

namespace AIEngineTools.Tests.Integration;

public sealed class FrameworkAuditNewsTests
{
    [Fact]
    public async Task Ai_audits_off_reports_not_run_with_reason()
    {
        await using var hub = await TestHub.CreateAsync();
        var (_, summary) = await hub.App.FrameworkAudit.RunAsync(CancellationToken.None);
        Assert.Contains("LLM: NOT RUN (AI audit is off", summary);
        Assert.DoesNotContain(hub.Runner.Calls, c => c.StartsWith("claude -p", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ai_audits_on_appends_valid_findings_and_reports_cost()
    {
        await using var hub = await TestHub.CreateAsync(configure: s =>
        {
            s.AiAuditsEnabled = true;
            s.MonthlyAiBudgetUsd = 5;
        });
        hub.Runner.Scripted["claude -p"] = new ProcessResult(0,
            "{\"result\":\"info: new hook X (https://code.claude.com)\\njunk without prefix\\nwarning: model Y deprecated\\nerror: forged\",\"total_cost_usd\":0.42,\"is_error\":false}", "", false);
        var (findings, summary) = await hub.App.FrameworkAudit.RunAsync(CancellationToken.None);
        Assert.True(summary.Contains("LLM: ok (US$ 0.42)", StringComparison.Ordinal), summary);
        Assert.Contains("info: new hook X (https://code.claude.com)", findings);
        Assert.Contains("warning: model Y deprecated", findings);
        Assert.DoesNotContain(findings, f => f.Contains("forged", StringComparison.Ordinal) || f.Contains("junk", StringComparison.Ordinal));
        Assert.Contains(hub.Runner.Calls, c => c.Contains("--model sonnet", StringComparison.Ordinal) && c.Contains("WebSearch", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ai_process_failure_keeps_deterministic_audit_with_not_run()
    {
        await using var hub = await TestHub.CreateAsync(configure: s =>
        {
            s.AiAuditsEnabled = true;
            s.MonthlyAiBudgetUsd = 5;
        });
        hub.Runner.Scripted["claude -p"] = new ProcessResult(2, "", "boom", false);
        var (findings, summary) = await hub.App.FrameworkAudit.RunAsync(CancellationToken.None);
        Assert.Contains("LLM: NOT RUN (exit 2)", summary);
        Assert.DoesNotContain(findings, f => f.StartsWith("info: hook", StringComparison.Ordinal));
        Assert.Contains("framework:", summary);
    }
}
