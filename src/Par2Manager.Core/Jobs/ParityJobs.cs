using Par2Manager.Core.Catalog;
using Par2Manager.Core.Engine;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Operations;
using Par2Manager.Core.Planning;

namespace Par2Manager.Core.Jobs;

/// <summary>Queue helpers: one job per par2 set, with a one-line result for the job list.</summary>
public static class ParityJobs
{
    public static Job Verify(this JobQueue queue, CatalogFolder catalog, Par2Engine engine, ParSet set) =>
        queue.Enqueue(JobKind.Verify, set.Par2Files[0], async ctx =>
        {
            var r = (await new VerifyService(catalog, engine).VerifySetAsync(set, ctx.Progress, ctx.Token)).Record;
            return r.Outcome switch
            {
                VerifyOutcome.Ok => JobOutcome.Ok("No damage."),
                VerifyOutcome.Damaged => new JobOutcome(
                    $"{Blocks(r.DamagedBlocks)} damaged, {r.RecoveryBlocksAvailable:N0} recovery blocks: " +
                    (r.DamagedBlocks <= r.RecoveryBlocksAvailable ? "repairable." : "not repairable."), Attention: true),
                _ => new JobOutcome("The engine could not verify this set.", Failed: true),
            };
        }, target: set.RecoverySetId.ToString());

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
        }, target: set.Par2Path, touches: [RootIndexer.DirName(set.Par2Path)]);

    public static Job Repair(this JobQueue queue, CatalogFolder catalog, Par2Engine engine, ParSet set, bool keepOriginals) =>
        queue.Enqueue(JobKind.Repair, set.Par2Files[0], async ctx =>
        {
            var o = await new RepairService(catalog, engine).RepairSetAsync(set, ctx.Progress, ctx.Token, keepOriginals);
            if (!o.Success) return new JobOutcome("Repair did not complete; the set is still damaged.", Failed: true);
            var what = o.Repaired.Count == 1 ? o.Repaired[0] : $"{o.Repaired.Count} files";
            return JobOutcome.Ok(o.KeptOriginals.Count > 0 ? $"Repaired {what}; originals kept as .damaged." : $"Repaired {what}.");
        }, target: set.RecoverySetId.ToString(), touches: Folders(set));

    /// <summary>The folders of a set's par2 files and of its data files (a repair writes both).</summary>
    public static IReadOnlyList<string> Folders(ParSet set) =>
        set.Par2Files.Select(RootIndexer.DirName)
            .Concat(set.Members.Select(m => m.ResolvedRelPath ?? RootIndexer.Resolve(set.BasePath, m.Name))
                .OfType<string>().Select(RootIndexer.DirName))
            .Distinct(StringComparer.Ordinal).ToList();

    private static string Blocks(int n) => n == 1 ? "1 block" : $"{n:N0} blocks";
}
