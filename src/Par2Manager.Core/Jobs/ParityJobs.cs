using Par2Manager.Core.Catalog;
using Par2Manager.Core.Engine;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Operations;
using Par2Manager.Core.Planning;

namespace Par2Manager.Core.Jobs;

/// <summary>Queue helpers: one job per par2 set, with a one-line result for the job list.</summary>
public static class ParityJobs
{
    /// <param name="index">The index the set comes from: files that may be members under another name are handed to
    /// par2 too. A verify that does so re-reads the set's folders when it ends (<see cref="Job.Touches"/>), so the
    /// tree shows the renames it confirmed.</param>
    public static Job Verify(this JobQueue queue, CatalogFolder catalog, Par2Engine engine, ParSet set, RootIndex? index = null) =>
        queue.Enqueue(JobKind.Verify, set.Par2Files[0], async ctx =>
        {
            var run = await new VerifyService(catalog, engine).VerifySetAsync(set, ctx.Progress, ctx.Token, index);
            var r = run.Record;
            int renamed = run.Engine.Matches.Count;
            return r.Outcome switch
            {
                VerifyOutcome.Ok when renamed > 0 =>
                    JobOutcome.Ok($"No damage; {(renamed == 1 ? "1 file is" : $"{renamed} files are")} under another name."),
                VerifyOutcome.Ok => JobOutcome.Ok("No damage."),
                VerifyOutcome.Damaged => new JobOutcome(
                    $"{Blocks(r.DamagedBlocks)} damaged, {r.RecoveryBlocksAvailable:N0} recovery blocks: " +
                    (r.DamagedBlocks <= r.RecoveryBlocksAvailable ? "repairable." : "not repairable."), Attention: true),
                _ => new JobOutcome("The engine could not verify this set.", Failed: true),
            };
        }, target: set.RecoverySetId.ToString(),
            touches: index is not null && RenameCandidates.For(index, set).Count > 0 ? Folders(set) : null,
            files: DataFiles(set));

    public static Job Create(this JobQueue queue, CatalogFolder catalog, Par2Engine engine, PlannedSet set, CreatePlan plan) =>
        queue.Enqueue(JobKind.Create, set.Par2Path, async ctx =>
        {
            var c = await new CreateService(catalog, engine).CreateSetAsync(set, plan, ctx.Progress, ctx.Token);
            var what = $"{set.Files.Count:N0} file{(set.Files.Count == 1 ? "" : "s")}, {set.RecoveryBlocks:N0} recovery blocks";
            if (!c.Success) return new JobOutcome(c.Problem ?? $"par2 failed ({c.Engine.ExitCode}).", Failed: true);
            // Created, but the par2 files did not read back intact: the set stays never verified.
            return c.CheckedAtCreation
                ? JobOutcome.Ok($"{what}; read back intact.")
                : new JobOutcome($"{what}, but the par2 files did not read back intact ({c.ReadBackProblem}). Verify the set.", Attention: true);
        }, target: set.Par2Path, touches: [RootIndexer.DirName(set.Par2Path)],
            files: [.. set.Files.Select(f => f.RelPath)]);

    public static Job Repair(this JobQueue queue, CatalogFolder catalog, Par2Engine engine, ParSet set, bool keepOriginals,
        RootIndex? index = null) =>
        queue.Enqueue(JobKind.Repair, set.Par2Files[0], async ctx =>
        {
            var o = await new RepairService(catalog, engine).RepairSetAsync(set, ctx.Progress, ctx.Token, keepOriginals, index);
            if (!o.Success) return new JobOutcome("Repair did not complete; the set is still damaged.", Failed: true);
            var what = o.Repaired.Count == 1 ? o.Repaired[0] : $"{o.Repaired.Count} files";
            var text = o.Repaired.Count == 0 ? ""
                : o.KeptOriginals.Count > 0 ? $"Repaired {what}; originals kept as .damaged." : $"Repaired {what}.";
            if (o.Renamed.Count > 0)
                text = $"{text} Renamed {(o.Renamed.Count == 1 ? "1 file" : $"{o.Renamed.Count} files")} back to the name in the set.".Trim();
            return JobOutcome.Ok(text.Length == 0 ? "Nothing needed repair." : text);
        }, target: set.RecoverySetId.ToString(), touches: Folders(set), files: DataFiles(set));

    /// <summary>The folders of a set's par2 files and of its data files (a repair writes both).</summary>
    public static IReadOnlyList<string> Folders(ParSet set) =>
        set.Par2Files.Select(RootIndexer.DirName)
            .Concat(set.Members.SelectMany(m => new[] { m.ResolvedRelPath, RootIndexer.Resolve(set.BasePath, m.Name) })
                .OfType<string>().Select(RootIndexer.DirName))
            .Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// Where a job's work shows in the tree (relative to the root), as the tree does not show par2 files: the data file
    /// of a set of one, else the deepest folder that holds all of the set's files. The set is looked up in the current
    /// index, so files renamed or restored since the job was queued are found; a set not in it (a create still waiting)
    /// uses the files known when it was queued.
    /// </summary>
    public static string PlaceInTree(Job job, RootIndex index)
    {
        var set = index.Sets.FirstOrDefault(s => s.Par2Files.Contains(job.Title, StringComparer.Ordinal));
        var files = set is { Members.Count: > 0 } ? DataFiles(set) : job.Files;
        if (files.Count == 0) return RootIndexer.DirName(job.Title);
        if (files.Count == 1) return files[0];
        var common = RootIndexer.DirName(files[0]).Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var file in files.Skip(1))
        {
            var folder = RootIndexer.DirName(file).Split('/', StringSplitOptions.RemoveEmptyEntries);
            common = [.. common.Zip(folder).TakeWhile(p => p.First == p.Second).Select(p => p.First)];
        }
        return string.Join('/', common);
    }

    /// <summary>A set's data files where the tree shows them: under their current name, or where they should have been.</summary>
    private static IReadOnlyList<string> DataFiles(ParSet set) =>
        [.. set.Members.Select(m => m.ResolvedRelPath ?? RootIndexer.Resolve(set.BasePath, m.Name) ?? m.Name)];

    private static string Blocks(int n) => n == 1 ? "1 block" : $"{n:N0} blocks";
}
