using System.Text.Json;
using System.Text.Json.Serialization;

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

    public int RedundancyPercent { get; init; } = 10;

    /// <summary>A set not verified for this long counts as overdue.</summary>
    public int VerifyIntervalDays { get; init; } = 90;

    /// <summary>
    /// Verifies that may run at the same time on this root. Null = by medium: 2 on an SSD, 1 on a hard disk, a network
    /// share or an unknown medium (parallel reads only add seeks there). Create and repair always run one at a time.
    /// </summary>
    public int? ParallelJobs { get; init; }

    [JsonIgnore]
    public int EffectiveParallelJobs => Math.Clamp(ParallelJobs ?? (Media == StorageMedia.Ssd ? 2 : 1), 1, 8);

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
