using System.Runtime.InteropServices;

namespace Par2Manager.Core.Catalog;

/// <summary>Free space where a root lives: local drives, mount points and network shares (UNC paths) alike.</summary>
public static class VolumeSpace
{
    /// <summary>Bytes available to the current user at <paramref name="path"/>; null when the system will not say.</summary>
    public static long? Available(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (OperatingSystem.IsWindows())
            {
                // DriveInfo only takes drive letters; GetDiskFreeSpaceEx takes any directory, \\server\share included.
                var dir = full.EndsWith('\\') ? full : full + '\\';
                return GetDiskFreeSpaceExW(dir, out var available, out _, out _) ? (long)available : null;
            }
            // On Linux and macOS DriveInfo accepts any path and asks statvfs for its file system.
            return new DriveInfo(full).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceExW(string directory, out ulong freeBytesAvailable, out ulong totalBytes, out ulong totalFreeBytes);
}
