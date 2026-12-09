using Par2Manager.Core.Indexing;

namespace Par2Manager.Core.Operations;

/// <summary>
/// The files to hand par2 with a set, so that it recognises members under another name (doc/spec.md, Renamed
/// files). The index only guesses, from sizes; par2 decides by content ("is a match for"), and only what it confirms
/// is stored.
/// </summary>
public static class RenameCandidates
{
    /// <summary>
    /// Files par2 confirmed before (members found under another name), and for each member that is gone, every file
    /// without parity of exactly its size in the set's folders. Relative paths, in path order. Empty for a set with
    /// nothing gone and nothing renamed, so ordinary verifies run as before.
    /// </summary>
    public static IReadOnlyList<string> For(RootIndex index, ParSet set)
    {
        var extra = new List<string>();
        // Passed again each time: par2 only knows the names in the set, and would report the member as missing.
        extra.AddRange(set.Members.Where(m => m.RenamedFrom is not null && m.ResolvedRelPath is not null)
            .Select(m => m.ResolvedRelPath!));

        var gone = set.Members.Where(m => m.Status == MemberStatus.Missing).ToList();
        if (gone.Count > 0)
        {
            var sizes = gone.Select(m => m.Length).ToHashSet();
            // Case-insensitive: one candidate too many costs par2 a quick look at a file, one too few a rename missed.
            var folders = set.Members.Select(m => RootIndexer.Resolve(set.BasePath, m.Name)).OfType<string>()
                .Select(RootIndexer.DirName)
                .Append(set.BasePath)
                .Append(RootIndexer.DirName(set.Par2Files[0]))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            extra.AddRange(index.Uncovered
                .Where(f => sizes.Contains(f.Size) && folders.Contains(RootIndexer.DirName(f.RelPath)))
                .Select(f => f.RelPath)
                .Order(StringComparer.Ordinal));
        }
        return extra.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
