using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Par2Ide.Core.Planning;

namespace Par2Ide.App.ViewModels;

/// <summary>The create preview: one row per planned set, with a File / Folder toggle.</summary>
public sealed partial class PlanViewModel : ObservableObject
{
    private readonly CreatePlanner _planner;

    [ObservableProperty] private CreatePlan _plan;
    [ObservableProperty] private string _totals = "";
    [ObservableProperty] private string _createLabel = "";

    public ObservableCollection<PlanRowViewModel> Rows { get; } = [];
    public string SettingsText { get; }

    public PlanViewModel(CreatePlan plan, CreatePlanner planner, string medium)
    {
        _planner = planner;
        _plan = plan;
        SettingsText = $"Files of {NodeViewModel.Bytes(planner.Config.PerFileThresholdBytes)} or more get their own set; smaller files " +
                   $"are grouped per folder up to {NodeViewModel.Bytes(planner.Config.FolderSetMaxBytes)} or " +
                   $"{planner.Config.FolderSetMaxFiles:N0} files. Redundancy {plan.RedundancyPercent}%. Medium: {medium}, one job at a time.";
        Refresh();
    }

    partial void OnPlanChanged(CreatePlan value) => Refresh();

    private void Refresh()
    {
        Rows.Clear();
        foreach (var s in Plan.Sets) Rows.Add(new PlanRowViewModel(s, Flip));
        Totals = $"{Plan.Sets.Count:N0} sets · {Plan.FileCount:N0} files · {NodeViewModel.Bytes(Plan.DataBytes)} data · " +
                 $"{NodeViewModel.Bytes(Plan.ParityBytes)} parity";
        CreateLabel = $"Create {Plan.Sets.Count:N0} set{(Plan.Sets.Count == 1 ? "" : "s")}";
    }

    private void Flip(PlanRowViewModel row) =>
        Plan = _planner.Regroup(Plan, [row.Set],
            row.Set.Strategy == PlannedStrategy.PerFile ? PlannedStrategy.PerFolder : PlannedStrategy.PerFile);
}

public sealed partial class PlanRowViewModel(PlannedSet set, Action<PlanRowViewModel> flip) : ObservableObject
{
    public PlannedSet Set { get; } = set;
    public string Par2Path => Set.Par2Path;
    public string Strategy => Set.Strategy == PlannedStrategy.PerFile ? "File" : "Folder";
    public string Other => Set.Strategy == PlannedStrategy.PerFile ? "Make folder set" : "Split per file";
    public string Files => Set.Files.Count.ToString("N0");
    public string Data => NodeViewModel.Bytes(Set.DataBytes);
    public string Parity => NodeViewModel.Bytes(Set.ParityBytes);
    public bool Changed => Set.Strategy != Set.AutoStrategy;

    [RelayCommand]
    private void Flip() => flip(this);
}
