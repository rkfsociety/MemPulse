using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MemPulse.Core;

public static class PortableUpdater
{
    private const string Product = "MemPulse";
    private static string? Exe => Environment.ProcessPath;
    private static string Transaction(string exe) => Path.Combine(Path.GetDirectoryName(exe)!, "." + Product + "-update");

    public static bool RecoverIfNeeded(string[] args)
    {
        if (!OperatingSystem.IsWindows() || Exe is not { } exe ||
            !string.Equals(Path.GetFileName(exe), "MemPulse.exe", StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(Transaction(exe))) return false;
        int index = Array.IndexOf(args, "--update-ack");
        var token = Path.Combine(Transaction(exe), "token");
        if (index >= 0 && index + 1 < args.Length && File.Exists(token) && File.ReadAllText(token) == args[index + 1]) return false;
        Launch(exe, null);
        return true;
    }

    public static void ConfirmStartup(string[] args)
    {
        if (!OperatingSystem.IsWindows() || Exe is not { } exe) return;
        int index = Array.IndexOf(args, "--update-ack");
        if (index < 0 || index + 1 >= args.Length || !Guid.TryParseExact(args[index + 1], "N", out _)) return;
        var transaction = Transaction(exe);
        var token = Path.Combine(transaction, "token");
        if (File.Exists(token) && File.ReadAllText(token) == args[index + 1])
            File.WriteAllText(Path.Combine(transaction, "healthy"), args[index + 1]);
    }

    public static void Apply(string sourceDirectory)
    {
        if (!OperatingSystem.IsWindows() || Exe is not { } exe ||
            !string.Equals(Path.GetFileName(exe), "MemPulse.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Обновление доступно только для опубликованной Windows-копии.");
        Launch(exe, Path.GetFullPath(sourceDirectory));
    }

    public static void ValidateVersion(string directory, string executable, Version expected)
    {
        var actual = FileVersionInfo.GetVersionInfo(Path.Combine(directory, executable));
        if (!Version.TryParse(actual.FileVersion, out var version) ||
            new Version(version.Major, version.Minor, Math.Max(0, version.Build)) != expected)
            throw new InvalidDataException("Версия файла не соответствует версии релиза.");
    }

    private static void Launch(string exe, string? source)
    {
        var work = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Product, "update-helper", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var script = Path.Combine(work, "apply-update.ps1");
            using (var stream = typeof(PortableUpdater).Assembly.GetManifestResourceStream("MemPulse.ApplyUpdate.ps1")
                ?? throw new InvalidOperationException("Помощник обновления не найден."))
            using (var reader = new StreamReader(stream))
                File.WriteAllText(script, reader.ReadToEnd(), new UTF8Encoding(true));
            var info = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"),
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
            };
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script,
                "-ProcessId", Environment.ProcessId.ToString(), "-TargetPath", exe, "-LogPath", Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(work))!, "update.log"), "-CleanupScript" })
                info.ArgumentList.Add(arg);
            if (source is null) info.ArgumentList.Add("-Recover");
            else
            {
                // Copy the verified payload into the helper's private directory before the app exits.
                var payload = Path.Combine(work, "payload");
                Directory.CreateDirectory(payload);
                var entries = new List<object>();
                foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                {
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("Ссылки в пакете запрещены.");
                    var relative = Path.GetRelativePath(source, file);
                    if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
                        throw new InvalidDataException("Некорректный путь пакета.");
                    var copy = Path.Combine(payload, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    File.Copy(file, copy);
                    using var input = File.OpenRead(copy);
                    entries.Add(new { Path = relative, Sha256 = Convert.ToHexString(SHA256.HashData(input)) });
                }
                if (!File.Exists(Path.Combine(payload, "MemPulse.exe")) || entries.Count > 4096)
                    throw new InvalidDataException("Некорректный пакет обновления.");
                var manifest = Path.Combine(work, "manifest.json");
                File.WriteAllText(manifest, JsonSerializer.Serialize(entries), new UTF8Encoding(true));
                foreach (var arg in new[] { "-SourceDirectory", payload, "-ManifestPath", manifest }) info.ArgumentList.Add(arg);
            }
            using var process = Process.Start(info) ?? throw new IOException("Не удалось запустить помощник обновления.");
            if (process.WaitForExit(500)) throw new IOException($"Помощник завершился с кодом {process.ExitCode}.");
        }
        catch { Directory.Delete(work, true); throw; }
    }

    public static string Extract(string archive, string destination, params string[] required)
    {
        Directory.CreateDirectory(destination);
        using var zip = System.IO.Compression.ZipFile.OpenRead(archive);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/')) continue;
            if (name.Length == 0 || name.StartsWith('/') || name.Split('/').Any(p => p is "" or "." or ".." || p.Contains(':')) ||
                !seen.Add(name) || entry.Length <= 0 || (total += entry.Length) > 1024L * 1024 * 1024 || seen.Count > 4096)
                throw new InvalidDataException("Некорректный архив обновления.");
        }
        if (required.Any(name => !seen.Contains(name))) throw new InvalidDataException("В архиве отсутствуют обязательные файлы.");
        if (seen.Count != required.Length) throw new InvalidDataException("Некорректный состав архива MemPulse.");
        foreach (var entry in zip.Entries.Where(e => !e.FullName.EndsWith('/')))
        {
            var path = Path.Combine(destination, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input = entry.Open();
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
            if (output.Length != entry.Length) throw new InvalidDataException("Некорректный размер файла.");
        }
        return destination;
    }
}
