using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Scatto.Core;

/// <summary>
/// Ciò che supera la capienza del cestino Windows lo elimina per sempre e, se non gli si lascia fare domande, non lo dice.
/// Qui lo si scopre prima. Vale per una sola operazione: ciò che vi entra insieme deve starci tutto.
/// </summary>
sealed class BinRoom
{
    const string Volumes = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\";

    readonly Dictionary<string, long> left = new(StringComparer.OrdinalIgnoreCase);

    public bool Fits(string path)
    {
        var disk = new StringBuilder(1024);
        if (!GetVolumePathName(path, disk, disk.Capacity)) return true; // in rete e simili: lo dice Windows, elemento per elemento
        var root = disk.ToString();
        if (!left.TryGetValue(root, out var room)) room = Capacity(root);
        foreach (var size in Sizes(path))
            if ((room -= size) < 0) return false;
        left[root] = room;
        return true;
    }

    static long Capacity(string root)
    {
        var name = new StringBuilder(64);
        if (GetVolumeNameForVolumeMountPoint(root, name, name.Capacity) && name.ToString() is var volume && volume.IndexOf('{') is > 0 and var start)
        {
            using var settings = Registry.CurrentUser.OpenSubKey(Volumes + volume[start..].TrimEnd('\\'));
            if (settings?.GetValue("NukeOnDelete") is 1) return 0;
            if (settings?.GetValue("MaxCapacity") is int megabytes) return (long)(uint)megabytes << 20;
        }
        // Cestino mai usato su questo disco: Windows riserva almeno il 5%.
        return GetDiskFreeSpaceEx(root, out _, out var total, out _) ? total / 20 : long.MaxValue;
    }

    static IEnumerable<long> Sizes(string path) => !Directory.Exists(path)
        ? new FileInfo(path) is { Exists: true } file ? [file.Length] : []
        : new FileSystemEnumerable<long>(path, (ref FileSystemEntry e) => e.IsDirectory ? 0 : e.Length,
            new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }) { ShouldRecursePredicate = FolderReader.IsNotLink };

    [DllImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", CharSet = CharSet.Unicode)]
    static extern bool GetVolumePathName(string path, StringBuilder root, int size);
    [DllImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", CharSet = CharSet.Unicode)]
    static extern bool GetVolumeNameForVolumeMountPoint(string root, StringBuilder name, int size);
    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode)]
    static extern bool GetDiskFreeSpaceEx(string root, out long free, out long total, out long totalFree);
}
