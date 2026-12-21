using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Collections.Concurrent;
using MemPulse.Core.Helper;

namespace MemPulse.Helper;

/// <summary>Drop root before reading target mappings. Retain only CAP_SYS_NICE for process_madvise.</summary>
[SupportedOSPlatform("linux")]
internal sealed class LinuxPrivilege : IDisposable
{
    [ThreadStatic] private static bool _restricted;
    public static bool IsRestricted => _restricted;
    private readonly BlockingCollection<Action> _work = new();

    [StructLayout(LayoutKind.Sequential)]
    private struct CapHeader { public uint Version; public int Pid; }
    [StructLayout(LayoutKind.Sequential)]
    private struct CapData { public uint Effective, Permitted, Inheritable; }

    [DllImport("libc", EntryPoint = "geteuid")] private static extern uint GetEuid();
    [DllImport("libc", EntryPoint = "prctl", SetLastError = true)]
    private static extern int Prctl(int option, ulong arg2, ulong arg3, ulong arg4, ulong arg5);
    [DllImport("libc", EntryPoint = "setgroups", SetLastError = true)]
    private static extern int SetGroups(nuint count, IntPtr groups);
    [DllImport("libc", EntryPoint = "setresgid", SetLastError = true)]
    private static extern int SetResGid(uint real, uint effective, uint saved);
    [DllImport("libc", EntryPoint = "setresuid", SetLastError = true)]
    private static extern int SetResUid(uint real, uint effective, uint saved);
    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern long CapSet(long number, ref CapHeader header, [In] CapData[] data);

    private static void RestrictToCaller(int targetPid)
    {
        if (GetEuid() != 0 || !uint.TryParse(Environment.GetEnvironmentVariable("PKEXEC_UID"), out uint uid) ||
            uid == 0 || AutomaticCleanup.LinuxUid(targetPid) != uid)
            throw new UnauthorizedAccessException("Операция разрешена только для процесса вызывающего пользователя через pkexec.");

        string? groupLine = File.ReadLines($"/proc/{targetPid}/status")
            .FirstOrDefault(line => line.StartsWith("Gid:", StringComparison.Ordinal));
        if (groupLine is null || !uint.TryParse(groupLine[4..].Split((char[]?)null,
                StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(), out uint gid))
            throw new UnauthorizedAccessException("Не удалось определить группу пользователя.");

        // PR_SET_KEEPCAPS, followed by an explicit capability set without CAP_SYS_PTRACE.
        if (Prctl(8, 1, 0, 0, 0) != 0 || SetGroups(0, IntPtr.Zero) != 0 ||
            SetResGid(gid, gid, gid) != 0 || SetResUid(uid, uid, uid) != 0)
            throw new UnauthorizedAccessException("Не удалось сбросить права root.");
        var header = new CapHeader { Version = 0x20080522 };
        var caps = new CapData[2];
        caps[0].Effective = caps[0].Permitted = 1u << 23; // CAP_SYS_NICE
        long syscall = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => 126,
            Architecture.Arm64 => 91,
            _ => throw new PlatformNotSupportedException("Архитектура не поддерживается.")
        };
        if (CapSet(syscall, ref header, caps) != 0 || Prctl(8, 0, 0, 0, 0) != 0)
            throw new UnauthorizedAccessException("CAP_SYS_NICE недоступна.");
        _restricted = true;
    }

    // Linux capabilities are per-thread. Keep every process_madvise call on the
    // thread that retained CAP_SYS_NICE, even across asynchronous pipe operations.
    public LinuxPrivilege(int targetPid)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                RestrictToCaller(targetPid);
                ready.SetResult();
                foreach (var action in _work.GetConsumingEnumerable()) action();
            }
            catch (Exception ex) { ready.TrySetException(ex); }
        }) { IsBackground = true, Name = "MemPulse memory advice" };
        worker.Start();
        ready.Task.GetAwaiter().GetResult();
    }

    public Task<HelperReport> TrimAsync(int pid, ulong identity)
    {
        var result = new TaskCompletionSource<HelperReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Add(() =>
        {
            try { result.SetResult(LinuxCleanupExecutor.TrimProcess(pid, identity)); }
            catch (Exception ex) { result.SetException(ex); }
        });
        return result.Task;
    }

    public void Dispose() => _work.CompleteAdding();
}
