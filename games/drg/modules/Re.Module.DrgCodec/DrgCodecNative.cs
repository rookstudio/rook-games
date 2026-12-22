using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using UAssetAPI;

namespace Re.Module.DrgCodec;

/// <summary>Extracts and resolves UAssetAPI's native repak library from the module cache. The
/// launcher's installation tree is read-only and content-addressed, so the codec keeps the
/// library under its injected cache directory and installs an explicit import resolver.</summary>
internal static class DrgCodecNative
{
    private const string LibraryName = "repak_bind";
    private static readonly object Gate = new();
    private static IntPtr _handle;
    private static bool _resolverInstalled;

    /// <summary>Extracts or verifies the native library under <paramref name="cacheRoot"/> and
    /// loads it lazily before the first UAssetAPI pak operation.</summary>
    public static void Ensure(string cacheRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRoot);
        lock (Gate)
        {
            try
            {
                Load(cacheRoot);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                throw new InvalidOperationException(
                    "The DRG pak codec native library could not be prepared.", exception);
            }
        }
    }

    private static void Load(string cacheRoot)
    {
        var assembly = typeof(PakBuilder).Assembly;
        var fileName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? "repak_bind.dll"
            : "repak_bind.so";
        var resourceName = "UAssetAPI." + fileName + ".gz";
        var directory = Path.GetFullPath(cacheRoot);
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, fileName);
        var bytes = ReadResource(assembly, resourceName);
        WriteIfChanged(target, bytes);
        if (!_resolverInstalled)
        {
            try
            {
                NativeLibrary.SetDllImportResolver(assembly, Resolve);
                _resolverInstalled = true;
            }
            catch (InvalidOperationException)
            {
                // Another contribution installed a resolver first. Loading the extracted path
                // below still proves the library is usable; when our resolver is installed it
                // returns the handle loaded here.
            }
        }
        _handle = NativeLibrary.Load(target);
    }

    private static IntPtr Resolve(
        string name,
        Assembly assembly,
        DllImportSearchPath? searchPath)
    {
        if (!string.Equals(name, LibraryName, StringComparison.Ordinal)
            && !string.Equals(name, "lib" + LibraryName, StringComparison.Ordinal))
        {
            return IntPtr.Zero;
        }
        var handle = _handle;
        if (handle == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                "The repak native library has not been extracted.");
        }
        return handle;
    }

    private static byte[] ReadResource(Assembly assembly, string resourceName)
    {
        using var resource = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"UAssetAPI does not embed '{resourceName}'; the DRG pak codec cannot run.");
        using var memory = new MemoryStream();
        using (var gzip = new GZipStream(resource, CompressionMode.Decompress))
            gzip.CopyTo(memory);
        return memory.ToArray();
    }

    private static void WriteIfChanged(string path, byte[] bytes)
    {
        if (File.Exists(path) && new FileInfo(path).Length == bytes.Length)
        {
            byte[] existing;
            try
            {
                existing = File.ReadAllBytes(path);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                existing = [];
            }
            if (existing.AsSpan().SequenceEqual(bytes))
                return;
        }
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("The repak cache path has no directory.");
        Directory.CreateDirectory(directory);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("n");
        try
        {
            using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
            }
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort cleanup of a failed temporary file.
        }
    }
}
