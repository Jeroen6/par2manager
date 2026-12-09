using Par2Manager.Core.Catalog;
using Par2Manager.Core.Engine;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Par2;

namespace Par2Manager.Core.Operations;

public enum RepairVerdict
{
    /// <summary>The check found nothing wrong (any more).</summary>
    Intact,
    /// <summary>Enough recovery blocks for every damaged or missing block.</summary>
    Repairable,
    /// <summary>More blocks are damaged than there are recovery blocks.</summary>
    NotRepairable,
    /// <summary>No verify result to judge by (for example: only a missing file is known); check first.</summary>
    Unknown,
}

public enum DamageCause
{
    /// <summary>Same size, not modified since the set was made: the bytes changed on their own.</summary>
    Bitrot,
    /// <summary>Size differs, or modified after the set was made: perhaps an intended change.</summary>
    PossibleEdit,
    /// <summary>Named by the set, not on disk.</summary>
    Gone,
}

/// <summary>A damaged or missing file of a set, with what speaks for bitrot or for an edit.</summary>
/// <param name="BlocksFound">Intact data blocks of the file, when a check of this session counted them.</param>
public sealed record DamagedFile(
    string RelPath,
    DamageCause Cause,
    long ProtectedSize,
    long? CurrentSize,
    DateTime ProtectedUtc,
    DateTime? CurrentModifiedUtc,
    int? BlocksFound,
    int? BlocksTotal)
{
    public int? BlocksDamaged => BlocksTotal - BlocksFound;
}

/// <param name="CheckedUtc">When the result this is based on was measured; null when there is none.</param>
/// <param name="Fresh">Based on a check run for this assessment (exact per-file block counts).</param>
public sealed record SetAssessment(
    ParSet Set,
    RepairVerdict Verdict,
    int DamagedBlocks,
    int RecoveryBlocks,
    int BlocksShort,
    IReadOnlyList<DamagedFile> Files,
    DateTime? CheckedUtc,
    bool Fresh);

/// <summary>Judges whether the damaged sets under a node can be repaired, and why each file is damaged.</summary>
public static class RepairAssessor
{
    /// <summary>Sets under <paramref name="relPath"/> with a missing member or a damaged last verify.</summary>
    public static IReadOnlyList<ParSet> DamagedSetsUnder(RootIndex index, string relPath, IReadOnlyDictionary<Par2Id, VerifyRecord> latest) =>
        VerifyService.SetsUnder(index, relPath)
            .Where(s => s.Members.Any(m => m.Status == MemberStatus.Missing)
                        || (latest.TryGetValue(s.RecoverySetId, out var v) && v.Outcome == VerifyOutcome.Damaged))
            .ToList();

    /// <summary>From the last recorded verify, without running the engine.</summary>
    public static SetAssessment FromRecord(ParSet set, VerifyRecord? record, string rootPath)
    {
        var names = new List<string>();
        if (record is { Outcome: VerifyOutcome.Damaged }) names.AddRange(record.DamagedFiles);
        names.AddRange(set.Members.Where(m => m.Status == MemberStatus.Missing)
            .Select(m => m.ResolvedRelPath ?? RootIndexer.Resolve(set.BasePath, m.Name) ?? m.Name));
        var files = Files(set, names, rootPath, run: null);

        if (record is null || record.Outcome == VerifyOutcome.Failed)
            return new SetAssessment(set, RepairVerdict.Unknown, 0, set.RecoveryBlocks, 0,
                files, record?.FinishedUtc, false);
        if (record.Outcome == VerifyOutcome.Ok && files.Count == 0)
            return new SetAssessment(set, RepairVerdict.Intact, 0, record.RecoveryBlocksAvailable, 0, files, record.FinishedUtc, false);

        // A file that went missing after an OK verify: its blocks are not counted yet.
        if (record.Outcome == VerifyOutcome.Ok)
            return new SetAssessment(set, RepairVerdict.Unknown, 0, record.RecoveryBlocksAvailable, 0, files, record.FinishedUtc, false);

        int shortBy = Math.Max(0, record.DamagedBlocks - record.RecoveryBlocksAvailable);
        return new SetAssessment(set, shortBy > 0 ? RepairVerdict.NotRepairable : RepairVerdict.Repairable,
            record.DamagedBlocks, record.RecoveryBlocksAvailable, shortBy, files, record.FinishedUtc, false);
    }

    /// <summary>From a verify run of this session: exact verdict and block counts per file.</summary>
    public static SetAssessment FromRun(SetRunResult run, string rootPath)
    {
        var r = run.Engine;
        // A member par2 found under another name is intact; it needs no repair.
        var names = r.Problems.Where(f => !r.Matches.Any(m => m.TargetName == f.Name))
            .Select(f => VerifyService.CurrentPath(run.Set, f.Name)).ToList();
        var files = Files(run.Set, names, rootPath, r);
        var verdict = r.ExitCode switch
        {
            Par2ExitCode.Success when r.AllCorrect => RepairVerdict.Intact,
            Par2ExitCode.RepairPossible when r.OnlyRenamed => RepairVerdict.Intact,
            Par2ExitCode.Success or Par2ExitCode.RepairPossible => RepairVerdict.Repairable,
            Par2ExitCode.RepairNotPossible => RepairVerdict.NotRepairable,
            _ => RepairVerdict.Unknown,
        };
        int shortBy = verdict == RepairVerdict.NotRepairable
            ? r.RecoveryBlocksShort ?? Math.Max(0, r.DamagedBlocks - (r.RecoveryBlocksAvailable ?? 0))
            : 0;
        return new SetAssessment(run.Set, verdict, r.DamagedBlocks, r.RecoveryBlocksAvailable ?? 0, shortBy, files,
            run.Record.FinishedUtc, true);
    }

    private static List<DamagedFile> Files(ParSet set, IEnumerable<string> relPaths, string rootPath, Par2RunResult? run)
    {
        var result = new List<DamagedFile>();
        foreach (var rel in relPaths.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var member = set.Members.FirstOrDefault(m =>
                m.ResolvedRelPath == rel || RootIndexer.Resolve(set.BasePath, m.Name) == rel);
            var info = new FileInfo(Path.Combine(rootPath, rel.Replace('/', Path.DirectorySeparatorChar)));
            long protectedSize = member?.Length ?? 0;
            DamageCause cause = !info.Exists ? DamageCause.Gone
                : info.Length != protectedSize || info.LastWriteTimeUtc > set.CreatedUtcApprox ? DamageCause.PossibleEdit
                : DamageCause.Bitrot;

            int? found = null, total = null;
            if (run is not null)
            {
                var engineFile = run.Files.FirstOrDefault(f => RootIndexer.Resolve(set.BasePath, f.Name) == rel);
                found = engineFile?.BlocksFound ?? (cause == DamageCause.Gone ? 0 : null);
                total = engineFile?.BlocksTotal ?? (cause == DamageCause.Gone && set.SliceSize > 0
                    ? (int)((protectedSize + set.SliceSize - 1) / set.SliceSize)
                    : null);
            }
            result.Add(new DamagedFile(rel, cause, protectedSize, info.Exists ? info.Length : null,
                set.CreatedUtcApprox, info.Exists ? info.LastWriteTimeUtc : null, found, total));
        }
        return result;
    }
}
