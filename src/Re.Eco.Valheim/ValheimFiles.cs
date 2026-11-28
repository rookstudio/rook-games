using System.Security.Cryptography;
using System.Text.Json;

namespace Re.Eco.Valheim;

/// <summary>Small durable-file primitives shared by loader and profile state: hashing, atomic
/// replacement and safe relative-path checks.</summary>
internal static class ValheimFiles
{
    internal static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>The SHA-256 of a file's current bytes, as lowercase hexadecimal.</summary>
    internal static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>The SHA-256 of in-memory bytes, as lowercase hexadecimal.</summary>
    internal static string Sha256(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Writes a file through a same-directory temporary file and an overwriting move.</summary>
    internal static void WriteAtomic(string path, ReadOnlySpan<byte> bytes)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("n");
        try
        {
            File.WriteAllBytes(temporary, bytes.ToArray());
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    /// <summary>Serializes one value with the shared JSON options and writes it atomically.</summary>
    internal static void WriteJsonAtomic<T>(string path, T value) =>
        WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions));

    /// <summary>Writes a file through a same-directory temporary file and an overwriting move.</summary>
    internal static async Task WriteAtomicAsync(
        string path,
        ReadOnlyMemory<byte> bytes,
        CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("n");
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes.ToArray(), ct).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    /// <summary>Serializes one value with the shared JSON options and writes it atomically.</summary>
    internal static Task WriteJsonAtomicAsync<T>(
        string path,
        T value,
        CancellationToken ct) =>
        WriteAtomicAsync(
            path,
            JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions),
            ct);

    /// <summary>Reads one JSON document, returning the default when the file is absent.</summary>
    internal static T? ReadJson<T>(string path)
    {
        if (!File.Exists(path))
            return default;
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions);
    }

    /// <summary>Whether a slash-separated path stays inside its root.</summary>
    internal static bool IsSafeRelative(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        var normalized = path.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Contains(':'))
            return false;
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length > 0
            && segments.All(segment => segment is not "." and not "..");
    }

    /// <summary>Combines a root and a relative path only when the result stays under the root.</summary>
    internal static string CombineChecked(string root, string relative)
    {
        if (!IsSafeRelative(relative))
            throw new InvalidDataException($"Refusing unsafe path '{relative}'.");
        var full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))
            + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException($"Path '{relative}' escapes '{root}'.");
        return full;
    }
}
