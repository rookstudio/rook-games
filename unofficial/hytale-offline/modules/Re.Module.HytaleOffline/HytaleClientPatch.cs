using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace Re.Module.HytaleOffline;

/// <summary>What the local patch files say about one client executable.</summary>
internal sealed record HytaleClientPatchState(
    bool Patched,
    bool BackupPresent,
    string BackupPath,
    string FlagPath);

/// <summary>The result of one patch attempt.</summary>
internal sealed record HytaleClientPatchResult(
    bool AlreadyPatched,
    int Replacements,
    string BackupPath,
    string FlagPath);

/// <summary>Rewrites the stock client's authentication endpoints to the loopback test server.
/// The original executable is kept beside it; no patch is applied without an explicit consent
/// flag in the command layer.</summary>
internal static class HytaleClientPatch
{
    public const int DefaultPort = 8443;
    private const int SplitAt = 4;
    private const string OriginalDomain = "hytale.com";
    private const string BackupSuffix = ".hytale-offline.original";
    private const string FlagSuffix = ".hytale-offline.patched";

    private static (string Old, string New)[] FullServiceUrls(int port) =>
    [
        ("https://tools.hytale.com", $"https://{TargetDomain(port)}"),
        ("https://sessions.hytale.com", $"https://{TargetDomain(port)}"),
        ("https://account-data.hytale.com", $"https://{TargetDomain(port)}"),
        ("https://telemetry.hytale.com", $"https://{TargetDomain(port)}"),
        ("https://api.hytale.com", $"https://{TargetDomain(port)}"),
        ("https://liveconfig.hytale.com", $"https://{TargetDomain(port)}"),
        ("https://server-discovery.hytale.com", $"https://{TargetDomain(port)}"),
        ("https://social.hytale.com", $"https://{TargetDomain(port)}"),
        ("wss://socket-gateway.hytale.com", $"wss://{TargetDomain(port)}"),
    ];

    private static readonly (string Old, string New)[] ServicePrefixes =
    [
        ("https://tools.", "https://127."),
        ("https://sessions.", "https://127."),
        ("https://account-data.", "https://127."),
        ("https://telemetry.", "https://127."),
        ("https://api.", "https://127."),
        ("https://liveconfig.", "https://127."),
        ("https://server-discovery.", "https://127."),
        ("https://social.", "https://127."),
        ("wss://socket-gateway.", "wss://127."),
    ];

    private const string OldSentry =
        "https://ca900df42fcf57d4dd8401a86ddd7da2@sentry.hytale.com/2";

    public static string TargetDomain(int port = DefaultPort)
    {
        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port));
        return $"127.0.0.1:{port}";
    }

    public static string BackupPath(string clientPath) => clientPath + BackupSuffix;

    public static string FlagPath(string clientPath) => clientPath + FlagSuffix;

    public static HytaleClientPatchState Inspect(
        string clientPath,
        int port = DefaultPort)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientPath);
        var flag = FlagPath(clientPath);
        var recorded = File.Exists(flag) ? RecordedPort(flag) : null;
        var patched = File.Exists(flag)
            && File.Exists(clientPath)
            && (recorded is null || recorded == port)
            && ContainsTarget(File.ReadAllBytes(clientPath), port);
        return new HytaleClientPatchState(
            patched,
            File.Exists(BackupPath(clientPath)),
            BackupPath(clientPath),
            flag);
    }

    public static HytaleClientPatchResult Patch(
        string clientPath,
        int port = DefaultPort)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientPath);
        if (!File.Exists(clientPath))
            throw new HytaleOfflineException(
                $"The Hytale client was not found at '{clientPath}'.");

        var flag = FlagPath(clientPath);
        var backup = BackupPath(clientPath);
        var originalMode = OperatingSystem.IsWindows()
            ? (UnixFileMode?)null
            : File.GetUnixFileMode(clientPath);

        var data = File.ReadAllBytes(clientPath);
        if (File.Exists(flag))
        {
            var recorded = RecordedPort(flag);
            if (recorded is { } other && other != port)
            {
                throw new HytaleOfflineException(
                    $"The client is patched for loopback port {other}, but the local module is "
                    + $"configured for {port}. Restore the original client before changing the "
                    + "port, then patch again.");
            }
            if (ContainsTarget(data, port))
                return new HytaleClientPatchResult(true, 0, backup, flag);
            throw new HytaleOfflineException(
                "The client changed after it was patched: the marker exists but the loopback "
                + "endpoint does not. Restore the original client before patching the new build, "
                + "or remove the marker and backup deliberately.");
        }

        if (ContainsLoopback(data))
        {
            throw new HytaleOfflineException(
                "The client already points at a loopback authentication endpoint, but this module "
                + "has no original backup for it. Restore it with the tool that patched it first.");
        }

        if (!File.Exists(backup))
            File.Copy(clientPath, backup);

        var replacements = PatchBytes(data, port);
        if (replacements == 0 || !ContainsTarget(data, port))
        {
            throw new HytaleOfflineException(
                "This Hytale client build does not expose the length-prefixed authentication "
                + "strings the local test server needs. The client was not changed.");
        }

        var temporary = clientPath + ".hytale-offline.tmp";
        try
        {
            File.WriteAllBytes(temporary, data);
            if (!OperatingSystem.IsWindows() && originalMode is { } mode)
                File.SetUnixFileMode(temporary, mode);
            File.Move(temporary, clientPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }

        if (!OperatingSystem.IsWindows() && originalMode is { } restored)
            File.SetUnixFileMode(clientPath, restored);

        File.WriteAllText(
            flag,
            JsonSerializer.Serialize(new
            {
                targetDomain = TargetDomain(port),
                port,
                patchedAt = DateTimeOffset.UtcNow,
                originalDomain = OriginalDomain,
                replacements,
            }));
        return new HytaleClientPatchResult(false, replacements, backup, flag);
    }

    private static int? RecordedPort(string flagPath)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(flagPath));
            var root = document.RootElement;
            if (root.TryGetProperty("port", out var port)
                && port.TryGetInt32(out var number))
            {
                return number;
            }
            if (root.TryGetProperty("targetDomain", out var domain)
                && domain.ValueKind == JsonValueKind.String)
            {
                var value = domain.GetString();
                var colon = value?.LastIndexOf(':') ?? -1;
                return colon > 0
                    && int.TryParse(value![(colon + 1)..], out number)
                    ? number
                    : null;
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        return null;
    }

    public static bool Restore(string clientPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientPath);
        var backup = BackupPath(clientPath);
        if (!File.Exists(backup))
        {
            var flagPath = FlagPath(clientPath);
            if (File.Exists(flagPath) && File.Exists(clientPath)
                && !ContainsLoopback(File.ReadAllBytes(clientPath)))
            {
                File.Delete(flagPath);
            }
            return false;
        }

        var mode = OperatingSystem.IsWindows()
            ? (UnixFileMode?)null
            : File.GetUnixFileMode(backup);
        File.Copy(backup, clientPath, overwrite: true);
        if (!OperatingSystem.IsWindows() && mode is { } restored)
            File.SetUnixFileMode(clientPath, restored);
        File.Delete(backup);
        var flag = FlagPath(clientPath);
        if (File.Exists(flag))
            File.Delete(flag);
        return true;
    }

    internal static bool ContainsTarget(
        ReadOnlySpan<byte> data,
        int port = DefaultPort)
    {
        var domain = TargetDomain(port);
        var suffix = Encoding.UTF8.GetBytes(domain[SplitAt..]);
        var prefix = Encoding.UTF8.GetBytes("https://127.");
        return ContainsLengthPrefixed(data, suffix)
            || ContainsFrozen(data, domain[SplitAt..])
            || ContainsLengthPrefixed(data, prefix);
    }

    internal static bool ContainsLoopback(ReadOnlySpan<byte> data)
    {
        var prefix = Encoding.UTF8.GetBytes("https://127.");
        var suffix = Encoding.UTF8.GetBytes("0.0.1:");
        return ContainsLengthPrefixed(data, prefix)
            || ContainsFrozen(data, "127.0.0.1:")
            || ContainsLengthPrefixed(data, suffix)
            || ContainsFrozen(data, "0.0.1:")
            || ContainsFrozen(data, "0.0.1:8443");
    }

    private static int PatchBytes(byte[] data, int port)
    {
        var count = 0;
        var domain = TargetDomain(port);
        count += ReplaceLengthPrefixed(data, OriginalDomain, domain[SplitAt..]);
        count += ReplaceFrozen(data, OriginalDomain, domain[SplitAt..]);
        foreach (var (oldValue, newValue) in FullServiceUrls(port))
        {
            count += ReplaceLengthPrefixed(data, oldValue, newValue);
            count += ReplaceFrozen(data, oldValue, newValue);
        }
        foreach (var (oldValue, newValue) in ServicePrefixes)
        {
            count += ReplaceLengthPrefixed(data, oldValue, newValue);
            count += ReplaceFrozen(data, oldValue, newValue);
        }
        var sentry = $"https://t@{domain}/2";
        count += ReplaceLengthPrefixed(data, OldSentry, sentry);
        count += ReplaceFrozen(data, OldSentry, sentry);
        return count;
    }

    private static int ReplaceLengthPrefixed(byte[] data, string oldValue, string newValue)
    {
        if (newValue.Length > oldValue.Length || oldValue.Length > byte.MaxValue)
            return 0;

        var oldPattern = LengthPrefixed(oldValue);
        var newPattern = LengthPrefixed(newValue);
        var positions = FindAll(data, oldPattern);
        foreach (var position in positions)
        {
            var copy = Math.Min(oldPattern.Length, newPattern.Length);
            newPattern.AsSpan(0, copy).CopyTo(data.AsSpan(position, copy));
            data.AsSpan(position + copy, oldPattern.Length - copy).Clear();
        }
        return positions.Count;
    }

    private static int ReplaceFrozen(byte[] data, string oldValue, string newValue)
    {
        if (newValue.Length > oldValue.Length)
            return 0;

        var oldPattern = FrozenPattern(oldValue);
        var newUtf16 = Encoding.Unicode.GetBytes(newValue);
        var positions = FindAll(data, oldPattern);
        foreach (var position in positions)
        {
            BinaryPrimitives.WriteInt32LittleEndian(
                data.AsSpan(position, sizeof(int)),
                newValue.Length);
            var payload = data.AsSpan(position + sizeof(int), oldValue.Length * 2 - 1);
            payload.Clear();
            var writable = newValue.Length == oldValue.Length
                ? newUtf16.Length - 1
                : newUtf16.Length;
            newUtf16.AsSpan(0, writable).CopyTo(payload);
        }
        return positions.Count;
    }

    private static bool ContainsLengthPrefixed(ReadOnlySpan<byte> data, ReadOnlySpan<byte> value)
    {
        var plain = Encoding.UTF8.GetString(value);
        return FindAll(data, LengthPrefixed(plain)).Count > 0;
    }

    private static bool ContainsFrozen(ReadOnlySpan<byte> data, string value) =>
        FindAll(data, FrozenPattern(value)).Count > 0;

    private static byte[] LengthPrefixed(string value)
    {
        var result = new byte[sizeof(int) + value.Length * 2];
        result[0] = checked((byte)value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            result[sizeof(int) + index * 2] = (byte)value[index];
            result[sizeof(int) + index * 2 + 1] = 0;
        }
        return result;
    }

    private static byte[] FrozenPattern(string value)
    {
        var utf16 = Encoding.Unicode.GetBytes(value);
        var result = new byte[sizeof(int) + utf16.Length - 1];
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(0, sizeof(int)), value.Length);
        utf16.AsSpan(0, utf16.Length - 1).CopyTo(result.AsSpan(sizeof(int)));
        return result;
    }

    private static List<int> FindAll(ReadOnlySpan<byte> data, ReadOnlySpan<byte> pattern)
    {
        var positions = new List<int>();
        if (pattern.Length == 0 || data.Length < pattern.Length)
            return positions;
        for (var index = 0; index <= data.Length - pattern.Length; index++)
        {
            if (data.Slice(index, pattern.Length).SequenceEqual(pattern))
                positions.Add(index);
        }
        return positions;
    }
}

/// <summary>A user-facing refusal from the unofficial Hytale launch path.</summary>
public sealed class HytaleOfflineException(string message, Exception? inner = null)
    : Exception(message, inner);
