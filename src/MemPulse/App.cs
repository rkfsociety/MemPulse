using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using MemPulse.Core;

namespace MemPulse;

public sealed class App : Application
{
    public static bool IsSmokeTestMode { get; set; }

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme { Palettes = { [ThemeVariant.Dark] = new ColorPaletteResources { Accent = Color.Parse("#35B8EA") } } });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainWindow = new MainWindow();
            desktop.MainWindow = mainWindow;

            if (IsSmokeTestMode)
            {
                _ = RunSmokeTestAndExitAsync(mainWindow, desktop);
            }
            else
            {
                _ = InitializeAndConfirmAsync(mainWindow);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static async Task InitializeAndConfirmAsync(MainWindow window)
    {
        try
        {
            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Opened += (_, _) => opened.TrySetResult();
            await window.InitializeHostAsync();
            if (!window.IsVisible) await opened.Task;
            var args = Environment.GetCommandLineArgs();
            PortableUpdater.ConfirmStartup(args);
            if (args.Contains("--installed-update-ack", StringComparer.Ordinal))
            {
                try
                {
                    // Host initialization and the actual standalone Opened event
                    // must both succeed; a smoke probe or a hosted module cannot ACK.
                    await opened.Task;
                    if (window.IsVisible && window.WindowState != Avalonia.Controls.WindowState.Minimized)
                        PulseInstallation.InstalledUpdate.ConfirmInstalledStartup(args);
                }
                catch (Exception ex) { StartupLog.Warn($"Не удалось подтвердить запуск установленного MemPulse: {ex.Message}"); }
            }
        }
        catch (Exception ex) { StartupLog.Fatal("Ошибка инициализации окна", ex); }
    }

    private static async Task RunSmokeTestAndExitAsync(
        MainWindow window,
        IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            bool ok = await window.RunSmokeTestAsync();
            if (!ok)
            {
                StartupLog.Warn("Smoke test завершился с пустой сводкой модуля.");
                Environment.ExitCode = 1;
            }
            else
            {
                StartupLog.Info("Startup smoke test passed.");
                Console.WriteLine("[MemPulse] Startup smoke test passed.");
                Environment.ExitCode = 0;
            }
        }
        catch (Exception ex)
        {
            StartupLog.Fatal("Startup smoke test failed", ex);
            Console.Error.WriteLine($"[MemPulse] Startup smoke test failed: {ex}");
            Environment.ExitCode = 1;
        }
        finally
        {
            desktop.Shutdown(Environment.ExitCode);
        }
    }
}
