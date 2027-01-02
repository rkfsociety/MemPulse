using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MemPulse.Core;
using MemPulse.PulseModule;
using MemPulse.Services;
using PCPulse.Contracts;

namespace MemPulse;

internal sealed class MainWindow : Window
{
    private readonly MemPulseModule _module = new();
    private readonly Panel _overlayHost = new() { ZIndex = 100, IsVisible = false };
    private readonly ContentControl _moduleHost = new();
    private readonly Button _updateBannerButton = new()
    {
        IsVisible = false,
        Background = Brush.Parse("#193A4C"),
        Foreground = Brush.Parse("#35B8EA"),
        BorderBrush = Brush.Parse("#35B8EA"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 6),
        FontSize = 12.5,
        FontWeight = FontWeight.SemiBold,
        Margin = new Thickness(16, 10, 16, 0),
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right
    };

    private StandaloneDialogService? _dialogService;
    private readonly Button _releaseButton = new() { Content = "Список изменений", IsVisible = false };
    private StandaloneHostContext? _hostContext;
    private WindowsGlobalHotkey? _hotkey;
    private TrayIcon? _trayIcon;
    private AppSettings _currentSettings = new();
    private AvailableUpdate? _pendingWindowsUpdate;
    private ReleaseInfo? _pendingLinuxUpdate;
    private bool _allowClose;
    private bool _disposed;
    private string? _smokeDirectory;
    private int _lastTrayPercent = -1;
    private bool _lastTrayCleaning;

    public MainWindow()
    {
        Title = "MemPulse — Монитор оперативной памяти";
        Width = 1040;
        Height = 720;
        MinWidth = 840;
        MinHeight = 600;
        RequestedThemeVariant = ThemeVariant.Dark;
        Background = Brush.Parse("#0D131D");

        TryLoadWindowIcon();

        var contentGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*")
        };
        var updateActions = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Spacing = 8,
            Children = { _releaseButton, _updateBannerButton }
        };
        _releaseButton.Click += async (_, _) =>
        {
            var uri = _pendingWindowsUpdate?.ReleaseUrl ?? _pendingLinuxUpdate?.ReleaseUrl;
            if (_dialogService is null || uri is null || uri.Scheme != "https" || uri.Host != "github.com") return;
            var notes = _pendingWindowsUpdate?.Notes ?? _pendingLinuxUpdate?.Notes;
            bool open = await _dialogService.ConfirmAsync(
                "Список изменений", ReleaseNotes.ForDisplay(notes), "На GitHub", "Закрыть");
            if (open) OpenUrl(uri.AbsoluteUri);
        };
        contentGrid.Children.Add(updateActions);
        Grid.SetRow(updateActions, 0);

        contentGrid.Children.Add(_moduleHost);
        Grid.SetRow(_moduleHost, 1);

        var rootOverlayGrid = new Grid();
        rootOverlayGrid.Children.Add(contentGrid);
        rootOverlayGrid.Children.Add(_overlayHost);
        Content = rootOverlayGrid;

        _updateBannerButton.Click += async (_, _) => await InstallOrOpenPendingUpdateAsync();

        Opened += OnWindowOpened;
        PropertyChanged += OnWindowPropertyChanged;
        Closing += OnWindowClosing;
    }

    public async Task InitializeHostAsync()
    {
        var logger = new StandaloneLogger();
        _dialogService = new StandaloneDialogService(_overlayHost);
        _hostContext = new StandaloneHostContext(
            _dialogService,
            logger,
            OnSnapshotUpdated,
            OnSettingsChanged,
            () => CheckForUpdatesAsync(interactive: true),
            OpenLogsDirectoryAsync, isolatedDirectory: _smokeDirectory);

        await _module.InitializeAsync(_hostContext);
        _currentSettings = await _hostContext.Settings.LoadAsync<AppSettings>("settings") ?? new AppSettings();

        _moduleHost.Content = _module.CreateView();
        if (!App.IsSmokeTestMode) SetupTrayIcon();

        if (!App.IsSmokeTestMode && _currentSettings.CheckForUpdates)
            _ = CheckForUpdatesAsync(interactive: false);
    }

    public async Task<bool> RunSmokeTestAsync()
    {
        _smokeDirectory = Directory.CreateTempSubdirectory("mempulse-smoke-").FullName;
        try
        {
            await InitializeHostAsync();
            var summary = await _module.GetSummaryAsync();
            if (_moduleHost.Content is not Control view || summary is null || string.IsNullOrWhiteSpace(summary.Headline))
                return false;
            VerifyOverviewLayout(view);
            return true;
        }
        finally
        {
            await _module.DisposeAsync();
            _disposed = true;
            Directory.Delete(_smokeDirectory, recursive: true);
        }
    }

    // Этот контроль выполняется только существующим --startup-smoke-test
    // на изолированном тестовом окружении CI, не в обычном запуске.
    private static void VerifyOverviewLayout(Control view)
    {
        foreach (var width in new[] { 640d, 1024d, 1440d, 640d })
        {
            // Повторные проходы обрабатывают ширину вложенного ScrollViewer и
            // проверяют первичную отрисовку и обратное изменение ширины.
            for (int pass = 0; pass < 3; pass++)
            {
                view.InvalidateMeasure();
                view.Measure(new Size(width, 720));
                view.Arrange(new Rect(0, 0, width, 720));
            }
            Control Find(string name) => view.GetVisualDescendants().OfType<Control>()
                .Single(c => c.Name == name);
            var memory = Find("MemPulseOverviewMemory");
            var chart = Find("MemPulseOverviewHistoryChart");
            var processes = Find("MemPulseOverviewProcesses");
            var cleanup = Find("MemPulseOverviewCleanupHistory");
            var composition = Find("MemPulseOverviewComposition");
            bool stacked = width < 800;
            static bool Ordered(Control left, Control right, bool vertical) =>
                left.Bounds.Width > 0 && left.Bounds.Height > 0 &&
                right.Bounds.Width > 0 && right.Bounds.Height > 0 &&
                (vertical ? right.Bounds.Y >= left.Bounds.Bottom - 1
                          : right.Bounds.X >= left.Bounds.Right - 1);
            if (!Ordered(memory, chart, stacked) || !Ordered(processes, cleanup, stacked) ||
                composition.Bounds.Width <= 0 || composition.Bounds.Height <= 0)
                throw new InvalidOperationException($"Некорректная геометрия обзора MemPulse при ширине {width:F0}: " +
                    $"view={view.Bounds}; memory={memory.Bounds}; chart={chart.Bounds}; " +
                    $"composition={composition.Bounds}; processes={processes.Bounds}; cleanup={cleanup.Bounds}; " +
                    $"expected={(stacked ? "stack" : "columns")}.");
            StartupLog.Info($"Overview layout smoke test passed at {width:F0}px: memory={memory.Bounds}; chart={chart.Bounds}; " +
                $"composition={composition.Bounds}; processes={processes.Bounds}; cleanup={cleanup.Bounds}.");
        }
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        if (OperatingSystem.IsWindows())
        {
            _hotkey ??= new WindowsGlobalHotkey(this, ToggleFromHotkey);
            _hotkey.SetEnabled(_currentSettings.GlobalHotkeyEnabled);
        }
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == WindowStateProperty && WindowState == WindowState.Minimized && _currentSettings.MinimizeToTray)
            Hide();
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_allowClose && _currentSettings.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        if (!_disposed)
        {
            _disposed = true;
            _hotkey?.Dispose();
            if (_trayIcon is not null && Application.Current is not null)
            {
                try { TrayIcon.SetIcons(Application.Current, new TrayIcons()); } catch { }
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            _ = _module.DisposeAsync().AsTask();
        }
    }

    private void ToggleFromHotkey()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && WindowState != WindowState.Minimized)
                Hide();
            else
                RestoreFromTray();
        });
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private void OnSnapshotUpdated(MemoryUsage usage, AppSettings settings, bool isCleaning)
    {
        _currentSettings = settings;
        Dispatcher.UIThread.Post(() =>
        {
            UpdateTray(usage, isCleaning);
        });
    }

    private void OnSettingsChanged(AppSettings settings)
    {
        _currentSettings = settings;
        Dispatcher.UIThread.Post(() =>
        {
            _hotkey?.SetEnabled(settings.GlobalHotkeyEnabled);
        });
    }

    private void SetupTrayIcon()
    {
        if (Application.Current is null)
            return;

        try
        {
            var menu = new NativeMenu();
            var openItem = new NativeMenuItem("Открыть MemPulse");
            openItem.Click += (_, _) => RestoreFromTray();
            menu.Items.Add(openItem);

            menu.Items.Add(new NativeMenuItemSeparator());

            var exitItem = new NativeMenuItem("Выход");
            exitItem.Click += (_, _) =>
            {
                _allowClose = true;
                Close();
            };
            menu.Items.Add(exitItem);

            byte[] png = TrayIconRenderer.RenderPng(0, false);
            using var ms = new MemoryStream(png);

            _trayIcon = new TrayIcon
            {
                Icon = new WindowIcon(ms),
                ToolTipText = "MemPulse — Монитор ОЗУ",
                Menu = menu,
                IsVisible = true
            };
            _trayIcon.Clicked += (_, _) => ToggleFromHotkey();

            TrayIcon.SetIcons(Application.Current, new TrayIcons { _trayIcon });
        }
        catch (Exception ex)
        {
            StartupLog.Warn($"Трей недоступен в текущем окружении: {ex.Message}");
        }
    }

    private void UpdateTray(MemoryUsage usage, bool isCleaning)
    {
        if (_trayIcon is null)
            return;

        int pct = (int)Math.Round(usage.UsedPercent);
        _trayIcon.ToolTipText = usage.Total > 0
            ? $"MemPulse — ОЗУ {usage.UsedPercent:F0}% ({Format.Bytes(usage.Used)} / {Format.Bytes(usage.Total)})"
            : "MemPulse — Монитор ОЗУ";

        if (pct == _lastTrayPercent && isCleaning == _lastTrayCleaning)
            return;

        _lastTrayPercent = pct;
        _lastTrayCleaning = isCleaning;

        try
        {
            byte[] png = TrayIconRenderer.RenderPng(pct, isCleaning);
            using var ms = new MemoryStream(png);
            _trayIcon.Icon = new WindowIcon(ms);
        }
        catch
        {
        }
    }

    private async Task SeedRollbackCacheInBackgroundAsync(Version? archiveTarget)
    {
        try { await PulseInstallation.InstalledUpdate.SeedCurrentAsync(archiveTarget); }
        catch (Exception ex) { StartupLog.Warn($"Подготовка кэша отката MemPulse: {ex.Message}"); }
    }

    private async Task CheckForUpdatesAsync(bool interactive)
    {
        if (_dialogService is null)
            return;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                var service = new UpdateService();
                var update = await service.CheckAsync();
                // Текущий setup нужен для rollback даже если новой версии пока нет.
                // Не удерживаем интерфейс проверки обновлений на скачивании кэша.
                _ = SeedRollbackCacheInBackgroundAsync(update?.Version);
                if (update is not null)
                {
                    _pendingWindowsUpdate = update;
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        _updateBannerButton.Content = $"Доступна версия v{update.Version.ToString(3)} — Установить";
                        _updateBannerButton.IsVisible = true;
                        _releaseButton.IsVisible = true;
                    });

                    if (interactive)
                        await InstallOrOpenPendingUpdateAsync();
                }
                else if (interactive)
                {
                    await _dialogService.ShowInfoAsync(
                        "Обновления не найдены",
                        $"Установлена актуальная версия MemPulse v{UpdateService.CurrentVersion.ToString(3)}.");
                }
            }
            else
            {
                var release = await ReleaseChecker.CheckLatestLinuxAsync();
                if (release is not null && release.Version > ReleaseChecker.CurrentVersion)
                {
                    _pendingLinuxUpdate = release;
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        _updateBannerButton.Content = $"Доступна версия {release.Tag} — Открыть релиз";
                        _updateBannerButton.IsVisible = true;
                        _releaseButton.IsVisible = true;
                    });

                    if (interactive)
                        await InstallOrOpenPendingUpdateAsync();
                }
                else if (interactive)
                {
                    await _dialogService.ShowInfoAsync(
                        "Обновления не найдены",
                        $"Установлена актуальная версия MemPulse v{ReleaseChecker.CurrentVersion.ToString(3)}.");
                }
            }
        }
        catch (Exception ex)
        {
            StartupLog.Warn($"Не удалось проверить обновления: {ex.Message}");
            if (interactive)
                {
                await _dialogService.ShowErrorAsync("Ошибка проверки обновлений", ex.Message);
                throw;
            }
        }
    }

    private async Task InstallOrOpenPendingUpdateAsync()
    {
        if (_dialogService is null)
            return;

        if (_pendingWindowsUpdate is { } winUpdate)
        {
            bool ok = await _dialogService.ConfirmAsync(
                $"Установить обновление v{winUpdate.Version.ToString(3)}?",
                "Будет загружен пакет MemPulse с проверкой SHA-256. Текущая версия сохранится до подтверждения запуска.\n\n" +
                    ReleaseNotes.ForDisplay(winUpdate.Notes),
                "Установить",
                "Позже");

            if (!ok)
                return;

            try
            {
                var service = new UpdateService();
                if (PulseInstallation.InstalledUpdate.IsInstalled("CA4E1937-68E0-4468-A822-209EE88C4C3F"))
                {
                    var progress = new Progress<(long Bytes, long? Total)>(p =>
                    {
                        string total = p.Total is > 0 ? $" / {p.Total.Value / 1048576.0:F1} МиБ ({100.0 * p.Bytes / p.Total.Value:F0}%)" : "";
                        _updateBannerButton.Content = $"Скачивание {p.Bytes / 1048576.0:F1} МиБ{total}";
                    });
                    _updateBannerButton.IsEnabled = false;
                    await PulseInstallation.InstalledUpdate.StartAsync("MemPulse", "CA4E1937-68E0-4468-A822-209EE88C4C3F",
                        "MemPulse-Setup-x64.exe", "MemPulse.exe", winUpdate.Version, progress);
                    _allowClose = true;
                    Close();
                    return;
                }
                _updateBannerButton.IsEnabled = false;
                var transfer = new Progress<(long Bytes, long? Total)>(p =>
                {
                    string total = p.Total is > 0 ? $" / {p.Total.Value / 1048576.0:F1} МиБ ({100.0 * p.Bytes / p.Total.Value:F0}%)" : "";
                    _updateBannerButton.Content = $"Скачивание {p.Bytes / 1048576.0:F1} МиБ{total}";
                });
                string archive = await service.DownloadAsync(winUpdate, transfer: transfer);
                string directory = Path.GetDirectoryName(archive)!;
                try
                {
                    string payload = PortableUpdater.Extract(archive, Path.Combine(directory, "payload"),
                        "MemPulse.exe", "MemPulse.Helper.exe");
                    PortableUpdater.ValidateVersion(payload, "MemPulse.exe", winUpdate.Version);
                    PortableUpdater.ValidateVersion(payload, "MemPulse.Helper.exe", winUpdate.Version);
                    PortableUpdater.Apply(payload);
                    _allowClose = true;
                    Close();
                }
                finally { Directory.Delete(directory, recursive: true); }
            }
            catch (Exception ex)
            {
                _updateBannerButton.Content = "Повторить установку";
                await _dialogService.ShowErrorAsync("Не удалось установить обновление", ex.Message);
            }
            finally { _updateBannerButton.IsEnabled = true; }
            return;
        }

        if (_pendingLinuxUpdate is { } linuxRelease)
        {
            bool open = await _dialogService.ConfirmAsync(
                $"Доступен релиз {linuxRelease.Tag}",
                ReleaseNotes.ForDisplay(linuxRelease.Notes) + $"\n\nОткрыть страницу релиза на GitHub?\n{linuxRelease.ReleaseUrl}",
                "Открыть",
                "Закрыть");

            if (open)
                OpenUrl(linuxRelease.ReleaseUrl.ToString());
        }
    }

    private Task OpenLogsDirectoryAsync()
    {
        string? logDir = Path.GetDirectoryName(StartupLog.FilePath);
        if (!string.IsNullOrEmpty(logDir) && Directory.Exists(logDir))
            OpenUrl(logDir);
        return Task.CompletedTask;
    }

    private static void OpenUrl(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = target,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StartupLog.Warn($"Не удалось открыть {target}: {ex.Message}");
        }
    }

    private void TryLoadWindowIcon()
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://MemPulse/Assets/MemPulse.png"));
            Icon = new WindowIcon(stream);
        }
        catch
        {
        }
    }
}
