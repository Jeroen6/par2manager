using System.Diagnostics;
using System.IO.Enumeration;
using System.Text;
using Par2Ide.Core.Par2;

namespace Par2Ide.Core.Indexing;

public sealed class IndexOptions
{
    /// <summary>Folder names never walked (the catalog folder).</summary>
    public IReadOnlyCollection<string> SkipDirectories { get; init; } = [".paride"];

    /// <summary>File names that never need parity.</summary>
    public IReadOnlyCollection<string> ExcludedFileNames { get; init; } = ["Thumbs.db", "desktop.ini", ".DS_Store"];

    /// <summary>Path comparison for this root. Default: case-insensitive on Windows, sensitive elsewhere.</summary>
    public StringComparer PathComparer { get; init; } =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}

/// <summary>
/// Indexes a root folder: walks it, reads the packets of every .par2 file (never the data
/// files), groups them into sets by recovery set ID and maps every set to the files it covers.
/// </summary>
public static class RootIndexer
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    public static RootIndex Index(string rootPath, IndexOptions? options = null)
    {
        options ??= new IndexOptions();
        var sw = Stopwatch.StartNew();
        rootPath = Path.GetFullPath(rootPath);

        var all = Walk(rootPath, options);
        var files = new Dictionary<string, FsFile>(options.PathComparer);
        var par2 = new List<FsFile>();
        foreach (var f in all)
        {
            if (f.RelPath.EndsWith(".par2", StringComparison.OrdinalIgnoreCase)) par2.Add(f);
            else files[f.RelPath] = f;
        }

        var isExcluded = ExclusionMatcher(options.ExcludedFileNames);
        // Empty files are excluded too: par2 skips them, so they could never get parity, and they hold no bytes to rot.
        var excluded = new HashSet<string>(
            files.Values.Where(f => f.Size == 0 || isExcluded(f.RelPath) || IsKeptOriginal(f.RelPath))
                .Select(f => f.RelPath), options.PathComparer);

        // Read every par2 file and group by recovery set ID.
        var groups = new Dictionary<Par2Id, List<(FsFile File, Par2FileContents Contents)>>();
        var unreadable = new List<string>();
        foreach (var p in par2)
        {
            Par2FileContents contents;
            try { contents = Par2FileReader.Read(Path.Combine(rootPath, p.RelPath)); }
            catch (IOException) { unreadable.Add(p.RelPath); continue; }
            catch (UnauthorizedAccessException) { unreadable.Add(p.RelPath); continue; }

            if (contents.RecoverySetIds.Count == 0) { unreadable.Add(p.RelPath); continue; }
            foreach (var id in contents.RecoverySetIds)
            {
                if (!groups.TryGetValue(id, out var list)) groups[id] = list = [];
                list.Add((p, contents));
            }
        }

        var sets = new List<ParSet>(groups.Count);
        foreach (var (id, members) in groups)
            sets.Add(BuildSet(id, members, files, options.PathComparer));
        sets.Sort((a, b) => options.PathComparer.Compare(a.Par2Files[0], b.Par2Files[0]));

        var coverage = new Dictionary<string, List<ParSet>>(options.PathComparer);
        foreach (var set in sets)
            foreach (var m in set.Members)
                if (m.ResolvedRelPath is not null)
                {
                    if (!coverage.TryGetValue(m.ResolvedRelPath, out var list)) coverage[m.ResolvedRelPath] = list = [];
                    if (!list.Contains(set)) list.Add(set);
                }

        return new RootIndex
        {
            RootPath = rootPath,
            Files = files,
            Sets = sets,
            Coverage = coverage.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<ParSet>)kv.Value, options.PathComparer),
            UnreadablePar2Files = unreadable,
            Excluded = excluded,
            Duration = sw.Elapsed,
        };
    }

    /// <summary>Damaged originals kept by a repair: "&lt;name&gt;.damaged" or "&lt;name&gt;.damaged-2".</summary>
    /// <summary>
    /// Exclusion patterns: a plain name or a wildcard (* and ?) matches the file name; a pattern with '/' matches the
    /// path relative to the root. Case-insensitive.
    /// </summary>
    public static Func<string, bool> ExclusionMatcher(IEnumerable<string> patterns)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nameWild = new List<string>();
        var pathWild = new List<string>();
        foreach (var raw in patterns)
        {
            var p = raw.Trim().Replace('\\', '/').TrimStart('/');
            if (p.Length == 0) continue;
            if (p.Contains('/')) pathWild.Add(p);
            else if (p.IndexOfAny(['*', '?']) >= 0) nameWild.Add(p);
            else names.Add(p);
        }
        return rel =>
        {
            var name = FileName(rel);
            return names.Contains(name)
                || nameWild.Any(w => FileSystemName.MatchesSimpleExpression(w, name, ignoreCase: true))
                || pathWild.Any(w => FileSystemName.MatchesSimpleExpression(w, rel, ignoreCase: true));
        };
    }

    internal static bool IsKeptOriginal(string rel)
    {
        int i = rel.LastIndexOf(".damaged", StringComparison.Ordinal);
        if (i < 0) return false;
        var rest = rel[(i + ".damaged".Length)..];
        return rest.Length == 0 || (rest[0] == '-' && rest.Length > 1 && rest[1..].All(char.IsAsciiDigit));
    }

    private static ParSet BuildSet(
        Par2Id id,
        List<(FsFile File, Par2FileContents Contents)> parts,
        Dictionary<string, FsFile> files,
        StringComparer cmp)
    {
        // The index file is the smallest; volumes follow by name.
        parts.Sort((a, b) =>
        {
            int c = a.File.Size.CompareTo(b.File.Size);
            return c != 0 ? c : cmp.Compare(a.File.RelPath, b.File.RelPath);
        });

        MainPacket? main = parts.Select(p => p.Contents.Main).FirstOrDefault(m => m is not null);
        var descriptions = new Dictionary<Par2Id, FileDescriptionPacket>();
        var unicode = new Dictionary<Par2Id, string>();
        var exponents = new HashSet<uint>();
        string? creator = null;
        int damaged = 0;
        foreach (var (_, c) in parts)
        {
            foreach (var (fid, d) in c.FileDescriptions) descriptions.TryAdd(fid, d);
            foreach (var (fid, n) in c.UnicodeNames) unicode.TryAdd(fid, n);
            exponents.UnionWith(c.RecoveryExponents);
            creator ??= c.Creator;
            damaged += c.DamagedPackets;
        }

        // Members: the recovery file list from the main packet, or every description if it is missing.
        var memberIds = main?.RecoveryFileIds ?? descriptions.Keys.ToList();
        var described = memberIds.Where(descriptions.ContainsKey).Select(fid => descriptions[fid]).ToList();
        var names = described.Select(d => DecodeName(d, unicode)).ToList();

        string par2Dir = DirName(parts[0].File.RelPath);
        string basePath = ChooseBase(par2Dir, names.Select(n => n.Name).ToList(), files);
        var created = parts.Min(p => p.File.LastWriteUtc);

        var members = new List<SetMember>(described.Count);
        for (int i = 0; i < described.Count; i++)
        {
            var d = described[i];
            var (name, fallback) = names[i];
            string? rel = Resolve(basePath, name);
            MemberStatus status;
            if (rel is null || !files.TryGetValue(rel, out var f)) { status = MemberStatus.Missing; rel = null; }
            else
            {
                rel = f.RelPath; // canonical casing as found on disk
                status = f.Size != d.Length ? MemberStatus.SizeMismatch
                    : f.LastWriteUtc > created ? MemberStatus.ModifiedAfterSet
                    : MemberStatus.Covered;
            }
            members.Add(new SetMember(d.FileId, name, fallback, d.Length, rel, status));
        }

        var strategy = members.Count == 0 ? SetStrategy.Unknown
            : members.Count == 1 ? SetStrategy.PerFile
            : members.All(m => !m.Name.Contains('/')) ? SetStrategy.PerFolder
            : SetStrategy.MultiFolder;

        return new ParSet
        {
            RecoverySetId = id,
            Par2Files = parts.Select(p => p.File.RelPath).ToList(),
            BasePath = basePath,
            SliceSize = main?.SliceSize ?? 0,
            Creator = creator,
            RecoveryBlocks = exponents.Count,
            Par2Bytes = parts.Sum(p => p.File.Size),
            CreatedUtcApprox = created,
            Strategy = strategy,
            Members = members,
            UndescribedFiles = memberIds.Count - described.Count,
            DamagedPackets = damaged,
            HasMainPacket = main is not null,
        };
    }

    /// <summary>
    /// Names are relative to a base folder, normally the par2 file's folder. Sets made with a
    /// different base (par2cmdline -B) are found by trying ancestors up to the root and keeping
    /// the one where most names exist. Ties go to the folder closest to the par2 file.
    /// </summary>
    private static string ChooseBase(string par2Dir, List<string> names, Dictionary<string, FsFile> files)
    {
        if (names.Count == 0) return par2Dir;
        string best = par2Dir;
        int bestHits = -1;
        string? dir = par2Dir;
        while (dir is not null)
        {
            int hits = names.Count(n => Resolve(dir, n) is { } r && files.ContainsKey(r));
            if (hits > bestHits) { best = dir; bestHits = hits; }
            if (hits == names.Count) break;
            dir = dir.Length == 0 ? null : DirName(dir);
        }
        return best;
    }

    /// <summary>Joins base and name; null when the name escapes the root or is absolute.</summary>
    public static string? Resolve(string basePath, string name)
    {
        if (name.Length == 0 || name.StartsWith('/') || (name.Length > 1 && name[1] == ':')) return null;
        var parts = new List<string>(basePath.Length == 0 ? [] : basePath.Split('/'));
        foreach (var seg in name.Split('/'))
        {
            if (seg is "" or ".") continue;
            if (seg == "..")
            {
                if (parts.Count == 0) return null;
                parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(seg);
        }
        return parts.Count == 0 ? null : string.Join('/', parts);
    }

    private static (string Name, bool Fallback) DecodeName(FileDescriptionPacket d, Dictionary<Par2Id, string> unicode)
    {
        string name;
        bool fallback = false;
        if (unicode.TryGetValue(d.FileId, out var u)) name = u;
        else
        {
            try { name = StrictUtf8.GetString(d.RawName); }
            catch (DecoderFallbackException) { name = Encoding.Latin1.GetString(d.RawName); fallback = true; }
        }
        return (name.Replace('\\', '/'), fallback);
    }

    private static List<FsFile> Walk(string root, IndexOptions options)
    {
        var skip = new HashSet<string>(options.SkipDirectories, StringComparer.OrdinalIgnoreCase);
        var enumOptions = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint, // follow no links; include hidden and system files
            ReturnSpecialDirectories = false,
        };
        var e = new FileSystemEnumerable<FsFile>(root,
            (ref FileSystemEntry entry) => new FsFile(
                Rel(root, entry.ToFullPath()), entry.Length, entry.LastWriteTimeUtc.UtcDateTime),
            enumOptions)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory,
            ShouldRecursePredicate = (ref FileSystemEntry entry) => !skip.Contains(entry.FileName.ToString()),
        };
        return e.ToList();
    }

    private static string Rel(string root, string full) =>
        Path.GetRelativePath(root, full).Replace('\\', '/');

    public static string DirName(string rel)
    {
        int i = rel.LastIndexOf('/');
        return i < 0 ? "" : rel[..i];
    }

    public static string FileName(string rel)
    {
        int i = rel.LastIndexOf('/');
        return i < 0 ? rel : rel[(i + 1)..];
    }
}
