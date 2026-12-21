using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using MemPulse.Core;
using MemPulse.Core.Helper;

namespace MemPulse.Helper;

internal static class WindowsCleanupExecutor
{
    [SupportedOSPlatform("windows")]
    public static bool IsElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", EntryPoint = "K32EmptyWorkingSet", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessCritical(IntPtr process, out bool critical);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit,
        out long kernel, out long user);

    [SupportedOSPlatform("windows")]
    public static HelperReport TrimProcess(int pid, ulong expectedIdentity = 0)
    {
        HelperReport Result(bool success, string detail) => new(success, detail,
            [new CleanupStep("Процесс " + pid, success, detail)], DateTimeOffset.UtcNow);
        if (!IsElevated) return Result(false, "Нужны права администратора.");
        if (pid <= 4 || pid == Environment.ProcessId) return Result(false, "Недопустимый PID.");
        IntPtr handle = OpenProcess(0x0100 | 0x1000, false, pid);
        if (handle == IntPtr.Zero) return Result(false, new Win32Exception(Marshal.GetLastWin32Error()).Message);
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User?.Value is not { } sid || AutomaticCleanup.WindowsHandleSid(handle) != sid)
                return Result(false, "Процесс принадлежит другому пользователю.");
            if (!IsProcessCritical(handle, out bool critical) || critical)
                return Result(false, "Критический процесс или статус недоступен.");
            if (expectedIdentity != 0 && (!GetProcessTimes(handle, out long created, out _, out _, out _) ||
                (ulong)DateTime.FromFileTimeUtc(created).Ticks != expectedIdentity))
                return Result(false, "Процесс завершился или PID был переиспользован.");
            return EmptyWorkingSet(handle)
                ? Result(true, "Запрошено уменьшение рабочего набора.")
                : Result(false, new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }
        finally { CloseHandle(handle); }
    }
}
