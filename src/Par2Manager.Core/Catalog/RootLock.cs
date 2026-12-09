using System.Globalization;

namespace Par2Manager.Core.Catalog;

/// <summary>Who holds a root: the computer, the process and since when.</summary>
public sealed record RootLockOwner(string Machine, int ProcessId, DateTime SinceUtc)
{
    public static RootLockOwner Current() =>
        new(Environment.MachineName, Environment.ProcessId, DateTime.UtcNow);

    internal string ToText() =>
        string.Join('\n', Machine, ProcessId.ToString(CultureInfo.InvariantCulture), SinceUtc.ToString("o", CultureInfo.InvariantCulture)) + "\n";

    /// <summary>Null when the text is missing or unreadable (the holder had not written it yet).</summary>
    internal static RootLockOwner? Parse(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 3
            || !int.TryParse(lines[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid)
            || !DateTime.TryParse(lines[2], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var since))
            return null;
        return new RootLockOwner(lines[0], pid, since.ToUniversalTime());
    }
}

/// <summary>The root is open in another Par2 Manager (another window, the CLI or another computer).</summary>
public sealed class RootInUseException(string rootPath, RootLockOwner? owner, Exception inner)
    : IOException(Describe(rootPath, owner), inner)
{
    public string RootPath { get; } = rootPath;

    /// <summary>Null when the holder could not be identified.</summary>
    public RootLockOwner? Owner { get; } = owner;

    private static string Describe(string root, RootLockOwner? owner)
    {
        string where = owner is null ? "in another Par2 Manager"
            : string.Equals(owner.Machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
                ? $"in another Par2 Manager on this computer (process {owner.ProcessId}, since {Since(owner.SinceUtc)})"
                : $"in Par2 Manager on {owner.Machine} (since {Since(owner.SinceUtc)})";
        return $"{root} is already open {where}. Close it there first: two instances working in one root would both "
            + "write its catalog and could run the same jobs twice.";
    }

    private static string Since(DateTime utc)
    {
        var local = utc.ToLocalTime();
        return local.Date == DateTime.Today ? local.ToString("HH:mm", CultureInfo.CurrentCulture)
            : local.ToString("d MMM HH:mm", CultureInfo.CurrentCulture);
    }
}

/// <summary>
/// Keeps two instances, or two computers, from working in one root at once (doc/spec.md, Several instances).
/// <c>lock</c> in the catalog folder is held open without sharing for as long as the root is open; the system releases
/// it when the process ends, even after a crash, so a lock is never left behind. <c>lock.info</c> next to it says who
/// holds it, for the message the next instance shows; it is only information, the open file is the lock.
/// </summary>
public sealed class RootLock : IDisposable
{
    public const string FileName = "lock";
    public const string InfoFileName = "lock.info";

    private readonly FileStream _stream;
    private readonly string _infoPath;

    private RootLock(FileStream stream, string infoPath)
    {
        _stream = stream;
        _infoPath = infoPath;
    }

    /// <summary>Takes the lock of the catalog folder <paramref name="directory"/> of <paramref name="rootPath"/>.</summary>
    /// <exception cref="RootInUseException">Another process, or another open of this root, holds it.</exception>
    public static RootLock Acquire(string directory, string rootPath)
    {
        var infoPath = Path.Combine(directory, InfoFileName);
        FileStream stream;
        try
        {
            // FileShare.None: a sharing violation on Windows and SMB, an exclusive flock on Linux.
            stream = new FileStream(Path.Combine(directory, FileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException e) when (e is not (FileNotFoundException or DirectoryNotFoundException or PathTooLongException))
        {
            throw new RootInUseException(rootPath, ReadOwner(infoPath), e);
        }
        try
        {
            File.WriteAllText(infoPath, RootLockOwner.Current().ToText());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // only information
        return new RootLock(stream, infoPath);
    }

    private static RootLockOwner? ReadOwner(string infoPath)
    {
        try { return File.Exists(infoPath) ? RootLockOwner.Parse(File.ReadAllText(infoPath)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Removes the owner note and releases the lock. The empty lock file stays and is reused next time.</summary>
    public void Dispose()
    {
        try { File.Delete(_infoPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        _stream.Dispose();
    }
}
