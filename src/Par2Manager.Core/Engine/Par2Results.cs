namespace Par2Manager.Core.Engine;

/// <summary>Exit codes of par2cmdline and par2cmdline-turbo.</summary>
public enum Par2ExitCode
{
    Success = 0,
    RepairPossible = 1,
    RepairNotPossible = 2,
    InvalidCommandLineArguments = 3,
    InsufficientCriticalData = 4,
    RepairFailed = 5,
    FileIOError = 6,
    LogicError = 7,
    MemoryError = 8,
}

public enum Par2FileStatus
{
    Found,
    Missing,
    Damaged,
    /// <summary>Any other verdict the engine printed (kept in <see cref="Par2FileResult.Detail"/>).</summary>
    Other,
}

/// <param name="Name">Name as the engine printed it, with '/' separators, relative to the set's base path.</param>
public sealed record Par2FileResult(
    string Name,
    Par2FileStatus Status,
    int? BlocksFound = null,
    int? BlocksTotal = null,
    string? Detail = null);

/// <summary>An extra file the engine found to be a perfect copy of a member under another name ("File: "x" - is a
/// match for "y"."). Both names as printed, with '/' separators, relative to the set's base path.</summary>
public sealed record Par2Match(string FoundName, string TargetName);

/// <summary>Progress reported while the engine runs, e.g. ("Scanning", 42.5).</summary>
public readonly record struct Par2Progress(string Phase, double Percent);

/// <summary>What a verify or repair run reported.</summary>
public sealed class Par2RunResult
{
    public required Par2ExitCode ExitCode { get; init; }
    public required IReadOnlyList<Par2FileResult> Files { get; init; }

    /// <summary>Extra files that are a member under another name (a rename).</summary>
    public IReadOnlyList<Par2Match> Matches { get; init; } = [];

    /// <summary>
    /// Every block is there and the only problem is members under another name: the engine says "repair is
    /// required" (exit 1), but the data is intact; a rename-only repair (-O) would just rename the files back.
    /// </summary>
    public bool OnlyRenamed =>
        ExitCode == Par2ExitCode.RepairPossible && Matches.Count > 0
        && DataBlocksTotal is { } t && DataBlocksAvailable == t
        && Problems.All(p => p.Status == Par2FileStatus.Missing && Matches.Any(m => m.TargetName == p.Name));

    public int? DataBlocksAvailable { get; init; }
    public int? DataBlocksTotal { get; init; }
    public int? RecoveryBlocksAvailable { get; init; }

    /// <summary>When repair is not possible: how many more recovery blocks would be needed.</summary>
    public int? RecoveryBlocksShort { get; init; }

    /// <summary>For a repair run: the engine printed "Repair complete."</summary>
    public bool RepairComplete { get; init; }

    /// <summary>Full output, for logs and error messages.</summary>
    public required string Output { get; init; }

    public TimeSpan Duration { get; init; }

    public bool AllCorrect => ExitCode == Par2ExitCode.Success && Files.All(f => f.Status == Par2FileStatus.Found);

    public int DamagedBlocks => DataBlocksTotal is { } t && DataBlocksAvailable is { } a ? t - a : 0;

    public IEnumerable<Par2FileResult> Problems => Files.Where(f => f.Status != Par2FileStatus.Found);
}

/// <summary>What to create.</summary>
public sealed record Par2CreateRequest
{
    /// <summary>Absolute path of the index .par2 file to write.</summary>
    public required string Par2Path { get; init; }

    /// <summary>Folder the stored names are relative to.</summary>
    public required string BasePath { get; init; }

    /// <summary>Absolute paths of the files to protect; all must lie under <see cref="BasePath"/>.</summary>
    public required IReadOnlyList<string> Files { get; init; }

    public int RedundancyPercent { get; init; } = 10;

    /// <summary>Exact recovery block count (-c); replaces <see cref="RedundancyPercent"/> when set.</summary>
    public int? RecoveryBlockCount { get; init; }

    /// <summary>Source block count (-b). Leave null to use <see cref="BlockSize"/> or the engine default.</summary>
    public int? BlockCount { get; init; }

    /// <summary>Block size in bytes (-s), a multiple of 4. Ignored when <see cref="BlockCount"/> is set.</summary>
    public long? BlockSize { get; init; }

    /// <summary>Number of recovery files (-n, at most 31).</summary>
    public int? RecoveryFileCount { get; init; }

    /// <summary>Memory limit in MB (-m).</summary>
    public int? MemoryMB { get; init; }

    public bool UniformRecoveryFiles { get; init; } = true;
}
