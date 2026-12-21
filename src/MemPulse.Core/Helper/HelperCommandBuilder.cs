using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MemPulse.Core.Helper;

public static class HelperCommandBuilder
{
    public static IReadOnlyList<string> BuildTrimArgs(int pid, ulong identity, string pipeName) =>
    [
        "--trim-process", pid.ToString(CultureInfo.InvariantCulture),
        "--start-ticks", identity.ToString(CultureInfo.InvariantCulture), "--pipe", pipeName
    ];

    public static IReadOnlyList<string> BuildAutoCleanArgs(
        int threshold, int cooldownMinutes, int parentPid, ulong parentTicks,
        string dataDirectory, string markerPath, IEnumerable<string> targets, string pipeName)
    {
        var names = AutoCleanupPolicy.NormalizeTargets(targets);
        string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(names, HelperJsonContext.Default.ListString)));
        return
        [
            "--auto-clean", "--threshold", threshold.ToString(CultureInfo.InvariantCulture),
            "--cooldown", cooldownMinutes.ToString(CultureInfo.InvariantCulture),
            "--parent-pid", parentPid.ToString(CultureInfo.InvariantCulture),
            "--parent-ticks", parentTicks.ToString(CultureInfo.InvariantCulture),
            "--data-dir", dataDirectory, "--marker", markerPath, "--targets", encoded, "--pipe", pipeName
        ];
    }
}
