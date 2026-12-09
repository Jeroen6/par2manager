using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Par2Manager.Core;
using Par2Manager.Core.Catalog;
using Par2Manager.Core.Indexing;

namespace Par2Manager.App.ViewModels;

public enum NodeAction
{
    None,
    Verify,
    Repair,
    CreateParity,
}

/// <summary>One row of the tree: a folder or a file, with what the detail pane shows for it.</summary>
public sealed partial class NodeViewModel : ObservableObject
{
    [ObservableProperty] private bool _isExpanded;

    public required string Name { get; init; }
    public required string RelPath { get; init; }
    public required string FullPath { get; init; }
    public required bool IsFolder { get; init; }
    public Health? Health { get; init; }
    public required string Made { get; init; }
    public required string Checked { get; init; }

    public ObservableCollection<NodeViewModel> Children { get; } = [];

    // Detail pane
    public required string HealthLabel { get; init; }
    public required string Summary { get; init; }
    public required string Coverage { get; init; }
    public required string Size { get; init; }
    public required string SetText { get; init; }
    public required string MadeExact { get; init; }
    public required string CheckedExact { get; init; }
    public required NodeAction Action { get; init; }

    // Context menu
    /// <summary>At least one set covers or names something here.</summary>
    public required bool CanVerify { get; init; }
    /// <summary>Something here is damaged or gone.</summary>
    public required bool CanRepair { get; init; }
    /// <summary>Some file here has no parity.</summary>
    public required bool CanCreate { get; init; }

    /// <summary>Tooltip of the grey "renamed" badge; null shows no badge (decision 51).</summary>
    public string? RenameTip { get; init; }
    public bool HasRenameBadge => RenameTip is not null;

    public string KindLabel => IsFolder ? "Folder" : "File";
    public string ActionLabel => Action switch
    {
        NodeAction.Verify => "Verify",
        NodeAction.Repair => "Repair",
        NodeAction.CreateParity => "Create parity…",
        _ => "",
    };
    public bool HasAction => Action != NodeAction.None;
    public FontWeight Weight => IsFolder ? FontWeight.SemiBold : FontWeight.Normal;

    public static NodeViewModel FromTree(FolderNode root, RootIndex index, HealthContext health, string rootName)
    {
        var vm = Folder(root, index, health, rootName);
        vm.IsExpanded = true;
        return vm;
    }

    private static NodeViewModel Folder(FolderNode f, RootIndex index, HealthContext ctx, string? displayName = null)
    {
        var now = ctx.NowUtc;
        bool hasCovered = f.CoveredCount > 0;
        int uncovered = f.FileCount - f.CoveredCount;
        var vm = new NodeViewModel
        {
            Name = displayName ?? f.Name,
            RelPath = f.RelPath,
            FullPath = Path.Combine(index.RootPath, f.RelPath.Replace('/', Path.DirectorySeparatorChar)),
            IsFolder = true,
            Health = f.HasData ? f.Health : null,
            Made = RelativeTime.Format(f.OldestSetCreatedUtc, now, none: "—"),
            Checked = !hasCovered ? "—" : f.NeverVerifiedCount > 0 ? "never" : RelativeTime.Format(f.OldestVerifiedUtc, now),
            HealthLabel = f.HasData ? Label(f.Health) : "No data files",
            Summary = FolderSummary(f, uncovered, ctx),
            Coverage = f.FileCount == 0
                ? "—"
                : $"{f.CoveredCount:N0} of {f.FileCount:N0} files · {Percent(f.CoveredBytes, f.Bytes)} of the data",
            Size = Bytes(f.Bytes),
            SetText = f.SetCount == 0 ? "none stored here" : $"{f.SetCount:N0} set{(f.SetCount == 1 ? "" : "s")} stored in this folder or below",
            MadeExact = Exact(f.OldestSetCreatedUtc, "—") + (f.OldestSetCreatedUtc is null ? "" : " (oldest set)"),
            CheckedExact = !hasCovered ? "—" : f.NeverVerifiedCount > 0
                ? $"{f.NeverVerifiedCount:N0} file{(f.NeverVerifiedCount == 1 ? "" : "s")} never verified"
                : Exact(f.OldestVerifiedUtc, "never") + " (oldest)",
            Action = !f.HasData ? NodeAction.None : ActionFor(f.Health),
            CanVerify = f.CoveredCount > 0 || f.MissingCount > 0,
            CanRepair = f.DamagedCount > 0 || f.MissingCount > 0,
            CanCreate = f.NoParityCount > 0,
            RenameTip = f.HasRenamedSet ? "A set stored here finds some of its files under another name" : null,
        };
        foreach (var child in f.Folders.Values.Where(c => c.HasData))
            vm.Children.Add(Folder(child, index, ctx));
        foreach (var file in f.Files.Where(x => !x.Excluded))
            vm.Children.Add(File(file, index, ctx));
        return vm;
    }

    private static NodeViewModel File(FileNode f, RootIndex index, HealthContext ctx)
    {
        var now = ctx.NowUtc;
        var set = f.MissingFrom ?? f.Sets.FirstOrDefault();
        VerifyRecord? verify = set is not null && ctx.LatestVerifies.TryGetValue(set.RecoverySetId, out var v) ? v : null;
        return new NodeViewModel
        {
            Name = RootIndexer.FileName(f.RelPath),
            RelPath = f.RelPath,
            FullPath = Path.Combine(index.RootPath, f.RelPath.Replace('/', Path.DirectorySeparatorChar)),
            IsFolder = false,
            Health = f.Health,
            Made = set is null ? "—" : RelativeTime.Format(set.CreatedUtcApprox, now),
            Checked = set is null ? "—" : RelativeTime.Format(f.LastVerifiedUtc, now),
            HealthLabel = Label(f.Health),
            Summary = FileSummary(f, set, verify, ctx),
            Coverage = !f.OnDisk ? "in a set, not on disk"
                : f.Sets.Count == 0 ? "no parity"
                : f.Sets.Count > 1 ? $"covered by {f.Sets.Count} sets" : "covered",
            Size = Bytes(f.Size),
            SetText = set is null ? "none" : Describe(set),
            MadeExact = set is null ? "—" : Exact(set.CreatedUtcApprox, "—") + " (par2 file date)",
            CheckedExact = set is null ? "—" : verify is null ? "never verified here"
                : verify.Kind == VerifyKind.AtCreation ? $"{Exact(verify.FinishedUtc, "")} · at creation"
                : $"{Exact(verify.FinishedUtc, "")} · {verify.Outcome.ToString().ToLowerInvariant()}",
            Action = ActionFor(f.Health),
            CanVerify = set is not null,
            CanRepair = f.Health is Core.Indexing.Health.Damaged or Core.Indexing.Health.Gone,
            CanCreate = f.Health == Core.Indexing.Health.NoParity,
            RenameTip = f.RenamedFrom is null ? null : $"was: {RootIndexer.FileName(f.RenamedFrom)}",
        };
    }

    private static NodeAction ActionFor(Health h) => h switch
    {
        Core.Indexing.Health.Damaged or Core.Indexing.Health.Gone => NodeAction.Repair,
        Core.Indexing.Health.NoParity => NodeAction.CreateParity,
        _ => NodeAction.Verify,
    };

    private static string FolderSummary(FolderNode f, int uncovered, HealthContext ctx)
    {
        var text = FolderHealthSummary(f, uncovered, ctx);
        if (f.RenamedCount > 0)
            text += $" {f.RenamedCount:N0} file{(f.RenamedCount == 1 ? " is" : "s are")} under another name than in {(f.RenamedCount == 1 ? "its" : "their")} set; a repair gives the names back.";
        return text;
    }

    private static string FolderHealthSummary(FolderNode f, int uncovered, HealthContext ctx)
    {
        if (!f.HasData) return "Holds only parity files.";
        var parts = new List<string>();
        if (f.DamagedCount > 0) parts.Add($"{f.DamagedCount:N0} damaged");
        if (f.MissingCount > 0) parts.Add($"{f.MissingCount:N0} gone from disk");
        if (uncovered > 0) parts.Add($"{uncovered:N0} without parity");
        if (f.ChangedCount > 0) parts.Add($"{f.ChangedCount:N0} changed since their parity was made");
        if (f.OverdueCount > 0) parts.Add($"{f.OverdueCount:N0} not verified for more than {ctx.VerifyInterval.TotalDays:0} days");
        if (f.NeverVerifiedCount > 0) parts.Add($"{f.NeverVerifiedCount:N0} never verified");
        if (parts.Count == 0)
            return $"All {f.FileCount:N0} files verified within {ctx.VerifyInterval.TotalDays:0} days.";
        return string.Join(", ", parts).CapitalizeFirst() + ".";
    }

    private static string FileSummary(FileNode f, ParSet? set, VerifyRecord? v, HealthContext ctx)
    {
        var text = FileHealthSummary(f, set, v, ctx);
        if (f.RenamedFrom is not null)
            text += $" Its set knows it as {f.RenamedFrom}; a repair gives that name back.";
        return text;
    }

    private static string FileHealthSummary(FileNode f, ParSet? set, VerifyRecord? v, HealthContext ctx)
    {
        if (!f.OnDisk) return $"Named by {RootIndexer.FileName(set!.Par2Files[0])} but not on disk. Repair restores it if enough recovery blocks remain.";
        return f.Health switch
        {
            Core.Indexing.Health.NoParity => "No par2 set covers this file.",
            Core.Indexing.Health.Damaged => v is null
                ? "The last verify found this file damaged."
                : $"The last verify found {v.DamagedBlocks:N0} bad block{(v.DamagedBlocks == 1 ? "" : "s")} in its set; {v.RecoveryBlocksAvailable:N0} recovery blocks available.",
            Core.Indexing.Health.Changed => "Changed since its parity was made (size or modification time). Verify shows whether that is an edit or damage.",
            Core.Indexing.Health.Overdue => $"Last verified {RelativeTime.Format(f.LastVerifiedUtc, ctx.NowUtc)}, more than {ctx.VerifyInterval.TotalDays:0} days ago.",
            Core.Indexing.Health.Unverified => "Covered by parity, but never verified here.",
            _ when v?.Kind == VerifyKind.AtCreation =>
                $"Parity made {RelativeTime.Format(f.LastVerifiedUtc, ctx.NowUtc)} from this file and read back intact; not verified since.",
            _ => $"Verified {RelativeTime.Format(f.LastVerifiedUtc, ctx.NowUtc)}, no damage.",
        };
    }

    private static string Describe(ParSet s)
    {
        string strategy = s.Strategy switch
        {
            SetStrategy.PerFile => "per file",
            SetStrategy.PerFolder => "per folder",
            SetStrategy.MultiFolder => "multi-folder",
            _ => "unknown layout",
        };
        return $"{RootIndexer.FileName(s.Par2Files[0])} · {strategy} · {Bytes(s.SliceSize)} blocks · " +
               $"{s.RecoveryBlocks:N0} recovery blocks" + (s.Creator is { } c ? $" · {CreatorName(c)}" : "");
    }

    private static string CreatorName(string creator) =>
        creator.StartsWith("Created by ", StringComparison.Ordinal) ? creator["Created by ".Length..].TrimEnd('.') : creator;

    public static string Label(Health h) => h switch
    {
        Core.Indexing.Health.Intact => "Intact",
        Core.Indexing.Health.Unverified => "Never verified",
        Core.Indexing.Health.Overdue => "Verify overdue",
        Core.Indexing.Health.Changed => "Changed",
        Core.Indexing.Health.NoParity => "No parity",
        Core.Indexing.Health.Gone => "File gone",
        Core.Indexing.Health.Damaged => "Damaged",
        _ => h.ToString(),
    };

    private static string Exact(DateTime? utc, string none) =>
        utc is { } t ? t.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : none;

    private static string Percent(long part, long whole) =>
        whole == 0 ? "—" : (100.0 * part / whole).ToString("0.#", CultureInfo.InvariantCulture) + "%";

    public static string Bytes(long b) => b switch
    {
        < 1024 => $"{b} B",
        < 1024 * 1024 => $"{b / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{b / 1048576.0:0.#} MB",
        < 1024L * 1024 * 1024 * 1024 => $"{b / 1073741824.0:0.##} GB",
        _ => $"{b / 1099511627776.0:0.##} TB",
    };
}

internal static class StringExtensions
{
    public static string CapitalizeFirst(this string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
