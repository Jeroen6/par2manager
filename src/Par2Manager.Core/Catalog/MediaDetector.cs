using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Par2Manager.Core.Catalog;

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
            if (OperatingSystem.IsWindows()) return DetectWindows(drive);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
        return StorageMedia.Unknown;
    }

    /// <summary>
    /// Asks the volume's disk whether it "incurs a seek penalty" (IOCTL_STORAGE_QUERY_PROPERTY with
    /// StorageDeviceSeekPenaltyProperty). Needs no administrator rights. Volumes spanning several disks, and some
    /// USB bridges, do not answer: then Unknown.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static StorageMedia DetectWindows(DriveInfo drive)
    {
        var letter = drive.Name.TrimEnd('\\');
        if (letter.Length != 2 || letter[1] != ':') return StorageMedia.Unknown;
        using var handle = CreateFileW(@"\\.\" + letter, 0, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid) return StorageMedia.Unknown;
        var query = new StoragePropertyQuery { PropertyId = StorageDeviceSeekPenaltyProperty, QueryType = PropertyStandardQuery };
        if (!DeviceIoControl(handle, IoctlStorageQueryProperty, ref query, Marshal.SizeOf<StoragePropertyQuery>(),
                out var desc, Marshal.SizeOf<DeviceSeekPenaltyDescriptor>(), out _, IntPtr.Zero))
            return StorageMedia.Unknown;
        return desc.IncursSeekPenalty != 0 ? StorageMedia.Hdd : StorageMedia.Ssd;
    }

    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const int StorageDeviceSeekPenaltyProperty = 7;
    private const int PropertyStandardQuery = 0;
    private const uint FileShareReadWrite = 0x1 | 0x2;
    private const uint OpenExisting = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct StoragePropertyQuery
    {
        public int PropertyId;
        public int QueryType;
        public byte AdditionalParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceSeekPenaltyDescriptor
    {
        public uint Version;
        public uint Size;
        public byte IncursSeekPenalty;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref StoragePropertyQuery input, int inputSize,
        out DeviceSeekPenaltyDescriptor output, int outputSize, out int returned, IntPtr overlapped);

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
