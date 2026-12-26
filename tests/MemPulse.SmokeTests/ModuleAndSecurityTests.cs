using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Xml.Linq;
using MemPulse.Core;
using MemPulse.Core.Helper;
using MemPulse.Core.Platform;
using MemPulse.Helper;
using MemPulse.PulseModule;
using PCPulse.Contracts;
using Xunit;

namespace MemPulse.SmokeTests;

public sealed class ModuleAndSecurityTests
{
    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "MemPulse.sln")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        throw new DirectoryNotFoundException("Не найден корень репозитория MemPulse.");
    }

    [Theory]
    [InlineData(1200, 4, 760, 4)]
    [InlineData(760, 4, 760, 4)]
    [InlineData(759, 4, 760, 2)]
    [InlineData(360, 4, 760, 2)]
    [InlineData(359, 4, 760, 1)]
    [InlineData(300, 4, 760, 1)]
    [InlineData(760, 2, 760, 2)]
    [InlineData(759, 2, 760, 1)]
    public void OverviewLayout_UsesMeasuredContentWidth(double width, int columns, double threshold, int expected)
    {
        Assert.Equal(expected, MemPulse.PulseModule.UI.MemPulseRootView.ResponsiveColumnCount(width, columns, threshold));
    }

    [Theory]
    [InlineData(640, 1)]
    [InlineData(799, 1)]
    [InlineData(800, 2)]
    [InlineData(1024, 2)]
    [InlineData(1440, 2)]
    public void OverviewPairs_StackAtNarrowContentWidth(double width, int expected)
    {
        Assert.Equal(expected, MemPulse.PulseModule.UI.MemPulseRootView.OverviewColumnCount(width));
    }

    [Theory]
    [InlineData(0UL, 100UL, 0d)]
    [InlineData(30UL, 100UL, 30d)]
    [InlineData(100UL, 100UL, 100d)]
    public void Composition_UsesActualRatio(ulong used, ulong total, double expected)
    {
        Assert.Equal<double?>(expected, MemPulse.PulseModule.UI.MemPulseRootView.UsagePercent(used, total));
    }

    [Theory]
    [InlineData(0UL, 0UL)]
    [InlineData(1UL, 0UL)]
    [InlineData(101UL, 100UL)]
    public void Composition_RejectsMissingOrInconsistentDenominator(ulong used, ulong total)
    {
        Assert.Null(MemPulse.PulseModule.UI.MemPulseRootView.UsagePercent(used, total));
    }

    [Fact]
    public void ModuleManifest_IsValid_AndMatchesBuildVersionAndDescriptor()
    {
        string root = FindRepoRoot();
        string manifestPath = Path.Combine(root, "src", "MemPulse.PulseModule", "module.json");
        string propsPath = Path.Combine(root, "src", "Directory.Build.props");

        Assert.True(File.Exists(manifestPath), "module.json отсутствует");
        var propsVersion = XDocument.Load(propsPath).Descendants("Version").First().Value.Trim();

        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var obj = doc.RootElement;

        Assert.Equal("mempulse", obj.GetProperty("id").GetString());
        Assert.Equal("MemPulse", obj.GetProperty("name").GetString());
        Assert.False(string.IsNullOrWhiteSpace(obj.GetProperty("description").GetString()));
        Assert.Equal(propsVersion, obj.GetProperty("version").GetString());
        Assert.Equal(PulseContractVersion.Current, obj.GetProperty("contractVersion").GetString());
        Assert.Equal("MemPulse.PulseModule.dll", obj.GetProperty("entryAssembly").GetString());
        Assert.Equal("MemPulse.PulseModule.MemPulseModule", obj.GetProperty("entryType").GetString());

        var platforms = obj.GetProperty("platforms").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Contains("windows", platforms);
        Assert.Contains("linux", platforms);

        var helpers = obj.GetProperty("helperExecutable");
        Assert.Equal("MemPulse.Helper.exe", helpers.GetProperty("windows").GetString());
        Assert.Equal("MemPulse.Helper", helpers.GetProperty("linux").GetString());

        var module = new MemPulseModule();
        Assert.Equal("mempulse", module.Descriptor.Id);
        Assert.Equal(propsVersion, module.Descriptor.ModuleVersion.ToString(3));
        Assert.Equal(PulsePlatform.All, module.Descriptor.SupportedPlatforms);
        Assert.True(module.Descriptor.RequiresElevationForSomeActions);
    }

    [Fact]
    public void CoreAndModule_DoNotReferenceWpfWinFormsOrChildWindows()
    {
        var forbiddenAssemblies = new[]
        {
            "PresentationFramework",
            "PresentationCore",
            "WindowsBase",
            "System.Windows.Forms",
            "System.Drawing.Common"
        };

        var coreAsm = typeof(AppSettings).Assembly;
        var moduleAsm = typeof(MemPulseModule).Assembly;

        foreach (var asm in new[] { coreAsm, moduleAsm })
        {
            var refs = asm.GetReferencedAssemblies().Select(r => r.Name).ToArray();
            foreach (var forbidden in forbiddenAssemblies)
                Assert.DoesNotContain(forbidden, refs);
        }

        // Verify MemPulse.PulseModule.dll never instantiates or references Avalonia.Controls.Window
        using var stream = File.OpenRead(moduleAsm.Location);
        using var peReader = new PEReader(stream);
        var metadataReader = peReader.GetMetadataReader();
        foreach (var handle in metadataReader.TypeReferences)
        {
            var typeRef = metadataReader.GetTypeReference(handle);
            string ns = metadataReader.GetString(typeRef.Namespace);
            string name = metadataReader.GetString(typeRef.Name);
            Assert.False(
                ns == "Avalonia.Controls" && name == "Window",
                "Модуль MemPulse.PulseModule не имеет права создавать дочерние Window.");
        }
    }

    [Fact]
    public void PlatformServices_ProvideWorkingTelemetryAndPaths()
    {
        var monitor = PlatformServices.CreateMemoryMonitor();
        var mem = monitor.ReadMemory();
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            Assert.True(mem.Total > 0);
            Assert.True(mem.Available <= mem.Total);
        }

        Assert.True(Path.IsPathFullyQualified(SettingsStore.DefaultWindowsPath));
        Assert.EndsWith(Path.Combine("MemPulse", "settings.json"), SettingsStore.DefaultWindowsPath);
        Assert.True(Path.IsPathFullyQualified(SettingsStore.DefaultLinuxPath));
        Assert.EndsWith(Path.Combine("MemPulse", "linux-settings.json"), SettingsStore.DefaultLinuxPath);
    }

    private sealed class CountingMonitor : IMemoryMonitorService
    {
        public ulong Total { get; set; } = 100;
        public ulong Available { get; set; } = 80;
        public int MemoryReads { get; private set; }
        public int ProcessReads { get; private set; }
        public MemoryUsage ReadMemory()
        {
            MemoryReads++;
            return new(Total, Available, 0, 0, 0);
        }
        public IReadOnlyList<ProcessUsage> ReadProcesses()
        {
            ProcessReads++;
            return [];
        }
    }

    [Fact]
    public async Task OverviewPolling_UpdatesMemoryWithoutEnumeratingProcessesUntilViewOpens()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var context = new FakeHostContext(directory.FullName);
            var monitor = new CountingMonitor();
            await using var controller = new MemPulseController(context, monitor);
            await controller.InitializeAsync();
            var reads = monitor.ProcessReads;
            var requests = context.RefreshRequestedCount;
            Assert.Equal(1, monitor.MemoryReads);
            Assert.Equal(new[] { 20d }, controller.RamHistorySamples.Select(value => Math.Round(value)));
            await controller.PollAsync();
            Assert.Equal(requests, context.RefreshRequestedCount);
            monitor.Available = 55;
            await controller.PollAsync();
            Assert.Contains("45%", controller.BuildSummary().Headline);
            Assert.Equal(requests + 1, context.RefreshRequestedCount);
            Assert.Equal(reads, monitor.ProcessReads);
            Assert.Equal(3, monitor.MemoryReads);
            Assert.Equal(new[] { 20d, 20d, 45d }, controller.RamHistorySamples.Select(value => Math.Round(value)));

            controller.ActivateView();
            for (int i = 0; i < 100 && controller.RamHistorySamples.Count < 4; i++)
                await Task.Delay(10);
            Assert.Equal(reads + 1, monitor.ProcessReads);
            Assert.Equal(4, monitor.MemoryReads);
            Assert.Equal(new[] { 20d, 20d, 45d, 45d }, controller.RamHistorySamples.Select(value => Math.Round(value)));
            controller.DeactivateView();
            await controller.PollAsync();
            Assert.Equal(reads + 1, monitor.ProcessReads);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task HiddenRamHistory_IsBoundedAndSkipsMissingOrInconsistentSamples()
    {
        var directory = Directory.CreateTempSubdirectory("mempulse-hidden-history-");
        try
        {
            var monitor = new CountingMonitor();
            await using var controller = new MemPulseController(new FakeHostContext(directory.FullName), monitor);
            await controller.InitializeAsync();
            for (int i = 1; i <= 64; i++)
            {
                monitor.Available = (ulong)(100 - i);
                await controller.PollAsync();
            }
            Assert.Equal(65, monitor.MemoryReads);
            Assert.Equal(0, monitor.ProcessReads);
            var expected = Enumerable.Range(5, 60).Select(i => (double)i).ToArray();
            Assert.Equal(expected, controller.RamHistorySamples.Select(value => Math.Round(value)));

            monitor.Total = 0;
            monitor.Available = 0;
            await controller.PollAsync();
            monitor.Total = 100;
            monitor.Available = 101;
            await controller.PollAsync();
            Assert.Equal(67, monitor.MemoryReads);
            Assert.Equal(expected, controller.RamHistorySamples.Select(value => Math.Round(value)));

            // Реальный нулевой и стопроцентный замеры не отбрасываются.
            monitor.Available = 100;
            await controller.PollAsync();
            monitor.Available = 0;
            await controller.PollAsync();
            Assert.Equal(69, monitor.MemoryReads);
            Assert.Equal(0, monitor.ProcessReads);
            Assert.Equal(expected.Skip(2).Concat(new[] { 0d, 100d }),
                controller.RamHistorySamples.Select(value => Math.Round(value)));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task Settings_ConcurrentEditsPreserveUnrelatedFields()
    {
        var directory = Directory.CreateTempSubdirectory("mempulse-settings-");
        try
        {
            var context = new FakeHostContext(directory.FullName);
            await using var controller = new MemPulseController(context, new CountingMonitor());
            await controller.InitializeAsync();
            var store = (FakeSettingsStore)context.Settings;
            store.BlockNextSave = true;
            var first = controller.UpdateSettingsAsync(s => s.RefreshSeconds = 7);
            await store.SaveEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var second = controller.UpdateSettingsAsync(s => s.CloseToTray = true);
            var third = controller.ToggleProcessExclusionAsync("example.exe");
            store.ReleaseSave.TrySetResult();
            await Task.WhenAll(first, second, third);
            var saved = await store.LoadAsync<AppSettings>("settings");
            Assert.NotNull(saved);
            Assert.Equal(7, saved.RefreshSeconds);
            Assert.True(saved.CloseToTray);
            Assert.Contains("example", saved.ExcludedProcesses);
            Assert.False(saved.AutoClean);
        }
        finally { directory.Delete(true); }
    }

    private sealed class FailingMonitor : IMemoryMonitorService
    {
        public int Reads { get; private set; }
        public bool Available { get; set; }
        public MemoryUsage ReadMemory()
        {
            Reads++;
            if (!Available) throw new IOException("Telemetry unavailable");
            return new(100, 50, 0, 0, 0);
        }
        public IReadOnlyList<ProcessUsage> ReadProcesses() => [];
    }

    [Fact]
    public async Task Summary_DoesNotRetryFailingTelemetrySynchronously_AndRecovers()
    {
        var directory = Directory.CreateTempSubdirectory("mempulse-summary-");
        try
        {
            var monitor = new FailingMonitor();
            await using var controller = new MemPulseController(new FakeHostContext(directory.FullName), monitor);
            await controller.InitializeAsync();
            Assert.Contains("нет данных", controller.BuildSummary().Headline);
            Assert.Contains("нет данных", controller.BuildSummary().Headline);
            Assert.Equal(1, monitor.Reads);
            Assert.Empty(controller.RamHistorySamples);
            monitor.Available = true;
            await controller.PollAsync();
            Assert.Contains("50%", controller.BuildSummary().Headline);
            Assert.Equal(2, monitor.Reads);
            Assert.Equal(new[] { 50d }, controller.RamHistorySamples.Select(value => Math.Round(value)));
        }
        finally { directory.Delete(true); }
    }

    private sealed class BlockingProcessMonitor : IMemoryMonitorService
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ulong Available { get; set; } = 80;
        public MemoryUsage ReadMemory() => new(100, Available, 0, 0, 0);
        public IReadOnlyList<ProcessUsage> ReadProcesses()
        {
            Entered.TrySetResult();
            if (!Release.Task.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test monitor timed out.");
            return [];
        }
    }

    [Fact]
    public async Task Disposal_SuppressesSnapshotFromInFlightProcessRead()
    {
        var directory = Directory.CreateTempSubdirectory("mempulse-dispose-");
        try
        {
            var context = new FakeHostContext(directory.FullName);
            var monitor = new BlockingProcessMonitor();
            await using var controller = new MemPulseController(context, monitor);
            await controller.InitializeAsync();
            int refreshes = context.RefreshRequestedCount;
            monitor.Available = 50;
            var pending = controller.RefreshOnceAsync();
            await monitor.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await controller.DisposeAsync();
            monitor.Release.TrySetResult();
            await pending;
            Assert.Equal(80UL, controller.LatestMemory.Available);
            Assert.Equal(refreshes, context.RefreshRequestedCount);
            Assert.Equal(new[] { 20d }, controller.RamHistorySamples.Select(value => Math.Round(value)));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task PulseModule_Lifecycle_InitializeSummaryAndDisposeWork()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mempulse-modtest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var ctx = new FakeHostContext(tempDir);
            var module = new MemPulseModule();

            Assert.Throws<InvalidOperationException>(() => module.CreateView());
            Assert.Null(await module.GetSummaryAsync());

            await module.InitializeAsync(ctx);
            var summary = await module.GetSummaryAsync();
            Assert.NotNull(summary);
            Assert.Contains("ОЗУ:", summary.Headline);
            Assert.True(ctx.RefreshRequestedCount > 0);

            await module.DisposeAsync();
            await module.DisposeAsync();
            Assert.Null(await module.GetSummaryAsync());
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void HelperCli_ValidatesCommandsAndRejectsUnsafeMarkers()
    {
        var directory = Directory.CreateTempSubdirectory("mempulse-cli-");
        try
        {
            string id = Guid.NewGuid().ToString("N");
            string marker = Path.Combine(directory.FullName, $"mempulse-auto-{id}.marker");
            string pipe = HelperReportChannel.CreateName();
            var args = HelperCommandBuilder.BuildAutoCleanArgs(85, 15, 123, 4567,
                directory.FullName, marker, ["example"], pipe).ToArray();
            var parsed = HelperCli.Parse(args);
            Assert.Equal(HelperCommandMode.AutoClean, parsed.Mode);
            Assert.Equal(85, parsed.Threshold);
            Assert.Equal(["example"], parsed.Targets);
            Assert.Equal(HelperCommandMode.TrimProcess,
                HelperCli.Parse(HelperCommandBuilder.BuildTrimArgs(123, 4567, pipe).ToArray()).Mode);
            Assert.Throws<ArgumentException>(() => HelperCli.Parse([.. args, "--pipe", pipe]));
            Assert.Throws<ArgumentException>(() => HelperCli.Parse(["--trim-process", "123", "--pipe", pipe]));
            Assert.Throws<ArgumentException>(() => HelperCli.Parse(["--clean-cache", "--pipe", pipe]));
            Assert.Throws<ArgumentException>(() => HelperCli.Parse(
                HelperCommandBuilder.BuildAutoCleanArgs(69, 15, 123, 4567,
                    directory.FullName, marker, ["example"], pipe).ToArray()));
            Assert.ThrowsAny<Exception>(() => HelperCli.Parse(
                HelperCommandBuilder.BuildAutoCleanArgs(85, 15, 123, 4567,
                    directory.FullName, Path.Combine(directory.FullName, "..", $"mempulse-auto-{id}.marker"),
                    ["example"], pipe).ToArray()));
            Assert.Throws<UnauthorizedAccessException>(() => HelperCli.Parse(
                HelperCommandBuilder.BuildAutoCleanArgs(85, 15, 123, 4567,
                    directory.FullName, Path.Combine(directory.FullName, "evil.sh"), ["example"], pipe).ToArray()));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void HelperPathGuard_RejectsSymlinkSubdirectoryWhenSupported()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mempulse-sym-" + Guid.NewGuid().ToString("N"));
        string targetDir = Path.Combine(Path.GetTempPath(), "mempulse-sym-target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(targetDir);
        string linkDir = Path.Combine(tempDir, "linked");

        try
        {
            try
            {
                Directory.CreateSymbolicLink(linkDir, targetDir);
            }
            catch (IOException)
            {
                // On unprivileged Windows without Developer Mode, CreateSymbolicLink may throw PrivilegeNotHeld;
                // junction/reparse check on the attribute logic still applies cleanly elsewhere.
                return;
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }

            string reportPath = Path.Combine(linkDir, $"mempulse-auto-{Guid.NewGuid():N}.marker");
            Assert.Throws<UnauthorizedAccessException>(() =>
                HelperPathGuard.ResolveSafeMarkerPath(tempDir, reportPath));
        }
        finally
        {
            if (Directory.Exists(linkDir)) Directory.Delete(linkDir);
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            if (Directory.Exists(targetDir)) Directory.Delete(targetDir, true);
        }
    }

    private sealed class FakeHostContext(string dataDir) : IPulseHostContext
    {
        public string ModuleId => "mempulse";
        public string ModuleDataDirectory => dataDir;
        public string ModuleInstallDirectory => dataDir;
        public Version HostVersion => new(1, 0, 0);
        public string ContractVersion => PulseContractVersion.Current;
        public IPulseDialogService Dialogs { get; } = new FakeDialogService();
        public IPulseElevationService Elevation { get; } = new FakeElevationService();
        public IPulseLogger Logger { get; } = new FakeLogger();
        public IPulseSettingsStore Settings { get; } = new FakeSettingsStore();
        public int RefreshRequestedCount { get; private set; }
        public void RequestSummaryRefresh() => RefreshRequestedCount++;
    }

    private sealed class FakeDialogService : IPulseDialogService
    {
        public Task ShowInfoAsync(string title, string message, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ShowErrorAsync(string title, string message, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> ConfirmAsync(string title, string message, string confirmText = "Продолжить", string cancelText = "Отмена", bool isDestructive = false, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class FakeElevationService : IPulseElevationService
    {
        public bool IsElevated => false;
        public Task<int> RunElevatedHelperAsync(IReadOnlyList<string> args, CancellationToken cancellationToken = default) => Task.FromResult(0);
    }

    private sealed class FakeLogger : IPulseLogger
    {
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? exception = null) { }
    }

    private sealed class FakeSettingsStore : IPulseSettingsStore
    {
        private readonly Dictionary<string, object> _store = new();
        public bool BlockNextSave { get; set; }
        public TaskCompletionSource SaveEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseSave { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<T?> LoadAsync<T>(string key, CancellationToken cancellationToken = default) where T : class =>
            Task.FromResult(_store.TryGetValue(key, out var val) ? val as T : null);
        public async Task SaveAsync<T>(string key, T value, CancellationToken cancellationToken = default) where T : class
        {
            if (BlockNextSave)
            {
                BlockNextSave = false;
                SaveEntered.TrySetResult();
                await ReleaseSave.Task.WaitAsync(cancellationToken);
            }
            _store[key] = value;
        }
        public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
        {
            _store.Remove(key);
            return Task.CompletedTask;
        }
    }
}
