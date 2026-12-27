using Avalonia;
using MemPulse.Core;

namespace MemPulse;

internal static class Program
{
    private const string SingleInstanceMutexName = "MemPulse.SingleInstance";

    [STAThread]
    public static int Main(string[] args)
    {
        bool smokeTest = args.Any(a => string.Equals(a, "--startup-smoke-test", StringComparison.OrdinalIgnoreCase));
        try
        {
            // Защита действует до восстановления обновления, логов, UI и автозапуска.
            // Обновлятор ждёт завершения предыдущего процесса и только после
            // освобождения mutex запускает новую версию с --update-ack.
            if (SingleInstance.TryRun(SingleInstanceMutexName, () => Start(args, smokeTest), out int result))
                return result;

            Console.WriteLine("Обнаружен уже запущенный экземпляр MemPulse. Выход.");
            // Проверка запуска и подтверждение обновления не должны сообщать
            // об успешном старте, если UI на самом деле не был создан.
            return smokeTest || args.Contains("--update-ack", StringComparer.OrdinalIgnoreCase) ||
                args.Contains("--installed-update-ack", StringComparer.OrdinalIgnoreCase) ? 1 : 0;
        }
        catch (Exception ex)
        {
            // При недоступной блокировке не запускаем второй экземпляр.
            Console.Error.WriteLine("Не удалось запустить MemPulse: " + ex.Message);
            return 1;
        }
    }

    private static int Start(string[] args, bool smokeTest)
    {
        if (PortableUpdater.RecoverIfNeeded(args)) return 0;
        StartupLog.Initialize();
        App.IsSmokeTestMode = smokeTest;
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            return Environment.ExitCode;
        }
        catch (Exception ex)
        {
            StartupLog.Fatal("Необработанное исключение при запуске MemPulse", ex);
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
