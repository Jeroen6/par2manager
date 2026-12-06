using Par2Ide.Core.Catalog;
using Par2Ide.Core.Engine;
using Par2Ide.Core.Par2;
using Par2Ide.Core.Planning;

namespace Par2Ide.Core.Operations;

public sealed record CreatedSet(PlannedSet Planned, Par2RunResult Engine, Par2Id? SetId, string? Problem = null)
{
    public bool Success => Problem is null && Engine.ExitCode == Par2ExitCode.Success && SetId is not null;
}

/// <summary>
/// Writes the sets of a plan with the engine, one after another (one heavy job per physical disk), and logs
/// each created set. Re-index afterwards to see the new sets.
/// </summary>
public sealed class CreateService(ParideFolder paride, Par2Engine engine)
{
    /// <summary>
    /// Free space where the root lives minus the parity the plan writes; negative = does not fit, null = the system
    /// does not report free space (then the engine reports a full disk itself).
    /// </summary>
    public long? SpaceLeftAfter(CreatePlan plan) => VolumeSpace.Available(paride.RootPath) - plan.ParityBytes;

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

        paride.Log.Append(new CatalogEvent
        {
            Utc = DateTime.UtcNow,
            Type = CatalogEventType.Created,
            SetId = setId?.ToString(),
            Par2File = set.Par2Path,
            Detail = result.ExitCode == Par2ExitCode.Success
                ? $"{set.Strategy}, {set.Files.Count} files, {set.DataBytes} bytes, block {set.BlockSize}, {set.RecoveryBlocks} recovery blocks"
                : $"create failed: exit {(int)result.ExitCode} ({result.ExitCode})",
        });
        return new CreatedSet(set, result, setId,
            result.ExitCode == Par2ExitCode.Success ? null : $"engine exit {(int)result.ExitCode} ({result.ExitCode})");
    }

    private string Abs(string rel) =>
        rel.Length == 0 ? paride.RootPath : Path.Combine(paride.RootPath, rel.Replace('/', Path.DirectorySeparatorChar));

    private sealed class Relay(PlannedSet set, IProgress<(PlannedSet, Par2Progress)> target) : IProgress<Par2Progress>
    {
        public void Report(Par2Progress value) => target.Report((set, value));
    }
}
