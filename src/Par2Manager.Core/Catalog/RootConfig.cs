using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Par2Manager.Core.Planning;

namespace Par2Manager.Core.Catalog;

public enum StorageMedia
{
    Unknown,
    Hdd,
    Ssd,
    Network,
}

/// <summary>Contents of <c>.par2manager/root.json</c>: identity and settings of one root.</summary>
public sealed record RootConfig
{
    public const int CurrentFormatVersion = 1;

    public int FormatVersion { get; set; } = CurrentFormatVersion;

    /// <summary>Identifies the root independently of drive letter or mount point.</summary>
    public Guid RootId { get; set; }

    public StorageMedia Media { get; set; } = StorageMedia.Unknown;

    /// <summary>The strategy the create dialog starts with: per folder or per file. (A new key: older roots saved
    /// "Auto" or "PerSubfolder" under <c>defaultStrategy</c>, which is ignored now.)</summary>
    public PlanMode CreateStrategy { get; set; } = PlanMode.PerFolder;

    /// <summary>Per folder, ticked by default: files of <see cref="LargeFileBytes"/> or more get a set of their own.</summary>
    public bool ExceptLargeFiles { get; set; } = true;

    public long LargeFileBytes { get; set; } = 16L * 1024 * 1024 * 1024;

    /// <summary>Per folder, ticked by default: a folder whose own files add up to <see cref="LargeFolderBytes"/> or
    /// more gets a set per file (one set over hundreds of gigabytes is slow to compute and verify).</summary>
    public bool ExceptLargeFolders { get; set; } = true;

    public long LargeFolderBytes { get; set; } = 200L * 1024 * 1024 * 1024;

    /// <summary>Per file, ticked by default: a folder whose own files add up to less than
    /// <see cref="SmallFolderBytes"/> gets one set instead of a set per file.</summary>
    public bool SmallFoldersTogether { get; set; } = true;

    public long SmallFolderBytes { get; set; } = 500L * 1024 * 1024;

    /// <summary>
    /// Recovery data as a share of the data; may be a fraction. Bitrot damages a few blocks at a time, so with many
    /// small blocks a little goes far: 0.25% of 32,768 blocks is 82 recovery blocks. The app computes the recovery
    /// block count itself (at least 1) and passes it to the engine as <c>-c</c>.
    /// </summary>
    public double RedundancyPercent { get; set; } = 0.25;

    /// <summary>
    /// Source blocks for a per-file set, 100–32,768. More blocks are smaller blocks: a flipped bit costs less recovery
    /// data, at the price of larger checksum tables (20 bytes per block in every par2 file). Folder sets always use as
    /// many blocks as the PAR2 limit allows, so that small files waste little.
    /// </summary>
    public int SourceBlocksPerFile { get; set; } = 32_768;

    /// <summary>Recovery (.volNN+NN.par2) files per set, 1–31; next to the small index .par2 file.</summary>
    public int RecoveryFileCount { get; set; } = 1;

    /// <summary>With several recovery files: equal sizes (true) or doubling sizes, par2's default (false).</summary>
    public bool UniformRecoveryFiles { get; set; } = true;

    /// <summary>A set not verified for this long counts as overdue.</summary>
    public int VerifyIntervalDays { get; set; } = 90;

    /// <summary>
    /// Verifies that may run at the same time on this root. Null = by medium: 2 on an SSD, 1 on a hard disk, a network
    /// share or an unknown medium (parallel reads only add seeks there). Create and repair always run one at a time.
    /// </summary>
    public int? ParallelJobs { get; set; }

    [JsonIgnore]
    public int EffectiveParallelJobs => Math.Clamp(ParallelJobs ?? (Media == StorageMedia.Ssd ? 2 : 1), 1, 8);

    /// <summary>
    /// Files that never need parity: a name (<c>Thumbs.db</c>), a wildcard (<c>*.nfo</c>), or with a '/' a path
    /// relative to the root (<c>Videos/*.txt</c>). Case-insensitive.
    /// </summary>
    public IReadOnlyList<string> ExcludedNames { get; set; } = ["Thumbs.db", "desktop.ini", ".DS_Store"];

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        TypeInfoResolver = CoreJsonContext.Default,
    };

    private static JsonTypeInfo<RootConfig> Info => (JsonTypeInfo<RootConfig>)Json.GetTypeInfo(typeof(RootConfig));

    public static RootConfig Load(string path) =>
        JsonSerializer.Deserialize(File.ReadAllText(path), Info)
        ?? throw new InvalidDataException($"{path} is empty.");

    /// <summary>Writes via a temporary file and rename, so a crash never leaves a half-written file.</summary>
    public void Save(string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Info));
        File.Move(tmp, path, overwrite: true);
    }
}/// Properties are settable, not init-only: the source-generated JSON reader then keeps each default for a key the
/// file does not have (init-only properties would all be set, to 0/null, by the generated code).

