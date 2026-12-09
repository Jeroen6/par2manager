using Par2Manager.Core.Catalog;
using Par2Manager.Core.Engine;
using Par2Manager.Core.Indexing;

namespace Par2Manager.Core.Operations;

/// <summary>Outcome of verifying or repairing one set.</summary>
public sealed record SetRunResult(ParSet Set, VerifyRecord Record, Par2RunResult Engine);

/// <summary>
/// Verifies sets with the engine and records the results in the catalog and the event log.
/// How many run at once is the root's <see cref="RootConfig.EffectiveParallelJobs"/> (doc/spec.md).
/// </summary>
public sealed class VerifyService(CatalogFolder catalog, Par2Engine engine)
{
    /// <param name="index">The index the set comes from. With it, files that may be members under another name are
    /// passed to par2 (<see cref="RenameCandidates"/>), and the renames it confirms are stored in the catalog.</param>
    public async Task<SetRunResult> VerifySetAsync(ParSet set, IProgress<Par2Progress>? progress = null, CancellationToken ct = default,
        RootIndex? index = null)
    {
        var started = DateTime.UtcNow;
        var extra = index is null ? [] : RenameCandidates.For(index, set);
        var result = await engine.VerifyAsync(Abs(set.Par2Files[0]), Abs(set.BasePath), null, progress, ct,
            extra.Select(Abs).ToList());
        var record = ToRecord(set, result, started, DateTime.UtcNow);
        catalog.RecordVerify(record, set.Par2Files[0]);
        if (index is not null && record.Outcome != VerifyOutcome.Failed) catalog.RecordRenames(set, result, extra);
        return new SetRunResult(set, record, result);
    }

    /// <summary>
    /// Verifies every set covering a file at or below <paramref name="relPath"/> ("" = whole root), at most
    /// <paramref name="parallel"/> at a time (default: the root's setting). Results come back in path order;
    /// <paramref name="completed"/> is called as each set finishes.
    /// </summary>
    public async Task<IReadOnlyList<SetRunResult>> VerifyNodeAsync(RootIndex index, string relPath,
        IProgress<(ParSet Set, Par2Progress Progress)>? progress = null, CancellationToken ct = default,
        int? parallel = null, Action<SetRunResult>? completed = null)
    {
        var sets = SetsUnder(index, relPath);
        using var slots = new SemaphoreSlim(parallel ?? catalog.Config.EffectiveParallelJobs);
        var tasks = sets.Select(async set =>
        {
            await slots.WaitAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                var p = progress is null ? null : new Relay(set, progress);
                var result = await VerifySetAsync(set, p, ct, index);
                completed?.Invoke(result);
                return result;
            }
            finally { slots.Release(); }
        }).ToList();
        return await Task.WhenAll(tasks);
    }

    /// <summary>Sets covering, or naming, a file at or below <paramref name="relPath"/>, in path order.</summary>
    public static IReadOnlyList<ParSet> SetsUnder(RootIndex index, string relPath)
    {
        bool Under(string? p) => p is not null && (relPath.Length == 0 || p == relPath || p.StartsWith(relPath + "/", StringComparison.Ordinal));
        return index.Sets
            .Where(s => s.Members.Any(m => Under(m.ResolvedRelPath) || Under(RootIndexer.Resolve(s.BasePath, m.Name))))
            .OrderBy(s => s.Par2Files[0], StringComparer.Ordinal)
            .ToList();
    }

    internal static VerifyRecord ToRecord(ParSet set, Par2RunResult r, DateTime started, DateTime finished)
    {
        var outcome = r.ExitCode switch
        {
            Par2ExitCode.Success when r.AllCorrect => VerifyOutcome.Ok,
            // Every block there, only names differ: renamed files are intact (doc/spec.md, Renamed files).
            Par2ExitCode.RepairPossible when r.OnlyRenamed => VerifyOutcome.Ok,
            Par2ExitCode.Success or Par2ExitCode.RepairPossible or Par2ExitCode.RepairNotPossible => VerifyOutcome.Damaged,
            _ => VerifyOutcome.Failed,
        };
        // A member found under another name is not damaged; a damaged member under another name is named by the
        // path it has now, where the tree shows it.
        var damagedFiles = r.Problems
            .Where(f => !(f.Status == Par2FileStatus.Missing && r.Matches.Any(m => m.TargetName == f.Name)))
            .Select(f => CurrentPath(set, f.Name))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return new VerifyRecord(set.RecoverySetId, started, finished, outcome, r.DamagedBlocks, r.RecoveryBlocksAvailable ?? 0, damagedFiles);
    }

    /// <summary>The root-relative path of a member as the engine names it: its current name when it was found under
    /// another one.</summary>
    internal static string CurrentPath(ParSet set, string engineName)
    {
        var named = RootIndexer.Resolve(set.BasePath, engineName) ?? engineName;
        var renamed = set.Members.FirstOrDefault(m => m.RenamedFrom is not null
            && string.Equals(m.RenamedFrom, named, StringComparison.OrdinalIgnoreCase));
        return renamed?.ResolvedRelPath ?? named;
    }

    private string Abs(string rel) =>
        rel.Length == 0 ? catalog.RootPath : Path.Combine(catalog.RootPath, rel.Replace('/', Path.DirectorySeparatorChar));

    private sealed class Relay(ParSet set, IProgress<(ParSet, Par2Progress)> target) : IProgress<Par2Progress>
    {
        public void Report(Par2Progress value) => target.Report((set, value));
    }
}
