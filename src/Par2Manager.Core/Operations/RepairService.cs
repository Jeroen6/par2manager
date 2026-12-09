using Par2Manager.Core.Catalog;
using Par2Manager.Core.Engine;
using Par2Manager.Core.Indexing;

namespace Par2Manager.Core.Operations;

/// <param name="Repaired">Files that were damaged or missing and are now correct, relative to the root.</param>
/// <param name="KeptOriginals">Damaged originals kept next to the repaired files, relative to the root.</param>
/// <param name="RenamedBack">Members that were under another name and have their own name again, relative to the root.</param>
public sealed record RepairOutcome(SetRunResult Run, IReadOnlyList<string> Repaired, IReadOnlyList<string> KeptOriginals,
    IReadOnlyList<string>? RenamedBack = null)
{
    public IReadOnlyList<string> Renamed => RenamedBack ?? [];

    public bool Success => Run.Record.Outcome == VerifyOutcome.Ok;
}

/// <summary>
/// Repairs a set with the engine. The engine rebuilds files and keeps each damaged original as
/// "&lt;name&gt;.1"; this service renames that to "&lt;name&gt;.damaged" and gives the repaired file the original's
/// modification time, so the file does not look edited. The result is logged and recorded as a verify.
/// </summary>
public sealed class RepairService(CatalogFolder catalog, Par2Engine engine)
{
    /// <param name="keepOriginals">Keep each damaged original as "&lt;name&gt;.damaged" (default). When false, the
    /// engine's backup is deleted, but only after the repair completed and verified.</param>
    /// <param name="index">The index the set comes from. With it, files that may be members under another name are
    /// passed to par2 with -O (<see cref="RenameCandidates"/>): a perfect match gets its member's name back instead
    /// of the member being rebuilt from recovery data.</param>
    public async Task<RepairOutcome> RepairSetAsync(ParSet set, IProgress<Par2Progress>? progress = null, CancellationToken ct = default,
        bool keepOriginals = true, RootIndex? index = null)
    {
        var extra = index is null ? [] : RenameCandidates.For(index, set);
        string baseAbs = Abs(set.BasePath);
        var targets = set.Members
            .Select(m => RootIndexer.Resolve(set.BasePath, m.Name))
            .Where(p => p is not null)
            .Select(p => p!)
            .ToList();

        // Engine backups are "<name>.<n>"; remember which exist so only new ones are touched.
        var before = targets.ToDictionary(t => t, t => Backups(Abs(t)).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);

        var started = DateTime.UtcNow;
        var result = await engine.RepairAsync(Abs(set.Par2Files[0]), baseAbs, null, progress, ct, extra.Select(Abs).ToList());
        var record = VerifyService.ToRecord(set, result, started, DateTime.UtcNow);

        var kept = new List<string>();
        var repaired = new List<string>();
        foreach (var t in targets)
        {
            var abs = Abs(t);
            var newBackup = Backups(abs).FirstOrDefault(b => !before[t].Contains(b));
            if (newBackup is not null && !keepOriginals && result.RepairComplete)
            {
                if (File.Exists(abs)) File.SetLastWriteTimeUtc(abs, File.GetLastWriteTimeUtc(newBackup));
                File.Delete(newBackup);
            }
            else if (newBackup is not null)
            {
                var originalTime = File.GetLastWriteTimeUtc(newBackup);
                var damaged = FreeName(abs + ".damaged");
                File.Move(newBackup, damaged);
                kept.Add(Rel(damaged));
                if (File.Exists(abs) && result.RepairComplete) File.SetLastWriteTimeUtc(abs, originalTime);
            }
        }
        var renamedBack = new List<string>();
        if (result.RepairComplete)
        {
            // A repair verifies the result itself; every member is correct now, under its own name.
            repaired.AddRange(VerifyService.ToRecord(set, VerifyFirstPass(result), started, started).DamagedFiles);
            renamedBack.AddRange(result.Matches.Select(m => RootIndexer.Resolve(set.BasePath, m.TargetName) ?? m.TargetName).Distinct());
            record = record with { Outcome = VerifyOutcome.Ok, DamagedFiles = [] };
            catalog.ForgetRenames(set.RecoverySetId);
        }

        catalog.Store.RecordVerify(record);
        catalog.Log.Append(new CatalogEvent
        {
            Utc = record.FinishedUtc,
            Type = CatalogEventType.Repaired,
            SetId = set.RecoverySetId.ToString(),
            Par2File = set.Par2Files[0],
            Outcome = record.Outcome,
            DamagedBlocks = record.DamagedBlocks,
            RecoveryBlocksAvailable = record.RecoveryBlocksAvailable,
            Detail = result.RepairComplete
                ? string.Join('\n', repaired.Select(r => "repaired " + r).Concat(kept.Select(k => "kept " + k))
                    .Concat(renamedBack.Select(r => "renamed back " + r)))
                : $"repair failed: exit {(int)result.ExitCode} ({result.ExitCode})",
        });
        catalog.Log.Append(CatalogEvents.ToEvent(record, set.Par2Files[0]));
        return new RepairOutcome(new SetRunResult(set, record, result), repaired, kept, renamedBack);
    }

    /// <summary>The verdicts from before the repair: the first verdict printed per file.</summary>
    private static Par2RunResult VerifyFirstPass(Par2RunResult r)
    {
        var p = new Par2OutputParser();
        foreach (var line in r.Output.Split('\n'))
        {
            if (line.StartsWith("Verifying repaired files", StringComparison.Ordinal)) break;
            p.Feed(line);
        }
        return p.Result((int)Par2ExitCode.RepairPossible, "", TimeSpan.Zero);
    }

    private static IEnumerable<string> Backups(string abs)
    {
        var dir = Path.GetDirectoryName(abs)!;
        var name = Path.GetFileName(abs);
        if (!Directory.Exists(dir)) return [];
        // The pattern "<name>.*" also matches "<name>" itself (DOS wildcard rules), so check the suffix.
        return Directory.EnumerateFiles(dir, name + ".*")
            .Select(p => (Path: p, File: Path.GetFileName(p)))
            .Where(x => x.File.Length > name.Length + 1 && x.File[name.Length] == '.'
                        && x.File[(name.Length + 1)..].All(char.IsAsciiDigit))
            .Select(x => x.Path);
    }

    private static string FreeName(string path)
    {
        if (!File.Exists(path)) return path;
        for (int i = 2; ; i++)
            if (!File.Exists($"{path}-{i}")) return $"{path}-{i}";
    }

    private string Abs(string rel) =>
        rel.Length == 0 ? catalog.RootPath : Path.Combine(catalog.RootPath, rel.Replace('/', Path.DirectorySeparatorChar));

    private string Rel(string abs) => Path.GetRelativePath(catalog.RootPath, abs).Replace('\\', '/');
}
