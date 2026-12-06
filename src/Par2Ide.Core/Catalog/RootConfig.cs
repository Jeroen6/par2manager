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

    /// <summary>Files at least this large get a per-file set in the auto plan.</summary>
    public long PerFileThresholdBytes { get; init; } = 512L * 1024 * 1024;

    /// <summary>Upper bound for a folder set: 8 GB = 32,768 blocks of 256 KB.</summary>
    public long FolderSetMaxBytes { get; init; } = 8L * 1024 * 1024 * 1024;

    public int FolderSetMaxFiles { get; init; } = 10_000;

    /// <summary>
    /// Recovery data as a share of the data. Bitrot damages a few blocks at a time, so 5% (100 recovery blocks for a
    /// per-file set of 2,000 blocks) is plenty; more only helps against larger damage such as bad sectors.
    /// </summary>
    public int RedundancyPercent { get; init; } = 5;

    /// <summary>Recovery (.volNN+NN.par2) files per set, 1–31; next to the small index .par2 file.</summary>
    public int RecoveryFileCount { get; init; } = 1;

    /// <summary>With several recovery files: equal sizes (true) or doubling sizes, par2's default (false).</summary>
    public bool UniformRecoveryFiles { get; init; } = true;

    /// <summary>The strategy the create preview starts with.</summary>
    public PlanMode DefaultStrategy { get; init; } = PlanMode.Auto;

    /// <summary>For the per-subfolder strategy: 1 = direct subfolders.</summary>
    public int SubfolderDepth { get; init; } = 1;

    /// <summary>Files at or over <see cref="PerFileThresholdBytes"/> get a set of their own.</summary>
    public bool LargeFilesSeparate { get; init; } = true;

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
