using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace GUIClient.Agents;

/// <summary>One mounted file system: where it is mounted, its type, and whether the kernel calls it local.</summary>
public sealed record AgentMount(string MountPoint, string FileSystem, bool Local);

/// <summary>
/// T522: the kernel's view of mounted file systems, read from memory without asking any server, and of the file system an
/// opened handle lives on. Injectable so the rules can be tested with a table of any shape.
/// </summary>
public interface IAgentVolumes
{
    /// <summary>Every mount; null when the table cannot be read.</summary>
    IReadOnlyList<AgentMount>? Mounts();

    /// <summary>The file system an opened file lives on; null when it cannot be told.</summary>
    AgentMount? OfHandle(SafeFileHandle handle);
}

/// <summary>T522: which mounts a path may be on, and whether all of them are local file systems of a known type.</summary>
public static class AgentVolumeRules
{
    // A Unix root mount ("/") has no parts, so it holds every absolute path; a Windows root ("C:\") holds that drive.
    /// <summary>File systems taken as local (Windows reports a drive type instead: "fixed" and "removable").</summary>
    public static readonly IReadOnlySet<string> LocalFileSystems = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "apfs", "hfs", "hfsplus", "msdos", "vfat", "exfat", "ntfs", "ntfs3", "udf", "cd9660", "ext2", "ext3", "ext4", "xfs",
        "btrfs", "tmpfs", "f2fs", "zfs", "overlay", "fixed", "removable"
    };

    private const string MacDataVolume = "/System/Volumes/Data";

    public static bool IsAccepted(AgentMount mount) => mount.Local && LocalFileSystems.Contains(mount.FileSystem);

    /// <summary>
    /// Null when every mount that could hold <paramref name="path"/> is local and of a known type. Names are compared by
    /// <see cref="AgentNameFold.Key"/> (wider than any file system's own folding) and, on macOS, also through the Data
    /// volume's firmlinks, so more mounts count as holding, never fewer. This does not by itself stop a spelling the file
    /// system folds in a way this does not: <see cref="AgentLocalPath.Walk"/> passes the names as each parent lists them.
    /// </summary>
    public static string? Problem(string path, IAgentVolumes volumes)
    {
        var mounts = volumes.Mounts();
        if (mounts is null || mounts.Count == 0) return "the mount table cannot be read";
        var forms = Forms(path).ToList();
        var holding = mounts.Where(m => forms.Any(f => IsUnder(f, m.MountPoint))).ToList();
        if (holding.Count == 0) return "no mount holds it";
        var refused = holding.FirstOrDefault(m => !IsAccepted(m));
        return refused is null ? null : $"on a {refused.FileSystem} file system that is not taken as local";
    }

    private static readonly string[] MacDataParts = Parts(MacDataVolume);

    private static IEnumerable<string[]> Forms(string path)
    {
        var parts = Parts(path);
        yield return parts;
        if (!path.Replace('\\', '/').StartsWith('/')) yield break;
        if (parts.Length >= MacDataParts.Length && MacDataParts.Select((p, i) => Same(p, parts[i])).All(same => same))
            yield return parts[MacDataParts.Length..];
        else
            yield return MacDataParts.Concat(parts).ToArray();
    }

    private static bool IsUnder(string[] path, string mountPoint)
    {
        var mount = Parts(mountPoint);
        return mount.Length <= path.Length && mount.Select((m, i) => Same(m, path[i])).All(same => same);
    }

    private static string[] Parts(string path) => path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);

    private static bool Same(string a, string b) =>
        string.Equals(a, b, StringComparison.Ordinal) || AgentNameFold.Key(a) == AgentNameFold.Key(b);
}

/// <summary>
/// T522: a key under which two names are equal whenever a file system could take them as the same name: compatibility
/// decomposition (Kelvin sign, long s, ligatures, NFC against NFD), case in both directions, and ß as ss. It is wider than
/// APFS, HFS+, NTFS or a case-insensitive ext4: it may take two different names as one (then the caller refuses), and is
/// meant never to take as different two names the file system takes as one.
/// </summary>
public static class AgentNameFold
{
    public static string Key(string name)
    {
        var folded = Decompose(name).ToUpperInvariant().ToLowerInvariant().Replace("ß", "ss", StringComparison.Ordinal);
        return Decompose(folded);
    }

    private static string Decompose(string text)
    {
        try
        {
            return text.Normalize(NormalizationForm.FormKD);
        }
        catch (ArgumentException)
        {
            return text; // ill-formed UTF-16: compared as it is
        }
    }
}

/// <summary>
/// T522: the names a folder lists, read without looking at any of them. .NET's own enumeration follows each link it lists
/// to tell whether it is a folder, which would reach whatever volume a link next to the file points at; readdir does not.
/// </summary>
public static class AgentDirectory
{
    /// <summary>The names, "." and ".." left out; <paramref name="stop"/> is checked before the listing and at every name.</summary>
    public static IReadOnlyList<string> Names(string directory, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        if (OperatingSystem.IsWindows())
            return Directory.EnumerateFileSystemEntries(directory).Select(e =>
            {
                stop.ThrowIfCancellationRequested();
                return Path.GetFileName(e);
            }).ToList();
        var mac = OperatingSystem.IsMacOS();
        var dir = mac && X64 ? OpenDirX64(directory) : OpenDir(directory);
        if (dir == IntPtr.Zero) throw new IOException("the folder cannot be listed");
        try
        {
            var names = new List<string>();
            for (var entry = Next(dir, mac); entry != IntPtr.Zero; entry = Next(dir, mac))
            {
                stop.ThrowIfCancellationRequested();
                // struct dirent: the name starts at byte 21 on macOS (64-bit inodes), 19 on Linux (glibc and musl alike).
                var name = Marshal.PtrToStringUTF8(entry + (mac ? 21 : 19)) ?? "";
                if (name is not ("" or "." or "..")) names.Add(name);
            }
            return names;
        }
        finally
        {
            CloseDir(dir);
        }
    }

    private static bool X64 => RuntimeInformation.ProcessArchitecture == Architecture.X64;

    private static IntPtr Next(IntPtr dir, bool mac) => mac && X64 ? ReadDirX64(dir) : ReadDir(dir);

    [DllImport("libc", EntryPoint = "opendir")] private static extern IntPtr OpenDir([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport("libc", EntryPoint = "opendir$INODE64")] private static extern IntPtr OpenDirX64([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport("libc", EntryPoint = "readdir")] private static extern IntPtr ReadDir(IntPtr dir);
    [DllImport("libc", EntryPoint = "readdir$INODE64")] private static extern IntPtr ReadDirX64(IntPtr dir);
    [DllImport("libc", EntryPoint = "closedir")] private static extern int CloseDir(IntPtr dir);
}

/// <summary>T522: the operating system's own tables (macOS getfsstat/fstatfs, Linux mountinfo/fstatfs, Windows drive types).</summary>
public sealed class SystemAgentVolumes : IAgentVolumes
{
    public static readonly SystemAgentVolumes Instance = new();

    public IReadOnlyList<AgentMount>? Mounts()
    {
        try
        {
            if (OperatingSystem.IsMacOS()) return MacMounts();
            if (OperatingSystem.IsLinux()) return LinuxMounts();
            if (OperatingSystem.IsWindows()) return WindowsMounts();
        }
        catch (Exception)
        {
            // Unreadable: the caller refuses.
        }
        return null;
    }

    public AgentMount? OfHandle(SafeFileHandle handle)
    {
        try
        {
            if (OperatingSystem.IsMacOS()) return MacOfHandle(handle);
            if (OperatingSystem.IsLinux()) return LinuxOfHandle(handle);
            if (OperatingSystem.IsWindows()) return WindowsOfHandle(handle);
        }
        catch (Exception)
        {
            // Unknown: the caller refuses.
        }
        return null;
    }

    // ---- macOS: struct statfs (64-bit inode layout), MNT_LOCAL, getfsstat with MNT_NOWAIT ------------------------------

    private const int MacStatfsSize = 2168;
    private const int MacFlagsOffset = 64;
    private const int MacTypeNameOffset = 72;
    private const int MacMountOnOffset = 88;
    private const uint MacMntLocal = 0x00001000;
    private const int MacMntNoWait = 2;

    [DllImport("libc", EntryPoint = "getfsstat")] private static extern int GetFsStatArm(IntPtr buffer, int size, int mode);
    [DllImport("libc", EntryPoint = "getfsstat$INODE64")] private static extern int GetFsStatX64(IntPtr buffer, int size, int mode);
    [DllImport("libc", EntryPoint = "fstatfs")] private static extern int FStatFsArm(int fd, IntPtr buffer);
    [DllImport("libc", EntryPoint = "fstatfs$INODE64")] private static extern int FStatFsX64(int fd, IntPtr buffer);

    private static bool X64 => RuntimeInformation.ProcessArchitecture == Architecture.X64;

    private static IReadOnlyList<AgentMount>? MacMounts()
    {
        var count = X64 ? GetFsStatX64(IntPtr.Zero, 0, MacMntNoWait) : GetFsStatArm(IntPtr.Zero, 0, MacMntNoWait);
        if (count <= 0) return null;
        count += 8; // room for a mount that appears in between
        var buffer = Marshal.AllocHGlobal(count * MacStatfsSize);
        try
        {
            var read = X64 ? GetFsStatX64(buffer, count * MacStatfsSize, MacMntNoWait)
                : GetFsStatArm(buffer, count * MacStatfsSize, MacMntNoWait);
            if (read <= 0) return null;
            return Enumerable.Range(0, read).Select(i => MacMount(buffer + i * MacStatfsSize)).ToList();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static AgentMount? MacOfHandle(SafeFileHandle handle)
    {
        var buffer = Marshal.AllocHGlobal(MacStatfsSize);
        try
        {
            var fd = (int)handle.DangerousGetHandle();
            return (X64 ? FStatFsX64(fd, buffer) : FStatFsArm(fd, buffer)) == 0 ? MacMount(buffer) : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static AgentMount MacMount(IntPtr entry)
    {
        var flags = (uint)Marshal.ReadInt32(entry, MacFlagsOffset);
        return new AgentMount(CString(entry + MacMountOnOffset, 1024), CString(entry + MacTypeNameOffset, 16),
            (flags & MacMntLocal) != 0);
    }

    private static string CString(IntPtr at, int max)
    {
        var bytes = new byte[max];
        Marshal.Copy(at, bytes, 0, max);
        var end = Array.IndexOf(bytes, (byte)0);
        return Encoding.UTF8.GetString(bytes, 0, end < 0 ? max : end);
    }

    // ---- Linux: /proc/self/mountinfo, statfs f_type magic numbers ------------------------------------------------------

    [DllImport("libc", EntryPoint = "fstatfs")] private static extern int LinuxFStatFs(int fd, IntPtr buffer);

    private static readonly Dictionary<long, string> LinuxMagic = new()
    {
        [0xEF53] = "ext4", [0x58465342] = "xfs", [0x9123683E] = "btrfs", [0x01021994] = "tmpfs", [0x4d44] = "vfat",
        [0x2011BAB0] = "exfat", [0x5346544e] = "ntfs", [0x7366746e] = "ntfs3", [0xF2F52010] = "f2fs", [0x2FC12FC1] = "zfs",
        [0x794c7630] = "overlay", [0x482b] = "hfsplus", [0x6969] = "nfs", [0x517B] = "smb", [0xFF534D42] = "cifs",
        [0xFE534D42] = "smb2", [0x65735546] = "fuse"
    };

    private static IReadOnlyList<AgentMount> LinuxMounts() =>
        File.ReadAllLines("/proc/self/mountinfo").Select(line =>
        {
            var fields = line.Split(' ');
            var separator = Array.IndexOf(fields, "-");
            var type = fields[separator + 1];
            return new AgentMount(Unescape(fields[4]), type, !type.StartsWith("fuse", StringComparison.Ordinal));
        }).ToList();

    private static string Unescape(string field) =>
        System.Text.RegularExpressions.Regex.Replace(field, @"\\([0-7]{3})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 8)).ToString());

    private static AgentMount? LinuxOfHandle(SafeFileHandle handle)
    {
        var buffer = Marshal.AllocHGlobal(256);
        try
        {
            if (LinuxFStatFs((int)handle.DangerousGetHandle(), buffer) != 0) return null;
            var magic = Marshal.ReadInt64(buffer) & 0xFFFFFFFF;
            return LinuxMagic.TryGetValue(magic, out var type) ? new AgentMount("", type, type is not ("nfs" or "smb" or "cifs" or "smb2" or "fuse")) : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    // ---- Windows: drive types, the final path of a handle ----------------------------------------------------------

    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern uint GetDriveTypeW(string root);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint size, uint flags);

    private static IReadOnlyList<AgentMount> WindowsMounts() =>
        Enumerable.Range('A', 26).Select(c => $"{(char)c}:\\").Select(root => WindowsMount(root)).Where(m => m is not null)
            .Select(m => m!).ToList();

    private static AgentMount? WindowsMount(string root) => GetDriveTypeW(root) switch
    {
        2 => new AgentMount(root, "removable", true),
        3 => new AgentMount(root, "fixed", true),
        4 => new AgentMount(root, "remote", false),
        5 => new AgentMount(root, "cdrom", true),
        6 => new AgentMount(root, "ramdisk", true),
        _ => null
    };

    private static AgentMount? WindowsOfHandle(SafeFileHandle handle)
    {
        var path = new StringBuilder(32768);
        if (GetFinalPathNameByHandleW(handle, path, (uint)path.Capacity, 0) == 0) return null;
        var final = path.ToString();
        if (final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return new AgentMount(final, "remote", false);
        if (!final.StartsWith(@"\\?\", StringComparison.Ordinal) || final.Length < 7) return null;
        return WindowsMount(final.Substring(4, 3));
    }
}
