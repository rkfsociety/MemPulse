using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MemPulse.Core.Helper;

/// <summary>Checks that pkexec will execute code from a root-owned, non-writable installation.</summary>
[SupportedOSPlatform("linux")]
public static class LinuxTrustedHelper
{
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Statx
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(20)] public uint Uid;
        [FieldOffset(28)] public ushort Mode;
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int ReadStat(int dirFd, string path, int flags, uint mask, out Statx stat);

    public static bool IsTrusted(string installDirectory)
    {
        try
        {
            string directory = Path.GetFullPath(installDirectory);
            for (DirectoryInfo? current = new(directory); current is not null; current = current.Parent)
                if (!IsRootOwned(current.FullName, directory: true)) return false;
            string helper = Path.Combine(directory, "MemPulse.Helper");
            if (!IsRootOwned(helper, directory: false)) return false;

            // Framework-dependent builds can load assemblies beside the apphost.
            var pending = new Stack<string>();
            pending.Push(directory);
            int count = 0;
            while (pending.TryPop(out string? current))
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(current))
                {
                    if (++count > 4096 || !TryRead(entry, out var stat)) return false;
                    int type = stat.Mode & 0xF000;
                    if (!Safe(stat) || type is not (0x4000 or 0x8000)) return false;
                    if (type == 0x4000) pending.Push(entry);
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            EntryPointNotFoundException or DllNotFoundException or ArgumentException)
        { return false; }
    }

    private static bool IsRootOwned(string path, bool directory) =>
        TryRead(path, out var stat) && Safe(stat) &&
        (stat.Mode & 0xF000) == (directory ? 0x4000 : 0x8000);

    private static bool Safe(Statx stat) => (stat.Mask & 0xB) == 0xB && stat.Uid == 0 && (stat.Mode & 0x12) == 0;

    private static bool TryRead(string path, out Statx stat) =>
        ReadStat(-100, path, 0x100, 0x7ff, out stat) == 0; // AT_SYMLINK_NOFOLLOW
}
