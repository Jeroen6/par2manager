namespace Par2Ide.Core.Catalog;

/// <summary>
/// Best-effort guess of what a root is stored on. The UI asks the user to confirm it,
/// because USB enclosures often report no type or the wrong one.
/// </summary>
public static class MediaDetector
{
    public static StorageMedia Detect(string rootPath)
    {
        try
        {
            if (rootPath.StartsWith(@"\\", StringComparison.Ordinal)) return StorageMedia.Network;
            if (OperatingSystem.IsLinux()) return DetectLinux(Path.GetFullPath(rootPath));
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(rootPath))!);
            if (drive.DriveType == DriveType.Network) return StorageMedia.Network;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
        // Windows HDD/SSD detection (seek penalty via DeviceIoControl) is not implemented yet.
        return StorageMedia.Unknown;
    }

    private static readonly HashSet<string> NetworkFs = ["cifs", "smb3", "smbfs", "nfs", "nfs4", "sshfs", "fuse.sshfs", "9p"];

    /// <summary>Finds the mount holding the path in /proc/self/mountinfo, then the disk's rotational flag in /sys.</summary>
    internal static StorageMedia DetectLinux(string path)
    {
        if (!File.Exists("/proc/self/mountinfo")) return StorageMedia.Unknown;
        string? bestMount = null, bestDev = null, bestFs = null;
        foreach (var line in File.ReadLines("/proc/self/mountinfo"))
        {
            // id parent major:minor root mountpoint options [optional...] - fstype source superoptions
            var parts = line.Split(' ');
            int dash = Array.IndexOf(parts, "-");
            if (parts.Length < 5 || dash < 0 || dash + 1 >= parts.Length) continue;
            var mount = parts[4].Replace("\\040", " ");
            bool contains = path == mount || path.StartsWith(mount.TrimEnd('/') + "/", StringComparison.Ordinal);
            if (contains && (bestMount is null || mount.Length > bestMount.Length))
            {
                bestMount = mount;
                bestDev = parts[2];
                bestFs = parts[dash + 1];
            }
        }
        if (bestFs is null) return StorageMedia.Unknown;
        if (NetworkFs.Contains(bestFs)) return StorageMedia.Network;

        // /sys/dev/block/M:m is the partition or the disk; the queue lives on the disk.
        var dev = $"/sys/dev/block/{bestDev}";
        foreach (var candidate in new[] { Path.Combine(dev, "queue", "rotational"), Path.Combine(dev, "..", "queue", "rotational") })
        {
            if (!File.Exists(candidate)) continue;
            return File.ReadAllText(candidate).Trim() == "1" ? StorageMedia.Hdd : StorageMedia.Ssd;
        }
        return StorageMedia.Unknown;
    }
}
