using System.Collections.ObjectModel;
using System.Globalization;
using AIEngineTools.Application.Insights;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AIEngineTools.Desktop.ViewModels;

public sealed partial class ProjectsViewModel
{
    public ObservableCollection<LineItem> Dependencies { get; } = [];
    public ObservableCollection<LineItem> ProjectMetricItems { get; } = [];

    [ObservableProperty]
    private bool hasDependencies;

    [ObservableProperty]
    private bool hasProjectMetrics;

    private async Task LoadInsightsAsync(ProjectRow row)
    {
        var p = row.Project;
        var found = await ProjectInsights.DependenciesAsync(Hub.Store, p.Id, CancellationToken.None);
        var dependencies = found.Select(d => new LineItem(d.Title, d.Local, $"{d.Priority} · {d.Evidence}", d.Priority is "P1" or "P2" ? "attention" : "")).ToList();

        var metrics = new List<LineItem>();
        if (p.Exists)
        {
            var measured = await Task.Run(() => ProjectMetricsReader.Read(p.Directory!));
            if (measured.Measured)
            {
                metrics.Add(new LineItem(Loc.T("Sessions"), measured.Sessions.ToString(CultureInfo.InvariantCulture), Loc.N(measured.Compactions, "1 compaction", "{0} compactions")));
                metrics.Add(new LineItem(Loc.T("Tool calls"), measured.ToolCalls.ToString(CultureInfo.InvariantCulture), Loc.N(measured.ToolFailures, "1 failure", "{0} failures")));
                metrics.Add(new LineItem(Loc.T("Guard blocks"), measured.GuardBlocks.ToString(CultureInfo.InvariantCulture), Loc.F("{0} released with APPROVE", measured.GuardAuthorized)));
                metrics.Add(new LineItem(Loc.T("Validations"), measured.Validations.ToString(CultureInfo.InvariantCulture), Loc.N(measured.StopBlocks, "1 finish blocked without validation", "{0} finishes blocked without validation")));
            }
        }

        if (Selected == row)
        {
            Fill(Dependencies, dependencies);
            Fill(ProjectMetricItems, metrics);
            HasDependencies = dependencies.Count > 0;
            HasProjectMetrics = metrics.Count > 0;
        }
    }

    private static void Fill(ObservableCollection<LineItem> target, List<LineItem> items)
    {
        target.Clear();
        foreach (var i in items)
        {
            target.Add(i);
        }
    }
}
