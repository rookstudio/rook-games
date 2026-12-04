using System.Text.Json;
using Re.GameKit;

namespace Re.Eco.Valheim;

/// <summary>Small durable-file primitives shared by loader and profile state: hashing, atomic
/// replacement and safe relative-path checks.</summary>
internal static class ValheimFiles
{
    internal static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>The SHA-256 of a file's current bytes, as lowercase hexadecimal.</summary>
    internal static string Sha256(string path) => AtomicFile.Sha256File(path);

    /// <summary>The SHA-256 of in-memory bytes, as lowercase hexadecimal.</summary>
    internal static string Sha256(ReadOnlySpan<byte> bytes) => AtomicFile.Sha256(bytes);

    /// <summary>Writes a file through a same-directory temporary file and an overwriting move.</summary>
    internal static void WriteAtomic(string path, ReadOnlySpan<byte> bytes) =>
        AtomicFile.Write(path, bytes);

    /// <summary>Serializes one value with the shared JSON options and writes it atomically.</summary>
    internal static void WriteJsonAtomic<T>(string path, T value) =>
        AtomicFile.WriteJson(path, value, JsonOptions);

    /// <summary>Writes a file through a same-directory temporary file and an overwriting move.</summary>
    internal static Task WriteAtomicAsync(
        string path,
        ReadOnlyMemory<byte> bytes,
        CancellationToken ct) => AtomicFile.WriteAsync(path, bytes, ct: ct);

    /// <summary>Serializes one value with the shared JSON options and writes it atomically.</summary>
    internal static Task WriteJsonAtomicAsync<T>(
        string path,
        T value,
        CancellationToken ct) =>
        AtomicFile.WriteJsonAsync(path, value, JsonOptions, ct: ct);

    /// <summary>Reads one JSON document, returning the default when the file is absent.</summary>
    internal static T? ReadJson<T>(string path) => AtomicFile.ReadJson<T>(path, JsonOptions);

    /// <summary>Whether a slash-separated path stays inside its root.</summary>
    internal static bool IsSafeRelative(string path) => PathSafety.TryRelative(path, out _);

    /// <summary>Combines a root and a relative path only when the result stays under the root.</summary>
    internal static string CombineChecked(string root, string relative)
    {
        try
        {
            return PathSafety.CombineWithin(root, relative);
        }
        catch (PathSafetyException exception)
        {
            throw new InvalidDataException(exception.Message, exception);
        }
    }
}
