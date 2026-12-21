using System.Diagnostics;
using MemPulse.Core.Platform.Linux;

namespace MemPulse.Core.Platform;

public static class ProcessIdentity
{
    public static ulong Read(int pid)
    {
        if (OperatingSystem.IsLinux())
            return LinuxProcfs.TryReadStartTicks(pid, out ulong ticks) ? ticks : 0;
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return (ulong)process.StartTime.ToUniversalTime().Ticks;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { return 0; }
        }
        return 0;
    }
}
