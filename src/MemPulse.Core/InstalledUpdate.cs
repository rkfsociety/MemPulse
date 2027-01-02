using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace PulseInstallation;

public static class InstalledUpdate
{
    public static bool IsInstalled(string appId)
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var key = Registry.CurrentUser.OpenSubKey(
            $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{{{appId}}}_is1");
        var command = (key?.GetValue("UninstallString") as string)?.Trim().Trim('"');
        var directory = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
        if (!string.IsNullOrEmpty(command) && Path.IsPathFullyQualified(command) &&
            string.Equals(Path.GetDirectoryName(command), directory, StringComparison.OrdinalIgnoreCase))
        {
            if (!File.Exists(command)) throw new IOException("Деинсталлятор Inno Setup отсутствует.");
            return true;
        }
        if (File.Exists(Path.Combine(directory, "pcpulse-install.ini")) || File.Exists(Path.Combine(directory, "netpulse-install.ini")) ||
            Directory.EnumerateFiles(directory, "unins*.dat").Any())
            throw new IOException("Регистрация Inno Setup не соответствует каталогу приложения.");
        return false;
    }

    private const string InstalledProduct = "MemPulse";
    private const string InstalledAppId = "CA4E1937-68E0-4468-A822-209EE88C4C3F";
    private const string InstalledSetup = "MemPulse-Setup-x64.exe";
    private const string InstalledExecutable = "MemPulse.exe";

    // Подтверждение относится к одному токену в фиксированном локальном каталоге,
    // к реальной зарегистрированной версии и PID открытого интерфейса.
    // Это не подпись издателя и не граница безопасности от того же пользователя.
    public static void ConfirmInstalledStartup(string[] args)
    {
        if (!OperatingSystem.IsWindows()) return;
        int index = Array.IndexOf(args, "--installed-update-ack");
        if (index < 0 || index + 1 >= args.Length || Array.LastIndexOf(args, "--installed-update-ack") != index)
            return;
        string nonce = args[index + 1];
        if (!IsNonce(nonce) || !IsInstalled(InstalledAppId) || Environment.ProcessPath is not { } executable ||
            !string.Equals(Path.GetFileName(executable), InstalledExecutable, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetDirectoryName(Path.GetFullPath(executable)),
                Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
            return;

        var actual = FileVersionInfo.GetVersionInfo(executable);
        string version = new Version(actual.FileMajorPart, actual.FileMinorPart, actual.FileBuildPart).ToString(3);
        using var key = Registry.CurrentUser.OpenSubKey(
            $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{{{InstalledAppId}}}_is1");
        if (!string.Equals(key?.GetValue("DisplayVersion") as string, version, StringComparison.Ordinal))
            return;
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            InstalledProduct, "Updates", "rollback-v1");
        WriteInstalledStartupAcknowledgement(root, nonce, version, Environment.ProcessId);
    }

    private static bool IsNonce(string nonce) => nonce.Length == 32 &&
        nonce.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') &&
        Guid.TryParseExact(nonce, "N", out _);

    private static bool IsCanonicalVersion(string version) => Version.TryParse(version, out var value) &&
        value.Build >= 0 && value.Revision < 0 && value.ToString(3) == version;

    private static void AssertSafeDirectory(string path)
    {
        DirectoryInfo? current = new DirectoryInfo(Path.GetFullPath(path));
        while (current is not null)
        {
            var attributes = File.GetAttributes(current.FullName);
            if ((attributes & FileAttributes.Directory) == 0 || (attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Ссылка или неподходящий каталог обновлений.");
            current = current.Parent;
        }
    }

    private static JsonDocument ReadBoundedTransaction(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("Некорректный файл транзакции.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 1 or > 8192) throw new InvalidDataException("Некорректный размер транзакции.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return JsonDocument.Parse(bytes);
    }

    // Внутренний шов синтетической проверки: production root вычисляется только
    // выше, команда пользователя никогда не передаёт произвольный путь.
    internal static bool WriteInstalledStartupAcknowledgement(string root, string nonce, string version, int processId)
    {
        if (!IsNonce(nonce) || !IsCanonicalVersion(version) || processId <= 0) return false;
        string stage = Path.Combine(root, ".stage-" + nonce);
        AssertSafeDirectory(stage);
        using var request = ReadBoundedTransaction(Path.Combine(stage, "transaction.json"));
        var value = request.RootElement;
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("schema", out var schema) ||
            schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int schemaNumber) || schemaNumber != 1)
            return false;
        string? ReadString(string name) =>
            value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        if (ReadString("product") != InstalledProduct || ReadString("appId") != InstalledAppId ||
            ReadString("setupName") != InstalledSetup || ReadString("version") != version ||
            ReadString("nonce") != nonce || ReadString("phase") != "validating" ||
            ReadString("previousVersion") is not { } previous || !IsCanonicalVersion(previous) ||
            Version.Parse(previous) >= Version.Parse(version))
            return false;

        string path = Path.Combine(stage, "healthy.json");
        // Только CreateNew + атомарный Move: не заменять ранее записанное
        // подтверждение и не следовать ссылке с предсказуемым именем.
        if (File.Exists(path) || Directory.Exists(path)) return false;
        string temp = Path.Combine(stage, ".ack-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schema = 1, product = InstalledProduct, appId = InstalledAppId,
                version, nonce, pid = processId
            });
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            AssertSafeDirectory(stage);
            File.Move(temp, path, overwrite: false);
            return true;
        }
        finally
        {
            if (File.Exists(temp) && (File.GetAttributes(temp) & FileAttributes.ReparsePoint) == 0)
                File.Delete(temp);
        }
    }

    private static async Task DownloadSetupAsync(string product, string setup, Version version, string destination,
        IProgress<(long Bytes, long? Total)>? progress)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PulseFam-Updater/1.0");
        string tag = "v" + version.ToString(3);
        string root = $"https://github.com/rkfsociety/{product}/releases/download/{tag}/";
        using var release = JsonDocument.Parse(await client.GetStringAsync(
            $"https://api.github.com/repos/rkfsociety/{product}/releases/tags/{tag}").ConfigureAwait(false));
        if (release.RootElement.GetProperty("tag_name").GetString() != tag ||
            release.RootElement.GetProperty("draft").GetBoolean() || release.RootElement.GetProperty("prerelease").GetBoolean())
            throw new InvalidDataException("Некорректный тег установщика.");
        var asset = release.RootElement.GetProperty("assets").EnumerateArray()
            .Single(a => a.GetProperty("name").GetString() == setup);
        if (asset.GetProperty("browser_download_url").GetString() != root + setup)
            throw new InvalidDataException("Некорректный адрес установщика.");
        string? digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
        string expected;
        if (digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            expected = digest[7..];
        else
        {
            bool hasSidecar = release.RootElement.GetProperty("assets").EnumerateArray()
                .Any(a => a.GetProperty("name").GetString() == setup + ".sha256");
            string sums = await client.GetStringAsync(root + (hasSidecar ? setup + ".sha256" : "SHA256SUMS.txt")).ConfigureAwait(false);
            expected = sums.Split('\n').Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .Where(parts => parts.Length > 0 && (hasSidecar && parts.Length == 1 ||
                    parts.Length == 2 && parts[1].TrimStart('*') == setup))
                .Select(parts => parts[0]).Single();
        }
        if (expected.Length != 64 || !expected.All(Uri.IsHexDigit))
            throw new InvalidDataException("Некорректная контрольная сумма.");
        using var response = await client.GetAsync(root + setup, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        const long limit = 512L * 1024 * 1024;
        long? total = response.Content.Headers.ContentLength;
        long expectedSize = asset.GetProperty("size").GetInt64();
        if (expectedSize is < 1 or > limit || (total.HasValue && total != expectedSize))
            throw new InvalidDataException("Некорректный размер пакета.");
        await using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
        {
            byte[] buffer = new byte[81920];
            long bytes = 0, last = 0;
            int count;
            while ((count = await input.ReadAsync(buffer).ConfigureAwait(false)) != 0)
            {
                if ((bytes += count) > expectedSize) throw new InvalidDataException("Пакет слишком велик.");
                await output.WriteAsync(buffer.AsMemory(0, count)).ConfigureAwait(false);
                long now = Environment.TickCount64;
                if (now - last >= 200) { progress?.Report((bytes, total)); last = now; }
            }
            if (bytes != expectedSize) throw new InvalidDataException("Пакет скачан не полностью.");
            progress?.Report((bytes, total));
        }
        await using var file = File.OpenRead(destination);
        string actual = Convert.ToHexString(await SHA256.HashDataAsync(file).ConfigureAwait(false));
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Контрольная сумма SHA-256 не совпала.");
    }

    // Подготовка текущего rollback не закрывает приложение и не запускает setup.
    // Сериализуем с повторным вызовом перед настоящим обновлением.
    private static readonly SemaphoreSlim CurrentCacheGate = new(1, 1);

    public static async Task SeedCurrentAsync(Version? archiveTarget = null)
    {
        if (!OperatingSystem.IsWindows() || !IsInstalled(InstalledAppId)) return;
        await CurrentCacheGate.WaitAsync().ConfigureAwait(false);
        try
        {
            string target = AppContext.BaseDirectory;
            var actual = FileVersionInfo.GetVersionInfo(Path.Combine(target, InstalledExecutable));
            var version = new Version(actual.FileMajorPart, actual.FileMinorPart, actual.FileBuildPart);
            if (archiveTarget is not null && archiveTarget <= version)
                throw new InvalidOperationException("Некорректная версия обновления.");
            var work = Path.Combine(Path.GetTempPath(), InstalledProduct + "-seed-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            string script = Path.Combine(work, "installed-update.ps1");
            bool mayClean = true;
            try
            {
                AssertSafeDirectory(work);
                using var stream = typeof(InstalledUpdate).Assembly.GetManifestResourceStream("Pulse.InstalledUpdate.ps1")
                    ?? throw new IOException("Помощник обновления отсутствует.");
                using var reader = new StreamReader(stream);
                File.WriteAllText(script, reader.ReadToEnd(), new UTF8Encoding(true));
                var info = new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                        "WindowsPowerShell", "v1.0", "powershell.exe"),
                    UseShellExecute = false, CreateNoWindow = true
                };
                foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script,
                    "-Product", InstalledProduct, "-AppId", InstalledAppId, "-SetupName", InstalledSetup,
                    "-Executable", InstalledExecutable, "-Version", version.ToString(3),
                    "-TargetDirectory", target, "-SeedCurrent" })
                    info.ArgumentList.Add(arg);
                if (archiveTarget is not null)
                {
                    info.ArgumentList.Add("-ArchiveTargetVersion");
                    info.ArgumentList.Add(archiveTarget.ToString(3));
                }
                using var process = Process.Start(info) ?? throw new IOException("Не удалось запустить подготовку кэша.");
                mayClean = false;
                try
                {
                    // Сетевые операции helper имеют собственные таймауты.
                    // Не освобождаем локальный gate при ещё живом процессе.
                    await process.WaitForExitAsync().ConfigureAwait(false);
                    mayClean = true;
                    if (process.ExitCode != 0)
                        throw new IOException("Не удалось проверить установщик текущей версии для безопасного отката. Сведения в журнале обновлений; ручная установка доступна в официальном релизе.");
                }
                catch
                {
                    mayClean = process.HasExited;
                    throw;
                }
            }
            finally
            {
                // Не удаляем файлы ещё работающего помощника и неизвестные записи.
                if (mayClean)
                {
                    AssertSafeDirectory(work);
                    if (File.Exists(script) && (File.GetAttributes(script) & FileAttributes.ReparsePoint) == 0)
                        File.Delete(script);
                    if (!Directory.EnumerateFileSystemEntries(work).Any())
                        Directory.Delete(work, recursive: false);
                }
            }
        }
        finally { CurrentCacheGate.Release(); }
    }

    public static async Task StartAsync(string product, string appId, string setup, string executable, Version version,
        IProgress<(long Bytes, long? Total)>? progress = null, string? preparedPath = null)
    {
        if (product != InstalledProduct || appId != InstalledAppId || setup != InstalledSetup ||
            executable != InstalledExecutable)
            throw new InvalidOperationException("Некорректный продукт установленного обновления.");
        if (!OperatingSystem.IsWindows() || !IsInstalled(appId))
            throw new InvalidOperationException("Установка Inno Setup не найдена.");
        // Не закрываем текущий UI до подготовки проверенного rollback пакета.
        await SeedCurrentAsync(version).ConfigureAwait(false);
        var work = Path.Combine(Path.GetTempPath(), product + "-updater-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var payload = Path.Combine(work, setup);
            if (preparedPath is null)
                await DownloadSetupAsync(product, setup, version, payload, progress).ConfigureAwait(false);
            else
                await Task.Run(() => File.Copy(preparedPath, payload)).ConfigureAwait(false);
            var script = Path.Combine(work, "installed-update.ps1");
            using var stream = typeof(InstalledUpdate).Assembly.GetManifestResourceStream("Pulse.InstalledUpdate.ps1")
                ?? throw new IOException("Помощник обновления отсутствует.");
            using var reader = new StreamReader(stream);
            File.WriteAllText(script, reader.ReadToEnd(), new UTF8Encoding(true));
            var info = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "WindowsPowerShell", "v1.0", "powershell.exe"),
                UseShellExecute = false, CreateNoWindow = true
            };
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script,
                "-Product", product, "-AppId", appId, "-SetupName", setup, "-Executable", executable,
                "-Version", version.ToString(3), "-ParentId", Environment.ProcessId.ToString(),
                "-TargetDirectory", AppContext.BaseDirectory, "-SetupPath", payload })
                info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw new IOException("Не удалось запустить обновление.");
            await Task.Delay(500).ConfigureAwait(false);
            if (process.HasExited) throw new IOException("Помощник обновления завершился преждевременно.");
        }
        catch { Directory.Delete(work, true); throw; }
    }
}
