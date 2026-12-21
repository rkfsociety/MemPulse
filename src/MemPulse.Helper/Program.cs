using System.Globalization;
using System.Text;
using System.Text.Json;
using MemPulse.Core;
using MemPulse.Core.Helper;

namespace MemPulse.Helper;

public enum HelperCommandMode { TrimProcess, AutoClean }

public sealed record ParsedHelperCommand(
    HelperCommandMode Mode, string PipeName, int Pid = 0, ulong StartTicks = 0,
    int Threshold = 0, int CooldownMinutes = 0, int ParentPid = 0, ulong ParentTicks = 0,
    string? MarkerPath = null, IReadOnlyList<string>? Targets = null);

public static class HelperCli
{
    public static ParsedHelperCommand Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Length is < 2 or > 20) throw new ArgumentException("Некорректное количество аргументов.");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i++)
        {
            string key = args[i];
            if (key == "--auto-clean")
            {
                if (!values.TryAdd(key, "")) throw new ArgumentException("Повтор команды.");
                continue;
            }
            if (key is not ("--trim-process" or "--start-ticks" or "--pipe" or "--threshold" or
                "--cooldown" or "--parent-pid" or "--parent-ticks" or "--data-dir" or "--marker" or "--targets") ||
                ++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) ||
                args[i].Length > (key == "--targets" ? 8192 : 1024) || !values.TryAdd(key, args[i]))
                throw new ArgumentException("Неизвестный, повторный или некорректный аргумент.");
        }

        string Required(string key) => values.TryGetValue(key, out string? value) ? value :
            throw new ArgumentException($"Отсутствует {key}.");
        int Number(string key) => int.TryParse(Required(key), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > 0
            ? n : throw new ArgumentException($"Некорректный {key}.");
        ulong Ticks(string key) => ulong.TryParse(Required(key), NumberStyles.None, CultureInfo.InvariantCulture, out ulong n) && n > 0
            ? n : throw new ArgumentException($"Некорректный {key}.");
        string pipe = Required("--pipe");
        if (!HelperReportChannel.IsValidName(pipe)) throw new ArgumentException("Недопустимый канал.");

        if (values.ContainsKey("--trim-process") && values.Keys.All(k => k is "--trim-process" or "--start-ticks" or "--pipe"))
        {
            int pid = Number("--trim-process");
            if (pid <= 1 || pid == Environment.ProcessId) throw new ArgumentException("Недопустимый PID.");
            return new(HelperCommandMode.TrimProcess, pipe, pid, Ticks("--start-ticks"));
        }
        if (!values.ContainsKey("--auto-clean") || values.Keys.Any(k => k is not
            ("--auto-clean" or "--pipe" or "--threshold" or "--cooldown" or "--parent-pid" or
             "--parent-ticks" or "--data-dir" or "--marker" or "--targets")))
            throw new ArgumentException("Некорректная команда.");

        int threshold = Number("--threshold"), cooldown = Number("--cooldown"), parent = Number("--parent-pid");
        if (threshold is < AutoCleanupPolicy.MinThreshold or > AutoCleanupPolicy.MaxThreshold ||
            cooldown is < AutoCleanupPolicy.MinCooldownMinutes or > AutoCleanupPolicy.MaxCooldownMinutes || parent <= 1)
            throw new ArgumentException("Параметры автоочистки вне допустимого диапазона.");
        string dir = HelperPathGuard.ValidateDataDirectory(Required("--data-dir"));
        string marker = HelperPathGuard.ResolveSafeMarkerPath(dir, Required("--marker"));
        List<string>? targets;
        try
        {
            string json = Encoding.UTF8.GetString(Convert.FromBase64String(Required("--targets")));
            targets = JsonSerializer.Deserialize(json, HelperJsonContext.Default.ListString);
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        { throw new ArgumentException("Некорректный список процессов.", ex); }
        var config = new AutoCleanupConfiguration(threshold, cooldown, targets ?? []);
        if (!config.IsValid) throw new ArgumentException("Недопустимый список процессов.");
        return new(HelperCommandMode.AutoClean, pipe, Threshold: threshold, CooldownMinutes: cooldown,
            ParentPid: parent, ParentTicks: Ticks("--parent-ticks"), MarkerPath: marker, Targets: targets);
    }

    public static async Task<int> ExecuteAsync(string[] args, CancellationToken cancellationToken = default)
    {
        try
        {
            var command = Parse(args);
            using var pipe = await HelperReportChannel.ConnectAsync(command.PipeName, cancellationToken).ConfigureAwait(false);
            HelperReport report;
            try
            {
                using var linux = OperatingSystem.IsLinux()
                    ? new LinuxPrivilege(command.Mode == HelperCommandMode.AutoClean ? command.ParentPid : command.Pid) : null;
                if (command.Mode == HelperCommandMode.AutoClean)
                {
                    await AutomaticCleanup.RunAsync(command, pipe, linux, cancellationToken).ConfigureAwait(false);
                    return 0;
                }
                report = OperatingSystem.IsLinux() && linux is not null
                    ? await linux.TrimAsync(command.Pid, command.StartTicks).ConfigureAwait(false)
                    : OperatingSystem.IsWindows() ? WindowsCleanupExecutor.TrimProcess(command.Pid, command.StartTicks)
                    : throw new PlatformNotSupportedException();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report = new(false, ex.Message, [new CleanupStep("MemPulse.Helper", false, ex.Message)], DateTimeOffset.UtcNow);
            }
            await HelperReportChannel.SendAsync(pipe, report, cancellationToken).ConfigureAwait(false);
            return report.Success ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Ошибка помощника: " + ex.Message);
            return 1;
        }
    }
}

internal static class Program
{
    public static Task<int> Main(string[] args) => HelperCli.ExecuteAsync(args);
}
