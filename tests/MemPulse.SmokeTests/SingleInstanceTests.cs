using System.Security.Principal;
using MemPulse.Core;
using Xunit;

namespace MemPulse.SmokeTests;

public sealed class SingleInstanceTests
{
    private static string NewKey() => "MemPulse.Tests." + Guid.NewGuid().ToString("N");
    private static string PrimaryKey(string key)
    {
        if (!OperatingSystem.IsWindows()) return key;
        using var identity = WindowsIdentity.GetCurrent();
        return key + "." + identity.User!.Value;
    }

    private static NamedWaitHandleOptions Scope => new()
    {
        CurrentUserOnly = true,
        CurrentSessionOnly = false
    };

    [Fact]
    public void ReentryIsRejected_SeparateProductsAllowed_AndReleaseRestoresAccess()
    {
        string key = NewKey();
        bool duplicateRan = false;
        Assert.True(SingleInstance.TryRun(key, () =>
        {
            Assert.False(SingleInstance.TryRun(key, () => { duplicateRan = true; return 2; }, out _));
            Assert.True(SingleInstance.TryRun(NewKey(), () => 7, out int other));
            Assert.Equal(7, other);
            return 42;
        }, out int result));
        Assert.False(duplicateRan);
        Assert.Equal(42, result);
        Assert.True(SingleInstance.TryRun(key, () => 8, out int next));
        Assert.Equal(8, next);
    }

    [Fact]
    public void OsMutexContention_PreventsStartup_WithoutReleasingAnotherOwner()
    {
        string key = NewKey();
        using var owner = new Mutex(false, PrimaryKey(key), Scope);
        using var acquired = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            owner.WaitOne();
            try
            {
                acquired.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            }
            finally { owner.ReleaseMutex(); }
        }) { IsBackground = true };
        thread.Start();
        try
        {
            Assert.True(acquired.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(SingleInstance.TryRun(key, () => throw new InvalidOperationException("Duplicate started"), out _));
            Assert.False(SingleInstance.TryRun(key, () => throw new InvalidOperationException("Duplicate started"), out _));
            if (OperatingSystem.IsWindows())
            {
                // Отказ глобальной блокировки обязан освободить уже полученный
                // legacy mutex. Проверяем с другого потока, чтобы не спутать
                // рекурсивное владение с успешным освобождением.
                bool legacyAvailable = false;
                var probe = new Thread(() =>
                {
                    using var legacy = new Mutex(false, @"Local\" + key);
                    legacyAvailable = legacy.WaitOne(0);
                    if (legacyAvailable) legacy.ReleaseMutex();
                });
                probe.Start();
                Assert.True(probe.Join(TimeSpan.FromSeconds(5)));
                Assert.True(legacyAvailable);
            }
        }
        finally
        {
            release.Set();
            Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
        }
        Assert.True(SingleInstance.TryRun(key, () => 0, out _));
    }

    [Fact]
    public void AbandonedOwnerAndException_AllowNextStartup()
    {
        string key = NewKey();
        // Живой дескриптор сохраняет объект после аварийного завершения потока
        // владельца — следующий владелец получает именно abandoned mutex.
        using var handle = new Mutex(false, PrimaryKey(key), Scope);
        using var acquired = new ManualResetEventSlim();
        var abandoned = new Thread(() =>
        {
            handle.WaitOne();
            acquired.Set();
            // Намеренно оставляем mutex принадлежащим завершающемуся потоку.
        }) { IsBackground = true };
        abandoned.Start();
        Assert.True(acquired.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(abandoned.Join(TimeSpan.FromSeconds(5)));

        // Join завершает ожидание управляемого потока; наблюдаемое освобождение
        // объекта ОС может немного отстать. До реального получения mutex запуск
        // обязан отказать, не исполняя делегат. Не меняем производственный таймаут.
        var expected = new InvalidOperationException("Test startup failure");
        int attemptsRan = 0;
        bool exceptionObserved = SpinWait.SpinUntil(() =>
        {
            try
            {
                bool started = SingleInstance.TryRun(key, () =>
                {
                    attemptsRan++;
                    throw expected;
                }, out _);
                Assert.False(started);
                Assert.Equal(0, attemptsRan);
                return false;
            }
            catch (InvalidOperationException ex) when (ReferenceEquals(ex, expected))
            {
                return true;
            }
        }, TimeSpan.FromSeconds(5));
        Assert.True(exceptionObserved, "Abandoned mutex did not become available within the bounded test interval.");
        Assert.Equal(1, attemptsRan);
        Assert.True(SingleInstance.TryRun(key, () => 11, out int result));
        Assert.Equal(11, result);
    }

    [Fact]
    public void WindowsLegacyMutex_BlocksNewCopyInSameSession_AndNewCopyBlocksLegacy()
    {
        if (!OperatingSystem.IsWindows()) return;
        string key = NewKey();
        using var legacyOwner = new Mutex(false, @"Local\" + key);
        using var acquired = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var legacyThread = new Thread(() =>
        {
            legacyOwner.WaitOne();
            try
            {
                acquired.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            }
            finally { legacyOwner.ReleaseMutex(); }
        }) { IsBackground = true };
        legacyThread.Start();
        try
        {
            Assert.True(acquired.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(SingleInstance.TryRun(key, () => throw new InvalidOperationException("Legacy already owns mutex"), out _));
        }
        finally
        {
            release.Set();
            Assert.True(legacyThread.Join(TimeSpan.FromSeconds(5)));
        }

        Assert.True(SingleInstance.TryRun(key, () =>
        {
            // Реальный старый алгоритм создаёт Local mutex и проверяет createdNew.
            using var legacyCopy = new Mutex(true, @"Local\" + key, out bool createdNew);
            if (createdNew) legacyCopy.ReleaseMutex();
            Assert.False(createdNew);
            return 0;
        }, out _));
    }}
