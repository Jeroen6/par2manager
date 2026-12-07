using Par2Manager.Core.Catalog;
using Par2Manager.Core.Engine;
using Par2Manager.Core.Par2;
using Par2Manager.Core.Planning;

namespace Par2Manager.Core.Operations;

/// <param name="ReadBackProblem">Why the written par2 files did not read back intact; null when they did (then the
/// set is recorded as checked at creation) or when the create failed.</param>
public sealed record CreatedSet(PlannedSet Planned, Par2RunResult Engine, Par2Id? SetId, string? Problem = null,
    string? ReadBackProblem = null)
{
    public bool Success => Problem is null && Engine.ExitCode == Par2ExitCode.Success && SetId is not null;

    /// <summary>Created, and every packet of its par2 files read back intact: recorded as checked.</summary>
    public bool CheckedAtCreation => Success && ReadBackProblem is null;
}

/// <summary>
/// Writes the sets of a plan with the engine, one after another (one heavy job per physical disk), and logs
/// each created set. Re-index afterwards to see the new sets.
/// </summary>
public sealed class CreateService(CatalogFolder catalog, Par2Engine engine)
{
    /// <summary>
    /// Free space where the root lives minus the parity the plan writes; negative = does not fit, null = the system
    /// does not report free space (then the engine reports a full disk itself).
    /// </summary>
    public long? SpaceLeftAfter(CreatePlan plan) => VolumeSpace.Available(catalog.RootPath) - plan.ParityBytes;

    public async Task<IReadOnlyList<CreatedSet>> CreateAsync(CreatePlan plan,
        IProgress<(PlannedSet Set, Par2Progress Progress)>? progress = null, CancellationToken ct = default)
    {
        var results = new List<CreatedSet>();
        foreach (var set in plan.Sets)
        {
            ct.ThrowIfCancellationRequested();
            var relay = progress is null ? null : new Relay(set, progress);
            results.Add(await CreateSetAsync(set, plan, relay, ct));
        }
        return results;
    }

    public async Task<CreatedSet> CreateSetAsync(PlannedSet set, CreatePlan plan,
        IProgress<Par2Progress>? progress = null, CancellationToken ct = default)
    {
        var par2 = Abs(set.Par2Path);
        var empty = new Par2RunResult { ExitCode = Par2ExitCode.Success, Files = [], Output = "" };
        if (File.Exists(par2))
            return new CreatedSet(set, empty, null, $"{set.Par2Path} already exists");

        // The plan may be stale: a file changed or vanished since planning means the user should re-plan.
        foreach (var f in set.Files)
        {
            var info = new FileInfo(Abs(f.RelPath));
            if (!info.Exists) return new CreatedSet(set, empty, null, $"{f.RelPath} no longer exists");
            if (info.Length != f.Size) return new CreatedSet(set, empty, null, $"{f.RelPath} changed size since planning");
        }

        // par2 files of this set that exist before the run; anything new is ours to remove if the run fails.
        var dir = Path.GetDirectoryName(par2)!;
        var stem = Path.GetFileNameWithoutExtension(par2);
        string[] Ours() => Directory.Exists(dir)
            ? Directory.GetFiles(dir, stem + ".*par2").Where(f => f == par2 || Path.GetFileName(f).StartsWith(stem + ".vol", StringComparison.Ordinal)).ToArray()
            : [];
        var before = new HashSet<string>(Ours());
        void RemovePartial()
        {
            foreach (var f in Ours().Where(f => !before.Contains(f)))
                try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        var started = DateTime.UtcNow;
        Par2RunResult result;
        try
        {
            result = await RunEngineAsync();
        }
        catch (OperationCanceledException)
        {
            RemovePartial(); // a cancelled create leaves no half-written set behind
            throw;
        }
        if (result.ExitCode != Par2ExitCode.Success) RemovePartial();

        Task<Par2RunResult> RunEngineAsync() => engine.CreateAsync(new Par2CreateRequest
        {
            Par2Path = par2,
            BasePath = Abs(set.BaseFolder),
            Files = set.Files.Select(f => Abs(f.RelPath)).ToList(),
            RecoveryBlockCount = set.RecoveryBlocks, // exact, so fractional percentages work
            BlockSize = set.BlockSize,
            RecoveryFileCount = set.RecoveryFiles,
            UniformRecoveryFiles = plan.UniformRecoveryFiles,
            MemoryMB = set.MemoryMB,
        }, progress, ct);

        Par2Id? setId = null;
        if (result.ExitCode == Par2ExitCode.Success && File.Exists(par2))
        {
            var contents = Par2FileReader.Read(par2);
            setId = contents.RecoverySetIds.Count == 1 ? contents.RecoverySetIds.First() : null;
        }

        catalog.Log.Append(new CatalogEvent
        {
            Utc = DateTime.UtcNow,
            Type = CatalogEventType.Created,
            SetId = setId?.ToString(),
            Par2File = set.Par2Path,
            Detail = result.ExitCode == Par2ExitCode.Success
                ? $"{set.Strategy}, {set.Files.Count} files, {set.DataBytes} bytes, block {set.BlockSize}, {set.RecoveryBlocks} recovery blocks"
                : $"create failed: exit {(int)result.ExitCode} ({result.ExitCode})",
        });
        if (result.ExitCode != Par2ExitCode.Success)
            return new CreatedSet(set, result, setId, $"engine exit {(int)result.ExitCode} ({result.ExitCode})");

        // Read the new par2 files back in full. The engine read every data file to make the parity, so data and parity
        // matched when it was made; intact par2 files on disk make that a check (doc/spec.md, Creating parity).
        var written = Ours().Where(f => !before.Contains(f)).ToList();
        var problem = setId is null ? "the index file has no single recovery set ID"
            : await Task.Run(() => ReadBack(written, setId.Value, set.RecoveryBlocks), ct);
        if (problem is null)
            catalog.RecordVerify(new VerifyRecord(setId!.Value, started, DateTime.UtcNow, VerifyOutcome.Ok, 0, set.RecoveryBlocks, [],
                VerifyKind.AtCreation), set.Par2Path);
        return new CreatedSet(set, result, setId, null, problem);
    }

    /// <summary>Checks every packet (recovery data included) of a new set's par2 files; null when all is intact.</summary>
    internal static string? ReadBack(IReadOnlyList<string> files, Par2Id setId, int recoveryBlocks)
    {
        if (files.Count == 0) return "no par2 files were written";
        int slices = 0;
        var exponents = new HashSet<uint>();
        bool main = false;
        foreach (var f in files)
        {
            Par2FileContents c;
            try { c = Par2FileReader.Read(f, checkRecoveryData: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"{Path.GetFileName(f)}: {e.Message}"; }
            if (c.DamagedPackets > 0 || c.SkippedBytes > 0)
                return $"{Path.GetFileName(f)}: {c.DamagedPackets} damaged packet(s), {c.SkippedBytes} unreadable bytes";
            if (c.RecoverySetIds.Count != 1 || !c.RecoverySetIds.Contains(setId))
                return $"{Path.GetFileName(f)}: belongs to another set";
            main |= c.Main is not null;
            slices += c.RecoverySliceCount;
            exponents.UnionWith(c.RecoveryExponents);
        }
        if (!main) return "no main packet";
        if (slices != recoveryBlocks || exponents.Count != recoveryBlocks)
            return $"{exponents.Count} of {recoveryBlocks} recovery blocks found";
        return null;
    }

    private string Abs(string rel) =>
        rel.Length == 0 ? catalog.RootPath : Path.Combine(catalog.RootPath, rel.Replace('/', Path.DirectorySeparatorChar));

    private sealed class Relay(PlannedSet set, IProgress<(PlannedSet, Par2Progress)> target) : IProgress<Par2Progress>
    {
        public void Report(Par2Progress value) => target.Report((set, value));
    }
}
