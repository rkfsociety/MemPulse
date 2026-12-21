using MemPulse.Core;
using MemPulse.Core.Helper;
using MemPulse.Core.Platform;
using MemPulse.Core.Platform.Linux;
using MemPulse.Helper;
using MemPulse.PulseModule;
using PCPulse.Contracts;
using Xunit;

namespace MemPulse.SmokeTests;

public sealed class CleanupSessionTests
{
    [Fact]
    public async Task Channel_RoundTripsReportsAndConfigurationWithoutElevation()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string name = HelperReportChannel.CreateName();
        using var server = HelperReportChannel.CreateServer(name);
        var waiting = server.WaitForConnectionAsync(timeout.Token);
        using var client = await HelperReportChannel.ConnectAsync(name, timeout.Token);
        await waiting;
        var config = new AutoCleanupConfiguration(90, 15, ["example"]);
        var reading = HelperReportChannel.ReadConfigurationAsync(client, timeout.Token);
        await HelperReportChannel.SendConfigurationAsync(server, config, timeout.Token);
        var received = await reading;
        Assert.Equal(config.Targets, received!.Targets);
        var report = new HelperReport(true, "READY", [], DateTimeOffset.UtcNow);
        await HelperReportChannel.SendAsync(client, report, timeout.Token);
        var receivedReport = await HelperReportChannel.ReadAsync(server, timeout.Token);
        Assert.Equal(report.Message, receivedReport!.Message);
        Assert.True(receivedReport.Success);
        Assert.False(new AutoCleanupConfiguration(69, 15, ["example"]).IsValid);
        Assert.False(new AutoCleanupConfiguration(90, 15, [""]).IsValid);
    }

    [Fact]
    public void IdlePolicy_RequiresLargeStableTargetsAndBoundsNames()
    {
        long minimum = AutoCleanupPolicy.MinimumTargetWorkingBytes;
        Assert.False(AutoCleanupPolicy.IsIdleTarget(minimum - 1, TimeSpan.Zero, TimeSpan.Zero));
        Assert.False(AutoCleanupPolicy.IsIdleTarget(minimum, TimeSpan.Zero, TimeSpan.FromSeconds(1)));
        Assert.False(AutoCleanupPolicy.IsIdleTarget(minimum, TimeSpan.FromSeconds(1), TimeSpan.Zero));
        Assert.True(AutoCleanupPolicy.IsIdleTarget(minimum, TimeSpan.Zero, TimeSpan.FromMilliseconds(50)));
        Assert.Equal(["code"], AutoCleanupPolicy.NormalizeTargets(["code", "CODE.exe", "", "bad\nname"]));
        Assert.Equal(32, AutoCleanupPolicy.NormalizeTargets(Enumerable.Range(0, 40).Select(i => "app" + i)).Count);
    }

    [Fact]
    public void LinuxTrustedHelper_RejectsUserWritableInstallations()
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("mempulse-trust-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "MemPulse.Helper"), "test");
            Assert.False(LinuxTrustedHelper.IsTrusted(directory.FullName));
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("_NET_ACTIVE_WINDOW(WINDOW): window id # 0x1234", true, "0x1234")]
    [InlineData("_NET_ACTIVE_WINDOW(WINDOW): window id # 0x0", true, "0x0")]
    [InlineData("unavailable", false, "")]
    [InlineData("_NET_ACTIVE_WINDOW(WINDOW): 0x1234; command", false, "")]
    public void X11ActiveWindow_ParsesOnlyWindowIds(string text, bool valid, string expected)
    {
        Assert.Equal(valid, LinuxFullscreenDetector.TryParseActiveWindow(text, out string window));
        Assert.Equal(expected, window);
    }

    [Fact]
    public async Task HistoryClear_UpdatesMemoryAndStore()
    {
        var directory = Directory.CreateTempSubdirectory();
        var context = new TestContext(directory.FullName);
        await context.Settings.SaveAsync("history", new CleanupHistoryState
        {
            Entries = [new(DateTimeOffset.UtcNow, "test", 100, 50, true, "ok")]
        });
        await using var controller = new MemPulseController(context, new TestMonitor());
        await controller.InitializeAsync();
        Assert.Single(controller.HistoryEntries);
        await controller.ClearHistoryAsync();
        Assert.Empty(controller.HistoryEntries);
        Assert.Empty((await context.Settings.LoadAsync<CleanupHistoryState>("history"))!.Entries);
        directory.Delete(true);
    }

    [Fact]
    public async Task SavedAutoSession_RestartsAndUpdatesWithoutAnotherElevation()
    {
        var directory = Directory.CreateTempSubdirectory();
        var elevation = new TestElevation();
        var context = new TestContext(directory.FullName, elevation);
        await context.Settings.SaveAsync("settings", new AppSettings
        {
            AutoClean = true, AutoCleanProcesses = ["example"], SkipAutoCleanInFullscreen = false
        });
        try
        {
            await using var controller = new MemPulseController(context, new TestMonitor(), trustedLinuxHelper: _ => true);
            await controller.InitializeAsync();
            await elevation.FirstConfig.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var changed = controller.Settings.Copy();
            changed.AutoCleanThreshold = 95;
            await controller.SaveSettingsAsync(changed);
            await elevation.UpdatedConfig.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, elevation.Starts);
            changed.AutoClean = false;
            await controller.SaveSettingsAsync(changed);
            await elevation.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Empty(Directory.GetFiles(Path.Combine(directory.FullName, "tmp"), "*.marker"));
        }
        finally { directory.Delete(true); }
    }

    private sealed class TestMonitor : IMemoryMonitorService
    {
        public MemoryUsage ReadMemory() => new(100, 80, 0, 0, 0);
        public IReadOnlyList<ProcessUsage> ReadProcesses() => [];
    }

    private sealed class TestElevation : IPulseElevationService
    {
        public bool IsElevated => false;
        public int Starts;
        public TaskCompletionSource FirstConfig { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource UpdatedConfig { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<int> RunElevatedHelperAsync(IReadOnlyList<string> args, CancellationToken token = default)
        {
            Interlocked.Increment(ref Starts);
            try
            {
                var command = HelperCli.Parse(args.ToArray());
                using var pipe = await HelperReportChannel.ConnectAsync(command.PipeName, token);
                await HelperReportChannel.SendAsync(pipe, new(true, "READY", [], DateTimeOffset.UtcNow), token);
                var first = await HelperReportChannel.ReadConfigurationAsync(pipe, token);
                Assert.Equal(90, first!.Threshold);
                FirstConfig.TrySetResult();
                var updated = await HelperReportChannel.ReadConfigurationAsync(pipe, token);
                Assert.Equal(95, updated!.Threshold);
                UpdatedConfig.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
                return 0;
            }
            finally { Stopped.TrySetResult(); }
        }
    }

    private sealed class TestContext(string directory, IPulseElevationService? elevation = null) : IPulseHostContext
    {
        public string ModuleId => "mempulse";
        public string ModuleDataDirectory => directory;
        public string ModuleInstallDirectory => directory;
        public Version HostVersion => new(1, 0);
        public string ContractVersion => PulseContractVersion.Current;
        public IPulseElevationService Elevation { get; } = elevation ?? new TestElevation();
        public IPulseSettingsStore Settings { get; } = new TestStore();
        public IPulseDialogService Dialogs => throw new NotSupportedException();
        public IPulseLogger Logger { get; } = new TestLogger();
        public void RequestSummaryRefresh() { }
    }

    private sealed class TestStore : IPulseSettingsStore
    {
        private readonly Dictionary<string, object> _values = [];
        public Task<T?> LoadAsync<T>(string key, CancellationToken token = default) where T : class =>
            Task.FromResult(_values.GetValueOrDefault(key) as T);
        public Task SaveAsync<T>(string key, T value, CancellationToken token = default) where T : class
        { _values[key] = value; return Task.CompletedTask; }
        public Task DeleteAsync(string key, CancellationToken token = default)
        { _values.Remove(key); return Task.CompletedTask; }
    }

    private sealed class TestLogger : IPulseLogger
    {
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? exception = null) { }
    }
}
