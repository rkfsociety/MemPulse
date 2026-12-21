using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using MemPulse.Core;
using MemPulse.Core.Helper;
using MemPulse.Core.Platform;
using MemPulse.Core.Platform.Linux;

namespace MemPulse.Helper;

internal static class AutomaticCleanup
{
    private sealed record Sample(int Pid, ulong Identity, long Working, TimeSpan Cpu, string Name);

    public static async Task RunAsync(ParsedHelperCommand command, Stream reports, LinuxPrivilege? linux, CancellationToken token)
    {
        if (OperatingSystem.IsWindows() && !WindowsCleanupExecutor.IsElevated)
            throw new UnauthorizedAccessException("Для автоочистки нужны права администратора.");
        if (OperatingSystem.IsLinux() && linux is null)
            throw new UnauthorizedAccessException("Для автоочистки необходим помощник с CAP_SYS_NICE.");

        var config = new AutoCleanupConfiguration(command.Threshold, command.CooldownMinutes, command.Targets ?? []);
        if (!config.IsValid) throw new ArgumentException("Не выбраны процессы для автоочистки.");
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User?.Value is not { } current || WindowsSid(command.ParentPid) != current)
                throw new UnauthorizedAccessException("Родительский процесс принадлежит другому пользователю.");
        }
        ulong parentIdentity = command.ParentTicks;
        if (!IsParentAlive(command.ParentPid, parentIdentity)) return;
        var monitor = PlatformServices.CreateMemoryMonitor();
        DateTimeOffset nextAttempt = DateTimeOffset.MinValue;
        await HelperReportChannel.SendAsync(reports, new HelperReport(true, "READY", [], DateTimeOffset.UtcNow), token);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var updates = ReadUpdatesAsync();
        async Task ReadUpdatesAsync()
        {
            try
            {
                while (await HelperReportChannel.ReadConfigurationAsync(reports, lifetime.Token).ConfigureAwait(false) is { } update)
                    Volatile.Write(ref config, update);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or
                System.Text.Json.JsonException or OperationCanceledException) { }
            finally { if (!lifetime.IsCancellationRequested) lifetime.Cancel(); }
        }

        bool Active() => File.Exists(command.MarkerPath) && IsParentAlive(command.ParentPid, parentIdentity);
        bool Allowed()
        {
            try
            {
                return !File.Exists(command.MarkerPath + ".pause") &&
                    DateTime.UtcNow - File.GetLastWriteTimeUtc(command.MarkerPath!) < TimeSpan.FromSeconds(12);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        try
        {
            while (Active() && !lifetime.IsCancellationRequested)
            {
                var current = Volatile.Read(ref config);
                var memory = monitor.ReadMemory();
                if (Allowed() && DateTimeOffset.UtcNow >= nextAttempt &&
                    memory.UsedPercent >= current.Threshold && HasPressure(memory))
                {
                    var first = Snapshot(command.ParentPid, current.Targets);
                    await Task.Delay(TimeSpan.FromSeconds(30), lifetime.Token).ConfigureAwait(false);
                    if (!Active() || !Allowed() || !ReferenceEquals(current, Volatile.Read(ref config))) continue;
                    memory = monitor.ReadMemory();
                    if (memory.UsedPercent < current.Threshold || !HasPressure(memory)) continue;
                    var second = Snapshot(command.ParentPid, current.Targets);
                    var target = second.Values.Where(s =>
                            (!OperatingSystem.IsWindows() || s.Working <= AutoCleanupPolicy.MaxAutomaticWindowsWorkingBytes) &&
                            first.TryGetValue(s.Pid, out var old) &&
                            old.Identity == s.Identity && AutoCleanupPolicy.IsIdleTarget(s.Working, old.Cpu, s.Cpu))
                        .OrderByDescending(s => s.Working).FirstOrDefault();
                    if (target is not null && Active() && Allowed() && ReferenceEquals(current, Volatile.Read(ref config)))
                    {
                        var result = OperatingSystem.IsWindows()
                            ? WindowsCleanupExecutor.TrimProcess(target.Pid, target.Identity)
                            : OperatingSystem.IsLinux() && linux is not null
                                ? await linux.TrimAsync(target.Pid, target.Identity).ConfigureAwait(false)
                                : throw new PlatformNotSupportedException();
                        await Task.Delay(TimeSpan.FromSeconds(2), lifetime.Token).ConfigureAwait(false);
                        var after = monitor.ReadMemory();
                        result = result with { UsedBeforeBytes = memory.Used, UsedAfterBytes = after.Used };
                        await HelperReportChannel.SendAsync(reports, result, lifetime.Token).ConfigureAwait(false);
                        long gain = memory.Used >= after.Used
                            ? (long)Math.Min(memory.Used - after.Used, (ulong)long.MaxValue) : 0;
                        nextAttempt = DateTimeOffset.UtcNow.AddMinutes(AutoCleanupPolicy.EffectiveCooldown(current.CooldownMinutes, gain));
                    }
                }
                await Task.Delay(TimeSpan.FromSeconds(30), lifetime.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            lifetime.Cancel();
            await updates.ConfigureAwait(false);
        }
    }

    private static ulong GetIdentity(int pid) => ProcessIdentity.Read(pid);

    private static bool IsParentAlive(int pid, ulong identity) => identity != 0 && GetIdentity(pid) == identity;

    private static bool HasPressure(MemoryUsage memory)
    {
        if (OperatingSystem.IsWindows()) return IsWindowsLowMemory();
        if (!OperatingSystem.IsLinux() || memory.SwapTotal <= memory.SwapUsed) return false;
        try
        {
            string line = File.ReadLines("/proc/pressure/memory").FirstOrDefault() ?? "";
            string? avg = line.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(p => p.StartsWith("avg10=", StringComparison.Ordinal));
            return avg is not null && double.TryParse(avg.AsSpan(6), NumberStyles.Float,
                CultureInfo.InvariantCulture, out double value) && value >= 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static Dictionary<int, Sample> Snapshot(int parent, IReadOnlyList<string> targets)
    {
        var result = new Dictionary<int, Sample>();
        ulong owner = OperatingSystem.IsLinux() ? LinuxUid(parent) : 0;
        string? sid = OperatingSystem.IsWindows() ? WindowsSid(parent) : null;
        int session;
        try { using var p = Process.GetProcessById(parent); session = p.SessionId; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return result; }
        var names = OperatingSystem.IsLinux()
            ? new LinuxProcfs().ReadProcesses().ToDictionary(p => p.Pid, p => p.Name) : null;
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    int pid = process.Id;
                    if (pid <= 4 || pid == parent || pid == Environment.ProcessId || process.SessionId != session) continue;
                    string name = names is not null && names.TryGetValue(pid, out var linuxName) ? linuxName : process.ProcessName;
                    if (!ProcessExclusion.IsExcluded(name, targets)) continue;
                    if (OperatingSystem.IsWindows() && IsForeground(pid)) continue;
                    if (OperatingSystem.IsLinux() && (owner == ulong.MaxValue || LinuxUid(pid) != owner)) continue;
                    if (OperatingSystem.IsWindows() && (sid is null || WindowsSid(pid) != sid)) continue;
                    ulong identity = GetIdentity(pid);
                    if (identity == 0) continue;
                    result[pid] = new Sample(pid, identity, process.WorkingSet64, process.TotalProcessorTime, name);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or
                    System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or NotSupportedException) { }
            }
        }
        return result;
    }

    internal static ulong LinuxUid(int pid)
    {
        try
        {
            string? line = File.ReadLines($"/proc/{pid}/status")
                .FirstOrDefault(l => l.StartsWith("Uid:", StringComparison.Ordinal));
            return line is not null && ulong.TryParse(line[4..].Split((char[]?)null,
                StringSplitOptions.RemoveEmptyEntries)[0], out ulong uid) ? uid : ulong.MaxValue;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or IndexOutOfRangeException)
        { return ulong.MaxValue; }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateMemoryResourceNotification(int type);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryMemoryResourceNotification(IntPtr handle, [MarshalAs(UnmanagedType.Bool)] out bool state);

    [SupportedOSPlatform("windows")]
    private static bool IsWindowsLowMemory()
    {
        IntPtr handle = CreateMemoryResourceNotification(0);
        if (handle == IntPtr.Zero) return false;
        try { return QueryMemoryResourceNotification(handle, out bool low) && low; }
        finally { CloseHandle(handle); }
    }
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);

    [SupportedOSPlatform("windows")]
    private static bool IsForeground(int pid)
    {
        IntPtr window = GetForegroundWindow();
        return window != IntPtr.Zero && GetWindowThreadProcessId(window, out int foreground) != 0 && foreground == pid;
    }

    [SupportedOSPlatform("windows")]
    internal static string? WindowsSid(int pid)
    {
        IntPtr process = OpenProcess(0x1000, false, pid);
        if (process == IntPtr.Zero) return null;
        try { return WindowsHandleSid(process); }
        finally { CloseHandle(process); }
    }

    [SupportedOSPlatform("windows")]
    internal static string? WindowsHandleSid(IntPtr process)
    {
        if (!OpenProcessToken(process, 0x0008, out IntPtr token)) return null;
        try { using var identity = new WindowsIdentity(token); return identity.User?.Value; }
        finally { CloseHandle(token); }
    }
}
