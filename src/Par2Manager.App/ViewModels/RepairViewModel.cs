using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Par2Manager.Core;
using Par2Manager.Core.Catalog;
using Par2Manager.Core.Engine;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Operations;

namespace Par2Manager.App.ViewModels;

/// <summary>What the user chose in the repair dialog.</summary>
public sealed record RepairChoice(IReadOnlyList<ParSet> Sets, bool KeepOriginals);

/// <summary>
/// The repair dialog (doc/ui.md, Repair): per set a verdict, per file why it is damaged and how many blocks are
/// left. Opens with the last recorded verify and checks the sets again at once, for exact counts.
/// </summary>
public sealed partial class RepairViewModel : ObservableObject
{
    private readonly CatalogFolder _catalog;
    private readonly Par2Engine _engine;
    private CancellationTokenSource? _cts;

    public ObservableCollection<RepairSetViewModel> Sets { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanRepair), nameof(CanCheck))]
    private bool _isChecking;

    [ObservableProperty] private string _checkStatus = "";
    [ObservableProperty] private double _checkProgress;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(EditWarning))]
    private bool _keepOriginals = true;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanRepair), nameof(RepairLabel), nameof(Summary), nameof(EditWarning))]
    private int _version;

    /// <summary>A check ran, so verify results changed; the main window rebuilds its tree.</summary>
    public bool Checked { get; private set; }

    /// <summary>The index the sets come from; the check hands par2 possible renames from it.</summary>
    private readonly RootIndex? _index;

    public RepairViewModel(CatalogFolder catalog, Par2Engine engine, IReadOnlyList<ParSet> sets, RootIndex? index = null)
    {
        _catalog = catalog;
        _engine = engine;
        _index = index;
        var latest = catalog.Store.LatestVerifies();
        foreach (var s in sets)
            Sets.Add(new RepairSetViewModel(RepairAssessor.FromRecord(s, latest.GetValueOrDefault(s.RecoverySetId), catalog.RootPath)));
    }

    private IEnumerable<RepairSetViewModel> Repairable => Sets.Where(s => s.Assessment.Verdict == RepairVerdict.Repairable);

    public bool CanRepair => !IsChecking && Repairable.Any();
    public bool CanCheck => !IsChecking;

    public string RepairLabel => Repairable.Count() switch
    {
        0 => "Repair",
        1 => "Repair 1 set",
        var n => $"Repair {n} sets",
    };

    public string Summary
    {
        get
        {
            var counts = Sets.GroupBy(s => s.Assessment.Verdict).ToDictionary(g => g.Key, g => g.Count());
            var parts = new List<string>();
            if (counts.GetValueOrDefault(RepairVerdict.Repairable) is > 0 and var r) parts.Add($"{r} repairable");
            if (counts.GetValueOrDefault(RepairVerdict.NotRepairable) is > 0 and var n) parts.Add($"{n} not repairable");
            if (counts.GetValueOrDefault(RepairVerdict.Unknown) is > 0 and var u) parts.Add($"{u} not checked");
            if (counts.GetValueOrDefault(RepairVerdict.Intact) is > 0 and var i) parts.Add($"{i} intact now");
            return $"{Sets.Count} set{(Sets.Count == 1 ? "" : "s")} with damage: {string.Join(", ", parts)}.";
        }
    }

    /// <summary>A file that looks edited would be overwritten by the protected version.</summary>
    public string? EditWarning
    {
        get
        {
            int edited = Repairable.SelectMany(s => s.Assessment.Files).Count(f => f.Cause == DamageCause.PossibleEdit);
            if (edited == 0) return null;
            var what = edited == 1 ? "1 file looks edited" : $"{edited} files look edited";
            return KeepOriginals
                ? $"{what} rather than rotten. Repair puts back the protected version; the current one is kept as <name>.damaged."
                : $"{what} rather than rotten. With \"Keep damaged originals\" off, repair replaces the current version for good.";
        }
    }

    /// <summary>Verifies every set again; the cards update as each set finishes.</summary>
    [RelayCommand]
    public async Task CheckAsync()
    {
        if (IsChecking) return;
        IsChecking = true;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        int done = 0, total = Sets.Count;
        var running = new Dictionary<RepairSetViewModel, double>();
        void Update()
        {
            CheckProgress = total == 0 ? 100 : (done * 100 + running.Values.Sum()) / total;
            CheckStatus = $"Checking {total} set{(total == 1 ? "" : "s")}: {done} done";
        }
        Update();
        try
        {
            using var gate = new SemaphoreSlim(_catalog.Config.EffectiveParallelJobs);
            var service = new VerifyService(_catalog, _engine);
            await Task.WhenAll(Sets.ToList().Select(async card =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    card.IsChecking = true;
                    // Progress<T> and the continuation run on the UI thread.
                    var progress = new Progress<Par2Progress>(p =>
                    {
                        if (!card.IsChecking) return;
                        running[card] = p.Phase == "Scanning" ? p.Percent : 0;
                        Update();
                    });
                    var run = await service.VerifySetAsync(card.Assessment.Set, progress, ct, _index);
                    card.Update(RepairAssessor.FromRun(run, _catalog.RootPath));
                    Checked = true;
                }
                finally
                {
                    card.IsChecking = false;
                    running.Remove(card);
                    done++;
                    Update();
                    Version++;
                    gate.Release();
                }
            }));
            CheckStatus = "Checked just now.";
        }
        catch (OperationCanceledException)
        {
            CheckStatus = "Check stopped; showing the last results.";
        }
        finally
        {
            foreach (var c in Sets) c.IsChecking = false;
            IsChecking = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    public void StopCheck() => _cts?.Cancel();

    public RepairChoice Choice() => new(Repairable.Select(s => s.Assessment.Set).ToList(), KeepOriginals);
}

public sealed partial class RepairSetViewModel(SetAssessment assessment) : ObservableObject
{
    private static IBrush Green => ThemeColors.Ok;
    private static IBrush Red => ThemeColors.Bad;
    private static IBrush Grey => ThemeColors.Subtle;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Verdict), nameof(VerdictBrush), nameof(Detail), nameof(Checked), nameof(Files))]
    private SetAssessment _assessment = assessment;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Checked))]
    private bool _isChecking;

    public void Update(SetAssessment a) => Assessment = a;

    public string Title => Assessment.Set.Par2Files[0];

    public string Verdict => Assessment.Verdict switch
    {
        RepairVerdict.Repairable => "Repairable",
        RepairVerdict.NotRepairable => $"Not repairable, {Assessment.BlocksShort:N0} block{(Assessment.BlocksShort == 1 ? "" : "s")} short",
        RepairVerdict.Intact => "Intact now",
        _ => "Not checked",
    };

    public IBrush VerdictBrush => Assessment.Verdict switch
    {
        RepairVerdict.Repairable or RepairVerdict.Intact => Green,
        RepairVerdict.NotRepairable => Red,
        _ => Grey,
    };

    public string Detail => Assessment.Verdict switch
    {
        RepairVerdict.Repairable =>
            $"{Blocks(Assessment.DamagedBlocks)} damaged or missing; {Assessment.RecoveryBlocks:N0} recovery blocks available.",
        RepairVerdict.NotRepairable =>
            $"{Blocks(Assessment.DamagedBlocks)} damaged or missing, only {Assessment.RecoveryBlocks:N0} recovery blocks. " +
            "Nothing is changed; copy the files from a backup instead.",
        RepairVerdict.Intact => "The check found every file correct; nothing to repair.",
        _ => "A file is missing but the set has not been checked since; the check counts what is left.",
    };

    public string Checked => IsChecking ? "checking…"
        : Assessment.CheckedUtc is { } t ? (Assessment.Fresh ? "checked just now" : $"last checked {RelativeTime.Format(t, DateTime.UtcNow)}")
        : "never checked";

    public IReadOnlyList<RepairFileViewModel> Files => Assessment.Files.Select(f => new RepairFileViewModel(f)).ToList();

    private static string Blocks(int n) => n == 1 ? "1 block" : $"{n:N0} blocks";
}

public sealed class RepairFileViewModel(DamagedFile file)
{
    private static IBrush Bitrot => ThemeColors.Bad;
    private static IBrush Edit => ThemeColors.Edit;
    private static IBrush Gone => ThemeColors.Gone;

    public string Name => file.RelPath;

    public string Cause => file.Cause switch
    {
        DamageCause.Gone => "Gone from disk.",
        DamageCause.Bitrot => "Looks like bitrot: same size and date as when it was protected.",
        _ when file.CurrentSize != file.ProtectedSize =>
            $"Size changed since it was protected ({NodeViewModel.Bytes(file.ProtectedSize)} → {NodeViewModel.Bytes(file.CurrentSize ?? 0)}): possibly edited.",
        _ => $"Modified {Span(file.CurrentModifiedUtc!.Value - file.ProtectedUtc)} after it was protected: possibly edited.",
    };

    public IBrush CauseBrush => file.Cause switch
    {
        DamageCause.Bitrot => Bitrot,
        DamageCause.PossibleEdit => Edit,
        _ => Gone,
    };

    public bool HasBlocks => file.BlocksTotal is > 0 && file.BlocksFound is not null;

    public string BlocksText => HasBlocks
        ? $"{file.BlocksFound:N0} of {file.BlocksTotal:N0} blocks intact"
        : "block count after the check";

    /// <summary>Share of intact blocks, 0–100, for the bar. The engine counts blocks per file but does not say where they are.</summary>
    public double IntactPercent => HasBlocks ? 100.0 * file.BlocksFound!.Value / file.BlocksTotal!.Value : 0;

    private static string Span(TimeSpan t) =>
        t.TotalDays >= 730 ? $"{t.TotalDays / 365:0} years"
        : t.TotalDays >= 60 ? $"{t.TotalDays / 30:0} months"
        : t.TotalDays >= 2 ? $"{t.TotalDays:0} days"
        : t.TotalHours >= 2 ? $"{t.TotalHours:0} hours"
        : "shortly";
}
