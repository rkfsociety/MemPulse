using System.Text.Json;
using System.Text.Json.Serialization;
using System.IO.Pipes;
using System.Security.Principal;

namespace MemPulse.Core.Helper;

public sealed record HelperReport(
    bool Success,
    string Message,
    IReadOnlyList<CleanupStep> Steps,
    DateTimeOffset TimestampUtc)
{
    public ulong? UsedBeforeBytes { get; init; }
    public ulong? UsedAfterBytes { get; init; }
}

public sealed record AutoCleanupConfiguration(int Threshold, int CooldownMinutes, IReadOnlyList<string> Targets)
{
    public bool IsValid => Threshold is >= AutoCleanupPolicy.MinThreshold and <= AutoCleanupPolicy.MaxThreshold &&
        CooldownMinutes is >= AutoCleanupPolicy.MinCooldownMinutes and <= AutoCleanupPolicy.MaxCooldownMinutes &&
        Targets is { Count: > 0 and <= 32 } && Targets.All(n => !string.IsNullOrWhiteSpace(n) &&
            n.Length <= 96 && !n.Any(char.IsControl));
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(HelperReport))]
[JsonSerializable(typeof(List<string>))]
public sealed partial class HelperJsonContext : JsonSerializerContext
{
}

/// <summary>Per-operation reports and bounded configuration updates over a local pipe.</summary>
public static class HelperReportChannel
{
    public static string CreateName() => "mempulse-" + Guid.NewGuid().ToString("N");

    public static bool IsValidName(string? name) =>
        name is { Length: 41 } && name.StartsWith("mempulse-", StringComparison.Ordinal) &&
        name.AsSpan(9).IndexOfAnyExcept("0123456789abcdef") < 0;

    public static NamedPipeServerStream CreateServer(string name)
    {
        if (!IsValidName(name)) throw new ArgumentException("Недопустимое имя канала.", nameof(name));
        return new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 65536, 65536);
    }

    public static async Task<NamedPipeClientStream> ConnectAsync(string name, CancellationToken token)
    {
        if (!IsValidName(name)) throw new ArgumentException("Недопустимое имя канала.", nameof(name));
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Anonymous);
        try
        {
            await pipe.ConnectAsync(10000, token).ConfigureAwait(false);
            return pipe;
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    public static async Task SendAsync(Stream pipe, HelperReport report, CancellationToken token)
    {
        // JSON is compact and escaped, so each report occupies one line.
        string json = JsonSerializer.Serialize(report, HelperJsonContext.Default.HelperReport)
            .Replace("\r", "").Replace("\n", "");
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(json + "\n");
        await pipe.WriteAsync(bytes, token).ConfigureAwait(false);
    }

    public static async Task<HelperReport?> ReadAsync(Stream pipe, CancellationToken token)
    {
        byte[]? line = await ReadLineAsync(pipe, token).ConfigureAwait(false);
        return line is null ? null : JsonSerializer.Deserialize(line, HelperJsonContext.Default.HelperReport);
    }

    public static async Task SendConfigurationAsync(Stream pipe, AutoCleanupConfiguration config, CancellationToken token)
    {
        if (!config.IsValid) throw new ArgumentException("Недопустимая конфигурация автоочистки.");
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(config) + "\n");
        await pipe.WriteAsync(bytes, token).ConfigureAwait(false);
    }

    public static async Task<AutoCleanupConfiguration?> ReadConfigurationAsync(Stream pipe, CancellationToken token)
    {
        byte[]? line = await ReadLineAsync(pipe, token).ConfigureAwait(false);
        if (line is null) return null;
        var config = JsonSerializer.Deserialize<AutoCleanupConfiguration>(line);
        return config?.IsValid == true ? config : throw new InvalidDataException("Недопустимая конфигурация автоочистки.");
    }

    private static async Task<byte[]?> ReadLineAsync(Stream pipe, CancellationToken token)
    {
        // Limit the line length even if another local process connects first.
        using var buffer = new MemoryStream();
        byte[] one = new byte[1];
        while (buffer.Length < 64 * 1024)
        {
            int count = await pipe.ReadAsync(one, token).ConfigureAwait(false);
            if (count == 0) return null;
            if (one[0] == '\n')
                return buffer.ToArray();
            buffer.WriteByte(one[0]);
        }
        throw new InvalidDataException("Отчёт помощника превышает допустимый размер.");
    }
}
