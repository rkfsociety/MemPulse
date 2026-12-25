using System.Security.Principal;

namespace MemPulse.Core;

/// <summary>
/// Межпроцессный шлюз автономного приложения. Делегат выполняется синхронно
/// на потоке владельца mutex, поэтому освобождение не зависит от await/UI.
/// </summary>
public static class SingleInstance
{
    // Mutex реентерабелен на том же потоке; не допускаем вложенный запуск
    // даже внутри одного процесса.
    private static readonly object Gate = new();
    private static readonly HashSet<string> Active = new(StringComparer.Ordinal);

    public static bool TryRun(string productKey, Func<int> run, out int result)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productKey);
        ArgumentNullException.ThrowIfNull(run);
        result = 0;
        lock (Gate)
        {
            if (!Active.Add(productKey)) return false;
        }
        try
        {
            // Windows-версии до общей блокировки использовали Local\<key>.
            // Сохраняем её как дополнительную блокировку для текущего сеанса;
            // Linux не использует Windows-префикс.
            using var legacy = OperatingSystem.IsWindows()
                ? new Mutex(false, @"Local\" + productKey) : null;
            bool legacyOwned = false;
            try
            {
                if (legacy is not null)
                {
                    legacyOwned = TryAcquire(legacy);
                    if (!legacyOwned) return false;
                }

                // Каталог пользовательских данных общий для всех сеансов
                // одного пользователя, в том числе RDP. Имя не зависит от версии
                // и каталога установки; другие пользователи и продукты независимы.
                using var mutex = new Mutex(false, PrimaryKey(productKey), new NamedWaitHandleOptions
                {
                    CurrentUserOnly = true,
                    CurrentSessionOnly = false
                });
                if (!TryAcquire(mutex)) return false;
                try
                {
                    result = run();
                    return true;
                }
                finally { mutex.ReleaseMutex(); }
            }
            finally
            {
                if (legacyOwned) legacy!.ReleaseMutex();
            }
        }
        finally
        {
            lock (Gate) Active.Remove(productKey);
        }
    }

    private static string PrimaryKey(string productKey)
    {
        if (!OperatingSystem.IsWindows()) return productKey;
        // В Windows ACL не изолирует имя объекта Global: добавляем SID,
        // чтобы разные пользователи не конфликтовали даже при общем namespace.
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new InvalidOperationException("Не удалось определить SID текущего пользователя.");
        return productKey + "." + sid;
    }

    private static bool TryAcquire(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }
}
