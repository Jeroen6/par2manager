using System.Text.Json;
using System.Text.Json.Serialization;
using Par2Ide.Core.Planning;

namespace Par2Ide.Core.Catalog;

public enum StorageMedia
{
    Unknown,
    Hdd,
    Ssd,
    Network,
}

/// <summary>Contents of <c>.paride/root.json</c>: identity and settings of one root.</summary>
public sealed record RootConfig
{
    public const int CurrentFormatVersion = 1;

    public int FormatVersion { get; init; } = CurrentFormatVersion;

    /// <summary>Identifies the root independently of drive letter or mount point.</summary>
    public Guid RootId { get; init; }

    public StorageMedia Media { get; init; } = StorageMedia.Unknown;



    /// <summary>Auto: small folders are packed together until a set reaches this size.</summary>
    public long MergeTargetBytes { get; init; } = 512L * 1024 * 1024;

    /// <summary>Auto: a file of this size or more gets a set of its own; the rest of its folder stays a folder set.</summary>
    public long LargeFileBytes { get; init; } = 16L * 1024 * 1024 * 1024;

    /// <summary>Auto: a folder whose own files add up to more than this gets a set per file (a season of REMUX
    /// episodes); also the most Auto packs into one set.</summary>
    public long PerFileFolderBytes { get; init; } = 200L * 1024 * 1024 * 1024;

    /// <summary>Auto: the most files it packs into one set.</summary>
    public int FolderSetMaxFiles { get; init; } = 10_000;

    /// <summary>
    /// Recovery data as a share of the data; may be a fraction. Bitrot damages a few blocks at a time, so with many
    /// small blocks a little goes far: 0.25% of 32,768 blocks is 82 recovery blocks. The app computes the recovery
    /// block count itself (at least 1) and passes it to the engine as <c>-c</c>.
    /// </summary>
    public double RedundancyPercent { get; init; } = 0.25;

    /// <summary>
    /// Source blocks for a per-file set, 100–32,768. More blocks are smaller blocks: a flipped bit costs less recovery
    /// data, at the price of larger checksum tables (20 bytes per block in every par2 file). Folder sets always use as
    /// many blocks as the PAR2 limit allows, so that small files waste little.
    /// </summary>
    public int SourceBlocksPerFile { get; init; } = 32_768;

    /// <summary>Recovery (.volNN+NN.par2) files per set, 1–31; next to the small index .par2 file.</summary>
    public int RecoveryFileCount { get; init; } = 1;

    /// <summary>With several recovery files: equal sizes (true) or doubling sizes, par2's default (false).</summary>
    public bool UniformRecoveryFiles { get; init; } = true;

    /// <summary>The strategy the create preview starts with.</summary>
    public PlanMode DefaultStrategy { get; init; } = PlanMode.Auto;

    /// <summary>For the per-subfolder strategy: 1 = direct subfolders.</summary>
    public int SubfolderDepth { get; init; } = 1;


    /// <summary>A set not verified for this long counts as overdue.</summary>
    public int VerifyIntervalDays { get; init; } = 90;

    /// <summary>
    /// Verifies that may run at the same time on this root. Null = by medium: 2 on an SSD, 1 on a hard disk, a network
    /// share or an unknown medium (parallel reads only add seeks there). Create and repair always run one at a time.
    /// </summary>
    public int? ParallelJobs { get; init; }

    [JsonIgnore]
    public int EffectiveParallelJobs => Math.Clamp(ParallelJobs ?? (Media == StorageMedia.Ssd ? 2 : 1), 1, 8);

    /// <summary>
    /// Files that never need parity: a name (<c>Thumbs.db</c>), a wildcard (<c>*.nfo</c>), or with a '/' a path
    /// relative to the root (<c>Videos/*.txt</c>). Case-insensitive.
    /// </summary>
    public IReadOnlyList<string> ExcludedNames { get; init; } = ["Thumbs.db", "desktop.ini", ".DS_Store"];

    /// <summary>
    /// Strategies remembered per folder ("Movies": per subfolder; "Series": per subfolder, depth 2). A plan of a folder
    /// at or above a rule groups that rule's subtree by the rule.
    /// </summary>
    public IReadOnlyList<FolderRule> FolderRules { get; init; } = [];

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static RootConfig Load(string path) =>
        JsonSerializer.Deserialize<RootConfig>(File.ReadAllText(path), Json)
        ?? throw new InvalidDataException($"{path} is empty.");

    /// <summary>Writes via a temporary file and rename, so a crash never leaves a half-written file.</summary>
    public void Save(string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>A strategy remembered for one folder (relative to the root, '/' separators).</summary>
public sealed record FolderRule(string Path, PlanMode Mode, int Depth = 1)
{
    public PlanOptions Options => new() { Mode = Mode, Depth = Depth };
}
