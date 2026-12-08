using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Par2Manager.Core.Catalog;

public enum CatalogEventType
{
    Indexed,
    Created,
    Verified,
    Repaired,
}

public enum VerifyOutcome
{
    Ok,
    Damaged,
    Failed,
}

/// <summary>
/// One line of <c>.par2manager/events.jsonl</c>. Sets are identified by recovery set ID (hex),
/// which is stable for a set's lifetime and does not depend on where it is stored.
/// </summary>
public sealed record CatalogEvent
{
    public required DateTime Utc { get; init; }
    public required CatalogEventType Type { get; init; }
    public string? SetId { get; init; }

    /// <summary>Index file of the set, relative to the root, for humans reading the log.</summary>
    public string? Par2File { get; init; }

    public VerifyOutcome? Outcome { get; init; }
    public int? DamagedBlocks { get; init; }
    public int? RecoveryBlocksAvailable { get; init; }
    public string? Detail { get; init; }

    /// <summary>Verified events: how the set was checked; absent = a full verify.</summary>
    public VerifyKind? Kind { get; init; }
}

/// <summary>
/// Append-only JSON-lines log. It is the second copy of the verify history next to the
/// catalog database: a damaged line costs one event, never the file.
/// </summary>
public sealed class EventLog(string path)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        TypeInfoResolver = CoreJsonContext.Default,
    };

    private static JsonTypeInfo<CatalogEvent> Info => (JsonTypeInfo<CatalogEvent>)Json.GetTypeInfo(typeof(CatalogEvent));

    public string Path { get; } = path;

    private readonly Lock _gate = new();

    /// <summary>Thread-safe: parallel verifies append to the same log.</summary>
    public void Append(CatalogEvent e)
    {
        var line = JsonSerializer.Serialize(e, Info) + "\n";
        lock (_gate)
        {
            // One write call per line with FileShare.Read; WriteThrough so a crash loses at most this line.
            using var fs = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
            fs.Write(Encoding.UTF8.GetBytes(line));
        }
    }

    public sealed record ReadResult(IReadOnlyList<CatalogEvent> Events, int CorruptLines);

    public ReadResult ReadAll()
    {
        if (!File.Exists(Path)) return new([], 0);
        var events = new List<CatalogEvent>();
        int corrupt = 0;
        foreach (var line in File.ReadLines(Path, Encoding.UTF8))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var e = JsonSerializer.Deserialize(line, Info);
                if (e is null) corrupt++;
                else events.Add(e);
            }
            catch (JsonException) { corrupt++; }
        }
        return new(events, corrupt);
    }
}
