using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MemPulse.Core.Helper;
using MemPulse.Core.Platform;
using MemPulse.Helper;
using Xunit;

namespace MemPulse.SmokeTests;

public sealed class LinuxPrivilegeTests
{
    [DllImport("libc", EntryPoint = "getuid")]
    [SupportedOSPlatform("linux")]
    private static extern uint GetUid();

    [Fact]
    public async Task LinuxHelper_RestrictsPrivilegesAndAdvisesOnlyTestChild()
    {
        // Enabled in Linux CI, where passwordless sudo and CAP_SYS_NICE are available.
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("MEMPULSE_PRIVILEGE_TEST") != "1") return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var childStart = new ProcessStartInfo("python3")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        childStart.ArgumentList.Add("-c");
        childStart.ArgumentList.Add("import mmap,time; m=mmap.mmap(-1,32*1024*1024,flags=mmap.MAP_PRIVATE|mmap.MAP_ANONYMOUS,prot=mmap.PROT_READ|mmap.PROT_WRITE); m[::4096]=bytes([1])*len(range(0,len(m),4096)); print('ready',flush=True); time.sleep(60)");
        using var child = Process.Start(childStart) ?? throw new InvalidOperationException("Не запущен тестовый процесс.");
        try
        {
            Assert.Equal("ready", await child.StandardOutput.ReadLineAsync(timeout.Token));
            ulong identity = ProcessIdentity.Read(child.Id);
            Assert.NotEqual(0UL, identity);
            string name = HelperReportChannel.CreateName();
            using var server = HelperReportChannel.CreateServer(name);
            var connected = server.WaitForConnectionAsync(timeout.Token);
            var start = new ProcessStartInfo("sudo")
            {
                UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true
            };
            string dotnet = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Where(Path.IsPathFullyQualified).Select(dir => Path.Combine(dir, "dotnet"))
                .First(File.Exists);
            foreach (string arg in new[] { "-n", "env", $"PKEXEC_UID={GetUid()}",
                dotnet, typeof(HelperCli).Assembly.Location })
                start.ArgumentList.Add(arg);
            foreach (string arg in HelperCommandBuilder.BuildTrimArgs(child.Id, identity, name))
                start.ArgumentList.Add(arg);
            using var helper = Process.Start(start) ?? throw new InvalidOperationException("Не запущен помощник.");
            var errors = helper.StandardError.ReadToEndAsync(timeout.Token);
            var exited = helper.WaitForExitAsync(timeout.Token);
            if (await Task.WhenAny(connected, exited) == exited && !connected.IsCompleted)
                throw new InvalidOperationException("Помощник завершился до подключения: " + await errors);
            await connected;
            var report = await HelperReportChannel.ReadAsync(server, timeout.Token);
            await exited;
            Assert.True(report?.Success == true, report?.Message ?? await errors);
            Assert.Contains("MADV_PAGEOUT", report!.Message);
            Assert.Equal(0, helper.ExitCode);
        }
        finally { if (!child.HasExited) child.Kill(); }
    }
}
