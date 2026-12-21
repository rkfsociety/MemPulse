using System.Diagnostics;
using System.Globalization;

namespace MemPulse.Core.Platform.Linux;

/// <summary>Reads EWMH on X11. Unknown sessions are treated as busy for automatic cleanup.</summary>
public sealed class LinuxFullscreenDetector : IFullscreenDetector
{
    public bool IsForegroundFullscreen()
    {
        if (!OperatingSystem.IsLinux() ||
            string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
            return true;

        string? active = Query("-root", "_NET_ACTIVE_WINDOW");
        if (!TryParseActiveWindow(active, out string window)) return true;
        if (window == "0x0") return false;
        string? state = Query("-id", window, "_NET_WM_STATE");
        return state is null || state.Contains("_NET_WM_STATE_FULLSCREEN", StringComparison.Ordinal) ||
            (!state.Contains("=", StringComparison.Ordinal) && !state.Contains("not found", StringComparison.OrdinalIgnoreCase));
    }

    public static bool TryParseActiveWindow(string? text, out string window)
    {
        window = "";
        if (text is null || !text.StartsWith("_NET_ACTIVE_WINDOW(WINDOW)", StringComparison.Ordinal)) return false;
        int index = text.IndexOf("0x", StringComparison.Ordinal);
        if (index < 0) return false;
        var value = text.AsSpan(index + 2).Trim();
        if (!uint.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint id)) return false;
        window = "0x" + id.ToString("x", CultureInfo.InvariantCulture);
        return true;
    }

    private static string? Query(params string[] args)
    {
        const string executable = "/usr/bin/xprop";
        if (!File.Exists(executable)) return null;
        try
        {
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (string arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(750))
            {
                process.Kill();
                return null;
            }
            return process.ExitCode == 0 ? output.GetAwaiter().GetResult().Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}
