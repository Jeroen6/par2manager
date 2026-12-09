using Par2Manager.Core.Par2;

namespace Par2Manager.Core.Indexing;

/// <summary>A data file found on disk, path relative to the root with '/' separators.</summary>
public sealed record FsFile(string RelPath, long Size, DateTime LastWriteUtc);

public enum SetStrategy
{
    /// <summary>The set protects a single file.</summary>
    PerFile,
    /// <summary>All files sit directly in the set's base folder.</summary>
    PerFolder,
    /// <summary>Files sit in subfolders of the base folder.</summary>
    MultiFolder,
    /// <summary>No main packet, or nothing could be resolved.</summary>
    Unknown,
}

public enum MemberStatus
{
    /// <summary>On disk, size matches, not modified after the set was made.</summary>
    Covered,
    /// <summary>Named by the set, not on disk.</summary>
    Missing,
    /// <summary>On disk with a different size than the set records.</summary>
    SizeMismatch,
    /// <summary>On disk, same size, but modified after the set was made: possibly changed.</summary>
    ModifiedAfterSet,
}

/// <param name="RenamedFrom">The path the set names (relative to the root) when the file sits under another name,
/// found through a confirmed rename (<see cref="ConfirmedRename"/>); <see cref="ResolvedRelPath"/> is the current
/// name then. Null for a file under its own name.</param>
public sealed record SetMember(
    Par2Id FileId,
    string Name,
    bool NameDecodedWithFallback,
    long Length,
    string? ResolvedRelPath,
    MemberStatus Status,
    string? RenamedFrom = null);

/// <summary>
/// A member of a set found under another name: par2 confirmed that <see cref="RelPath"/> is a perfect match for the
/// member <see cref="FileId"/> ("is a match for"). Kept while the file keeps the size and modification time it had
/// when confirmed; guesses (same-size candidates) are never stored.
/// </summary>
public sealed record ConfirmedRename(Par2Id SetId, Par2Id FileId, string RelPath, long Size, DateTime LastWriteUtc);

public sealed class ParSet
{
    public required Par2Id RecoverySetId { get; init; }

    /// <summary>All .par2 files of the set, relative paths, index file first.</summary>
    public required IReadOnlyList<string> Par2Files { get; init; }

    /// <summary>Folder the member names are relative to ("" = root).</summary>
    public required string BasePath { get; init; }

    public long SliceSize { get; init; }
    public string? Creator { get; init; }
    public int RecoveryBlocks { get; init; }
    public long Par2Bytes { get; init; }

    /// <summary>Oldest modification time of the set's par2 files. PAR2 records no creation date.</summary>
    public DateTime CreatedUtcApprox { get; init; }

    public SetStrategy Strategy { get; init; }
    public required IReadOnlyList<SetMember> Members { get; init; }

    /// <summary>File IDs listed in the main packet without a file description in any of the set's files.</summary>
    public int UndescribedFiles { get; init; }
    public int DamagedPackets { get; init; }
    public bool HasMainPacket { get; init; }

    public long SourceBlocks => SliceSize <= 0 ? 0 : Members.Sum(m => (m.Length + SliceSize - 1) / SliceSize);
    public long DataBytes => Members.Sum(m => m.Length);
    public bool IsOrphan => Members.Count > 0 && Members.All(m => m.ResolvedRelPath is null);
}

public sealed class RootIndex
{
    public required string RootPath { get; init; }
    public required IReadOnlyDictionary<string, FsFile> Files { get; init; }
    public required IReadOnlyList<ParSet> Sets { get; init; }

    /// <summary>Data file → the sets that cover it (usually one; more than one = overlap).</summary>
    public required IReadOnlyDictionary<string, IReadOnlyList<ParSet>> Coverage { get; init; }

    /// <summary>.par2 files with no readable packet at all.</summary>
    public required IReadOnlyList<string> UnreadablePar2Files { get; init; }

    /// <summary>Data files excluded from coverage (exclude list), relative paths.</summary>
    public required IReadOnlySet<string> Excluded { get; init; }

    public IEnumerable<FsFile> Uncovered =>
        Files.Values.Where(f => !Coverage.ContainsKey(f.RelPath) && !Excluded.Contains(f.RelPath));

    public TimeSpan Duration { get; init; }
}
