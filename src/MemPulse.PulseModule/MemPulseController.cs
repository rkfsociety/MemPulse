using Avalonia;
using Avalonia.Threading;
using MemPulse.Core;
using MemPulse.Core.Helper;
using MemPulse.Core.Platform;
using PCPulse.Contracts;

namespace MemPulse.PulseModule;

public sealed class CleanupHistoryState
{
    public List<CleanupHistoryEntry> Entries { get; set; } = [];
}

internal sealed class MemPulseController : IAsyncDisposable
{
    private const int HistoryCapacity = 60;
    private readonly IPulseHostContext _context;
    private readonly IStandaloneHostBridge? _standaloneBridge;
    private readonly IMemoryMonitorService _monitor;
    private readonly IFullscreenDetector _fullscreenDetector;
    private readonly IProcessIconProvider _iconProvider;
    private readonly Func<string, bool>? _trustedLinuxHelper;
    private readonly Queue<double> _ramSamples = new();
    private readonly CleanupHistoryLog _historyLog = new(12);
    private readonly SemaphoreSlim _cleanGate = new(1, 1);
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly CancellationToken _lifetimeToken;

    private DispatcherTimer? _timer;
    private AppSettings _settings = new();
    private MemoryUsage _latestMemory = new(0, 0, 0, 0, 0);
    private IReadOnlyList<ProcessGroupUsage> _latestGroups = [];
    private sealed class AutoSession(string marker)
    {
        private readonly object _gate = new();
        private bool _disposed;
        public string Marker { get; } = marker;
        public CancellationTokenSource Cancellation { get; } = new();
        public SemaphoreSlim SendGate { get; } = new(1, 1);
        public System.IO.Pipes.NamedPipeServerStream? Pipe { get; set; }
        public void Cancel() { lock (_gate) { if (!_disposed) Cancellation.Cancel(); } }
        public void Dispose() { lock (_gate) { _disposed = true; Cancellation.Dispose(); } }
    }
    private volatile AutoSession? _autoSession;
    private DateTime _lastHeartbeatUtc = DateTime.MinValue;
    private readonly SemaphoreSlim _historyGate = new(1, 1);
    private readonly SemaphoreSlim _settingsGate = new(1, 1);
    private bool _isCleaning;
    private volatile bool _disposed;
    private volatile bool _viewCreated;
    private volatile int _processViewMode = 1;
    private DateTime _lastProcessSampleUtc = DateTime.MinValue;
    private readonly object _samplesGate = new();

    public MemPulseController(
        IPulseHostContext context,
        IMemoryMonitorService? monitor = null,
        IFullscreenDetector? fullscreenDetector = null,
        IProcessIconProvider? iconProvider = null,
        Func<string, bool>? trustedLinuxHelper = null)
    {
        _context = context;
        _lifetimeToken = _disposeCts.Token;
        _standaloneBridge = context as IStandaloneHostBridge;
        _monitor = monitor ?? PlatformServices.CreateMemoryMonitor();
        _fullscreenDetector = fullscreenDetector ?? PlatformServices.CreateFullscreenDetector();
        _iconProvider = iconProvider ?? PlatformServices.CreateProcessIconProvider();
        _trustedLinuxHelper = trustedLinuxHelper;
    }

    public IPulseHostContext Context => _context;
    public IStandaloneHostBridge? StandaloneBridge => _standaloneBridge;
    public AppSettings Settings => _settings;
    public MemoryUsage LatestMemory => _latestMemory;
    public IReadOnlyList<ProcessGroupUsage> LatestGroups => _latestGroups;
    public IReadOnlyList<CleanupHistoryEntry> HistoryEntries => _historyLog.Entries;
    public IReadOnlyList<double> RamHistorySamples { get { lock (_samplesGate) return _ramSamples.ToArray(); } }
    public bool IsCleaning => _isCleaning;
    public string StatusBannerText { get; private set; } = "Мониторинг активен";

    public event Action? StateChanged;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_context.ModuleDataDirectory);
        Directory.CreateDirectory(GetTempDirectory());

        var loadedSettings = await _context.Settings
            .LoadAsync<AppSettings>("settings", cancellationToken)
            .ConfigureAwait(false);
        _settings = AppSettings.Normalize(loadedSettings);

        var loadedHistory = await _context.Settings
            .LoadAsync<CleanupHistoryState>("history", cancellationToken)
            .ConfigureAwait(false);
        if (loadedHistory?.Entries is { Count: > 0 } entries)
        {
            foreach (var entry in entries.Take(12).Reverse())
                _historyLog.Record(entry);
        }

        await PollAsync(cancellationToken).ConfigureAwait(false);
        StartAutoMonitor();

        if (Application.Current is not null)
            Dispatcher.UIThread.Post(StartPollingIfUiAvailable);

        if (_standaloneBridge?.SupportsWindowsStartup == true)
            _standaloneBridge.ApplyStartupSetting(_settings.StartWithWindows);

        _context.Logger.Info($"MemPulse инициализирован (платформа: {PulseContractVersion.GetCurrentPlatform()}, elevated={_context.Elevation.IsElevated}).");
    }

    public void ActivateView()
    {
        if (_disposed || _viewCreated) return;
        _viewCreated = true;
        StartPollingIfUiAvailable();
        _ = RefreshOnActivationAsync();
    }

    private async Task RefreshOnActivationAsync()
    {
        try { await RefreshOnceAsync(_lifetimeToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception) { /* Ошибка уже записана RefreshAsync. */ }
    }

    public void DeactivateView() => _viewCreated = false;

    // 0 hides process data, 1 shows the overview, 2 shows process details.
    public void SetProcessViewMode(int mode)
    {
        _processViewMode = Math.Clamp(mode, 0, 2);
        _lastProcessSampleUtc = DateTime.MinValue;
        if (_viewCreated && mode != 0) _ = PollAsync(_lifetimeToken);
    }

    private void StartPollingIfUiAvailable()
    {
        if (_disposed || _timer is not null || Application.Current is null)
            return;

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(_settings.RefreshSeconds)
        };
        _timer.Tick += OnTimerTick;
        _timer.Start();
    }

    public PulseStatusSummary BuildSummary()
    {
        // Хост получает последний снимок без повторного синхронного запроса ОС.
        var mem = _latestMemory;

        string headline = mem.Total > 0
            ? $"ОЗУ: {mem.UsedPercent:F0}% ({Format.Bytes(mem.Used)} / {Format.Bytes(mem.Total)})"
            : "ОЗУ: нет данных";

        string availablePart = mem.Total > 0
            ? $"Доступно {Format.Bytes(mem.Available)}"
            : "Ожидание первого замера";

        string details = _historyLog.Latest is { } latest
            ? $"{availablePart} · посл. очистка {latest.Timestamp.LocalDateTime:HH:mm} ({latest.FreedText})"
            : availablePart;

        var severity = mem.UsedPercent switch
        {
            >= 88 => PulseStatusSeverity.Attention,
            >= 72 => PulseStatusSeverity.Warning,
            _ => PulseStatusSeverity.Normal
        };

        return new PulseStatusSummary(headline, details, severity);
    }

    public Task RefreshOnceAsync(CancellationToken cancellationToken = default) =>
        RefreshAsync(summaryOnly: false, cancellationToken, forceProcesses: true);

    internal Task PollAsync(CancellationToken cancellationToken = default) =>
        RefreshAsync(summaryOnly: !_viewCreated, cancellationToken);

    // Один фактический замер RAM — одна точка истории, независимо от
    // выбранной вкладки. Не читаем ОС повторно и не выдумываем нулевые значения.
    private void AppendMemorySample(MemoryUsage usage, CancellationToken cancellationToken)
    {
        if (usage.Total == 0 || usage.Available > usage.Total) return;
        lock (_samplesGate)
        {
            if (_disposed || cancellationToken.IsCancellationRequested) return;
            if (_ramSamples.Count >= HistoryCapacity) _ramSamples.Dequeue();
            _ramSamples.Enqueue(usage.UsedPercent);
        }
    }

    private async Task RefreshAsync(bool summaryOnly, CancellationToken cancellationToken, bool forceProcesses = false)
    {
        if (_disposed)
            return;

        try
        {
            if (!await _refreshGate.WaitAsync(forceProcesses ? Timeout.Infinite : 0, cancellationToken).ConfigureAwait(false))
                return;
        }
        catch (OperationCanceledException) { return; }

        try
        {
            if (_disposed) return;
            if (summaryOnly)
            {
                var memory = await Task.Run(_monitor.ReadMemory, cancellationToken).ConfigureAwait(false);
                if (!_disposed && !cancellationToken.IsCancellationRequested)
                {
                    bool changed = SummaryChanged(_latestMemory, memory);
                    _latestMemory = memory;
                    AppendMemorySample(memory, cancellationToken);
                    UpdateAutoHeartbeat(memory);
                    if (changed)
                    {
                        _standaloneBridge?.OnSnapshotUpdated(memory, _settings, _isCleaning);
                        _context.RequestSummaryRefresh();
                    }
                }
                return;
            }

            int mode = forceProcesses ? Math.Max(1, _processViewMode) : _processViewMode;
            bool readProcesses = mode != 0 && (forceProcesses || _lastProcessSampleUtc == DateTime.MinValue ||
                DateTime.UtcNow - _lastProcessSampleUtc >= TimeSpan.FromSeconds(mode == 2 ? _settings.RefreshSeconds : 10));
            var (usage, groups) = await Task.Run(() =>
            {
                var mem = _monitor.ReadMemory();
                if (!readProcesses) return (mem, _latestGroups);
                var procs = _monitor.ReadProcesses();
                var decorated = _iconProvider.Decorate(procs);
                var grouped = ProcessGrouping.Build(decorated);
                return (mem, grouped);
            }, cancellationToken).ConfigureAwait(false);

            if (_disposed || cancellationToken.IsCancellationRequested) return;
            bool summaryChanged = SummaryChanged(_latestMemory, usage);
            _latestMemory = usage;
            _latestGroups = groups;
            if (readProcesses) _lastProcessSampleUtc = DateTime.UtcNow;

            AppendMemorySample(usage, cancellationToken);

            if (summaryChanged)
            {
                _standaloneBridge?.OnSnapshotUpdated(usage, _settings, _isCleaning);
                _context.RequestSummaryRefresh();
            }
            if (forceProcesses) StatusBannerText = $"Список процессов обновлён в {DateTime.Now:HH:mm:ss}.";
            NotifyStateChanged();

            UpdateAutoHeartbeat(usage);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _context.Logger.Error("Ошибка обновления телеметрии памяти.", ex);
            if (forceProcesses) throw;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private static bool SummaryChanged(MemoryUsage previous, MemoryUsage current)
    {
        static int Severity(double percent) => percent >= 88 ? 2 : percent >= 72 ? 1 : 0;
        if (previous == current) return false;
        return (previous.Total == 0) != (current.Total == 0) ||
            Severity(previous.UsedPercent) != Severity(current.UsedPercent) ||
            previous.UsedPercent.ToString("F0") != current.UsedPercent.ToString("F0") ||
            Format.Bytes(previous.Used) != Format.Bytes(current.Used) ||
            Format.Bytes(previous.Available) != Format.Bytes(current.Available) ||
            Format.Bytes(previous.Total) != Format.Bytes(current.Total);
    }

    public Task SaveSettingsAsync(AppSettings updated, CancellationToken cancellationToken = default) =>
        PersistSettingsAsync(() => updated.Copy(), cancellationToken);

    // Копируем актуальные настройки только после получения очереди сохранения.
    // Два одновременных изменения разных полей не должны перезаписывать друг друга.
    public Task UpdateSettingsAsync(Action<AppSettings> mutate, CancellationToken cancellationToken = default) =>
        PersistSettingsAsync(() =>
        {
            var next = _settings.Copy();
            mutate(next);
            return next;
        }, cancellationToken);

    private async Task PersistSettingsAsync(Func<AppSettings> create, CancellationToken cancellationToken)
    {
        await _settingsGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var normalized = AppSettings.Normalize(create());
            var previous = _settings;
            await _context.Settings.SaveAsync("settings", normalized, cancellationToken).ConfigureAwait(false);
            _settings = normalized;

            if (_timer is { } timer)
                Dispatcher.UIThread.Post(() => timer.Interval = TimeSpan.FromSeconds(normalized.RefreshSeconds));

            if (_standaloneBridge is not null)
            {
                if (_standaloneBridge.SupportsWindowsStartup && previous.StartWithWindows != normalized.StartWithWindows)
                    _standaloneBridge.ApplyStartupSetting(normalized.StartWithWindows);
                _standaloneBridge.OnSettingsChanged(normalized);
            }

            if (previous.AutoClean != normalized.AutoClean)
            {
                StopAutoMonitor();
                StartAutoMonitor();
            }
            else if (normalized.AutoClean && (previous.AutoCleanThreshold != normalized.AutoCleanThreshold ||
                previous.AutoCleanCooldownMinutes != normalized.AutoCleanCooldownMinutes ||
                previous.SkipAutoCleanInFullscreen != normalized.SkipAutoCleanInFullscreen ||
                !previous.AutoCleanProcesses.SequenceEqual(normalized.AutoCleanProcesses, StringComparer.OrdinalIgnoreCase) ||
                !previous.ExcludedProcesses.SequenceEqual(normalized.ExcludedProcesses, StringComparer.OrdinalIgnoreCase)))
            {
                var targets = GetAutoTargets();
                if (targets.Length == 0) StopAutoMonitor();
                else if (_autoSession is null) StartAutoMonitor();
                else await PublishAutoConfigurationAsync(_autoSession, cancellationToken).ConfigureAwait(false);
                _lastHeartbeatUtc = DateTime.MinValue;
                UpdateAutoHeartbeat(_latestMemory);
            }

            _context.RequestSummaryRefresh();
            NotifyStateChanged();
        }
        finally { _settingsGate.Release(); }
    }

    public async Task ToggleProcessExclusionAsync(string processName, CancellationToken cancellationToken = default)
    {
        string normalized = ProcessExclusion.NormalizeName(processName);
        if (string.IsNullOrEmpty(normalized))
            return;

        bool existed = false;
        await UpdateSettingsAsync(copy =>
        {
            existed = copy.ExcludedProcesses.Any(x =>
                string.Equals(ProcessExclusion.NormalizeName(x), normalized, StringComparison.OrdinalIgnoreCase));
            if (existed)
                copy.ExcludedProcesses.RemoveAll(x =>
                    string.Equals(ProcessExclusion.NormalizeName(x), normalized, StringComparison.OrdinalIgnoreCase));
            else
                copy.ExcludedProcesses.Add(normalized);
        }, cancellationToken).ConfigureAwait(false);
        StatusBannerText = existed
            ? $"Процесс «{normalized}» удалён из белого списка."
            : $"Процесс «{normalized}» добавлен в белый список очистки.";
        NotifyStateChanged();
    }

    public async Task TrimProcessAsync(ProcessUsage process, CancellationToken cancellationToken = default)
    {
        if (_disposed)
            return;

        if (!await _cleanGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            await _context.Dialogs.ShowInfoAsync("Операция уже выполняется", "Подождите завершения текущей операции очистки.", cancellationToken).ConfigureAwait(false);
            return;
        }

        _isCleaning = true;
        StatusBannerText = $"Сжатие памяти PID {process.Pid} ({process.Name})...";
        NotifyStateChanged();

        try
        {
            ulong beforeUsed = _monitor.ReadMemory().Used;
            if (!HasTrustedLinuxHelper()) throw new UnauthorizedAccessException(TrustedHelperMessage);
            ulong identity = ProcessIdentity.Read(process.Pid);
            if (identity == 0) throw new InvalidOperationException("Процесс уже завершился.");
            string pipeName = HelperReportChannel.CreateName();
            var args = HelperCommandBuilder.BuildTrimArgs(process.Pid, identity, pipeName);
            using var server = HelperReportChannel.CreateServer(pipeName);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var read = ReadSingleReportAsync(server, linked.Token);
            int exitCode;
            HelperReport? report;
            try
            {
                exitCode = await _context.Elevation.RunElevatedHelperAsync(args, cancellationToken).ConfigureAwait(false);
                if (exitCode == 0 || server.IsConnected)
                    report = await read.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
                else
                    report = null;
            }
            finally { linked.Cancel(); }

            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            ulong afterUsed = _monitor.ReadMemory().Used;

            bool success = exitCode == 0 && report?.Success == true;
            string msg = report?.Message ?? (success ? $"Память PID {process.Pid} оптимизирована" : $"Код возврата helper: {exitCode}");

            var entry = new CleanupHistoryEntry(
                DateTimeOffset.UtcNow,
                $"Процесс {process.Name}",
                beforeUsed,
                afterUsed,
                success,
                msg);
            await RecordHistoryAsync(entry, cancellationToken).ConfigureAwait(false);

            StatusBannerText = msg;
            if (!success)
                await _context.Dialogs.ShowErrorAsync("Не удалось сжать память процесса", msg, cancellationToken).ConfigureAwait(false);

            await RefreshOnceAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            StatusBannerText = $"Ошибка: {ex.Message}";
            _context.Logger.Error($"Ошибка trim процесса PID {process.Pid}.", ex);
            await _context.Dialogs.ShowErrorAsync("Ошибка оптимизации процесса", ex.Message, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _isCleaning = false;
            _cleanGate.Release();
            NotifyStateChanged();
        }
    }

    public async Task ResetSettingsAsync(CancellationToken cancellationToken = default)
    {
        bool confirm = await _context.Dialogs.ConfirmAsync(
            "Сбросить настройки?",
            "Все параметры MemPulse и белый список процессов вернутся к значениям по умолчанию.",
            "Сбросить",
            "Отмена",
            isDestructive: true,
            cancellationToken).ConfigureAwait(false);

        if (!confirm)
            return;

        await SaveSettingsAsync(new AppSettings(), cancellationToken).ConfigureAwait(false);
        StatusBannerText = "Настройки сброшены к значениям по умолчанию.";
        NotifyStateChanged();
    }

    public async Task ClearHistoryAsync(CancellationToken cancellationToken = default)
    {
        await _historyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _context.Settings.SaveAsync("history", new CleanupHistoryState(), cancellationToken).ConfigureAwait(false);
            _historyLog.Clear();
        }
        finally { _historyGate.Release(); }
        StatusBannerText = "История очисток очищена.";
        _context.RequestSummaryRefresh();
        NotifyStateChanged();
    }

    private async Task RecordHistoryAsync(CleanupHistoryEntry entry, CancellationToken cancellationToken)
    {
        await _historyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _historyLog.Record(entry);
            var state = new CleanupHistoryState { Entries = [.. _historyLog.Entries] };
            await _context.Settings.SaveAsync("history", state, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _context.Logger.Warn($"Не удалось сохранить историю очисток: {ex.Message}");
        }
        finally { _historyGate.Release(); }
    }

    private static async Task<HelperReport?> ReadSingleReportAsync(
        System.IO.Pipes.NamedPipeServerStream server, CancellationToken token)
    {
        await server.WaitForConnectionAsync(token).ConfigureAwait(false);
        return await HelperReportChannel.ReadAsync(server, token).ConfigureAwait(false);
    }

    private string[] GetAutoTargets() => _settings.AutoCleanProcesses
        .Where(name => !ProcessExclusion.IsExcluded(name, _settings.ExcludedProcesses)).ToArray();

    private const string TrustedHelperMessage =
        "Для повышения прав Linux установите помощник в защищённый каталог, принадлежащий root. См. README.";

    private bool HasTrustedLinuxHelper() => !OperatingSystem.IsLinux() ||
        (_trustedLinuxHelper?.Invoke(_context.ModuleInstallDirectory) ?? LinuxTrustedHelper.IsTrusted(_context.ModuleInstallDirectory));

    private void StartAutoMonitor()
    {
        if (_disposed || !_settings.AutoClean || _autoSession is not null ||
            !(OperatingSystem.IsWindows() || OperatingSystem.IsLinux())) return;
        var targets = GetAutoTargets();
        if (targets.Length == 0)
        {
            StatusBannerText = "Для автоочистки выберите процессы в настройках.";
            return;
        }
        if (!HasTrustedLinuxHelper())
        {
            StatusBannerText = TrustedHelperMessage;
            _context.Logger.Warn(TrustedHelperMessage);
            return;
        }
        ulong identity = ProcessIdentity.Read(Environment.ProcessId);
        if (identity == 0) return;
        string dir = GetTempDirectory();
        string id = Guid.NewGuid().ToString("N");
        string marker = Path.Combine(dir, $"mempulse-auto-{id}.marker");
        try
        {
            Directory.CreateDirectory(dir);
            // Start paused until the first foreground check has completed.
            File.WriteAllText(marker + ".pause", "");
            File.WriteAllText(marker, "1");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CleanupTempFile(marker);
            CleanupTempFile(marker + ".pause");
            StatusBannerText = "Не удалось создать состояние автоочистки.";
            _context.Logger.Error(StatusBannerText, ex);
            return;
        }
        var session = new AutoSession(marker);
        _autoSession = session;
        _lastHeartbeatUtc = DateTime.MinValue;
        UpdateAutoHeartbeat(_latestMemory);
        _ = Task.Run(() => RunAutoMonitorAsync(session, identity, targets));
    }

    private async Task RunAutoMonitorAsync(AutoSession session, ulong identity, string[] targets)
    {
        var token = session.Cancellation.Token;
        try
        {
            string name = HelperReportChannel.CreateName();
            using var server = HelperReportChannel.CreateServer(name);
            var args = HelperCommandBuilder.BuildAutoCleanArgs(_settings.AutoCleanThreshold,
                _settings.AutoCleanCooldownMinutes, Environment.ProcessId, identity,
                _context.ModuleDataDirectory, session.Marker, targets, name);
            var connection = server.WaitForConnectionAsync(token);
            var process = _context.Elevation.RunElevatedHelperAsync(args, token);
            if (await Task.WhenAny(connection, process).ConfigureAwait(false) == process && !connection.IsCompleted)
            {
                int code = await process.ConfigureAwait(false);
                _context.Logger.Warn($"Помощник автоочистки не запущен, код {code}.");
                return;
            }
            await connection.ConfigureAwait(false);
            session.Pipe = server;
            await PublishAutoConfigurationAsync(session, token).ConfigureAwait(false);
            while (await HelperReportChannel.ReadAsync(server, token).ConfigureAwait(false) is { } report)
            {
                if (report.Message == "READY")
                {
                    _context.Logger.Info("Помощник автоочистки готов.");
                    continue;
                }
                if (report.UsedBeforeBytes is { } before && report.UsedAfterBytes is { } after)
                {
                    await RecordHistoryAsync(new CleanupHistoryEntry(report.TimestampUtc, "Автоочистка",
                        before, after, report.Success, report.Message), token).ConfigureAwait(false);
                    if (ReferenceEquals(_autoSession, session))
                    {
                        StatusBannerText = report.Success ? "Автоочистка завершена." : report.Message;
                        NotifyStateChanged();
                        _context.RequestSummaryRefresh();
                    }
                }
                else if (!report.Success) _context.Logger.Warn(report.Message);
            }
            int exit = await process.ConfigureAwait(false);
            if (exit != 0 && ReferenceEquals(_autoSession, session))
                _context.Logger.Warn($"Помощник автоочистки завершился с кодом {exit}.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { _context.Logger.Error("Ошибка помощника автоочистки.", ex); }
        finally
        {
            if (ReferenceEquals(_autoSession, session))
            {
                _autoSession = null;
                StatusBannerText = "Автоочистка остановлена. Проверьте права и настройки.";
                NotifyStateChanged();
            }
            CleanupTempFile(session.Marker);
            CleanupTempFile(session.Marker + ".pause");
            session.Pipe = null;
            session.Dispose();
        }
    }

    private async Task PublishAutoConfigurationAsync(AutoSession session, CancellationToken token)
    {
        await session.SendGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var pipe = session.Pipe;
            if (pipe is null || !ReferenceEquals(_autoSession, session)) return;
            var config = new AutoCleanupConfiguration(_settings.AutoCleanThreshold,
                _settings.AutoCleanCooldownMinutes, GetAutoTargets());
            if (config.IsValid) await HelperReportChannel.SendConfigurationAsync(pipe, config, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            _context.Logger.Warn($"Не удалось обновить настройки помощника: {ex.Message}");
            if (ReferenceEquals(_autoSession, session)) StopAutoMonitor();
        }
        finally { session.SendGate.Release(); }
    }

    private void UpdateAutoHeartbeat(MemoryUsage memory)
    {
        var session = _autoSession;
        if (session is null || DateTime.UtcNow - _lastHeartbeatUtc < TimeSpan.FromSeconds(5)) return;
        _lastHeartbeatUtc = DateTime.UtcNow;
        try
        {
            bool paused = memory.UsedPercent < _settings.AutoCleanThreshold ||
                (_settings.SkipAutoCleanInFullscreen && _fullscreenDetector.IsForegroundFullscreen());
            string pause = session.Marker + ".pause";
            if (paused && !File.Exists(pause)) File.WriteAllText(pause, "");
            if (!paused && File.Exists(pause)) File.Delete(pause);
            if (File.Exists(session.Marker)) File.SetLastWriteTimeUtc(session.Marker, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A stale heartbeat prevents the helper from performing cleanup.
            _context.Logger.Warn($"Не удалось обновить состояние автоочистки: {ex.Message}");
        }
    }

    private void StopAutoMonitor()
    {
        var session = _autoSession;
        if (session is null) return;
        _autoSession = null;
        CleanupTempFile(session.Marker);
        session.Cancel();
    }

    private string GetTempDirectory() => Path.Combine(_context.ModuleDataDirectory, "tmp");

    private static void CleanupTempFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (!_disposed)
            _ = PollAsync(_lifetimeToken);
    }

    private void NotifyStateChanged()
    {
        if (_disposed) return;
        if (Application.Current is not null)
            Dispatcher.UIThread.Post(() => { if (!_disposed) StateChanged?.Invoke(); });
        else
            StateChanged?.Invoke();
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
            return ValueTask.CompletedTask;

        _disposed = true;
        if (_timer is not null)
        {
            _timer.Stop();
            _timer.Tick -= OnTimerTick;
            _timer = null;
        }

        StopAutoMonitor();
        _disposeCts.Cancel();
        _disposeCts.Dispose();
        // In-flight operations may still release their gates.
        // An in-flight sample may still release the gate after cancellation.
        return ValueTask.CompletedTask;
    }
}
