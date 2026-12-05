using System.IO.Compression;
using System.Runtime.InteropServices;
using UAssetAPI;

namespace Re.Eco.Drg;

/// <summary>UAssetAPI's pak reader/writer is a thin P/Invoke over the MIT <c>repak</c> native
/// library, shipped as a gzip resource. The launcher runs modules from a content-addressed,
/// read-only extraction directory, so UAssetAPI's own extraction-to-base-directory fallback cannot
/// work. This helper extracts the library once beside the module assembly (or into the launcher
/// cache) and resolves the import explicitly.</summary>
internal static class DrgNative
{
    private const string LibraryName = "repak_bind";
    private static readonly object Gate = new();
    private static bool _ready;
    private static string? _path;

    /// <summary>Extracts and resolves repak before the first UAssetAPI pak call.</summary>
    public static void Ensure()
    {
        lock (Gate)
        {
            if (_ready)
                return;
            var assembly = typeof(PakBuilder).Assembly;
            var fileName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? "repak_bind.dll"
                : "repak_bind.so";
            var resourceName = "UAssetAPI." + fileName + ".gz";
            var location = assembly.Location;
            var moduleDirectory = string.IsNullOrWhiteSpace(location)
                ? AppContext.BaseDirectory
                : Path.GetDirectoryName(location)!;
            var besideModule = Path.Combine(moduleDirectory, fileName);
            var cache = Path.Combine(
                Path.GetTempPath(), "rook-drg-native-" + Environment.ProcessId, fileName);
            var target = Extract(assembly, resourceName, besideModule, cache);
            _path = target;
            try
            {
                NativeLibrary.SetDllImportResolver(assembly, Resolve);
            }
            catch (InvalidOperationException)
            {
                // Another contribution already installed a resolver. Loading the exact path below
                // still proves the library is usable; the default search finds the module copy.
            }
            NativeLibrary.Load(target);
            _ready = true;
        }
    }

    private static IntPtr Resolve(string name, System.Reflection.Assembly assembly, DllImportSearchPath? path)
    {
        if (!string.Equals(name, LibraryName, StringComparison.Ordinal)
            && !string.Equals(name, "lib" + LibraryName, StringComparison.Ordinal))
        {
            return IntPtr.Zero;
        }
        return NativeLibrary.Load(_path ?? throw new InvalidOperationException(
            "The repak native library has not been extracted."));
    }

    private static string Extract(
        System.Reflection.Assembly assembly,
        string resourceName,
        string besideModule,
        string cache)
    {
        if (File.Exists(besideModule) && new FileInfo(besideModule).Length > 0)
            return besideModule;
        using var resource = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"UAssetAPI does not embed '{resourceName}'; this game integration cannot read paks.");
        using var memory = new MemoryStream();
        using (var gzip = new GZipStream(resource, CompressionMode.Decompress))
            gzip.CopyTo(memory);
        var bytes = memory.ToArray();
        try
        {
            WriteAtomic(besideModule, bytes);
            return besideModule;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            WriteAtomic(cache, bytes);
            return cache;
        }
    }

    private static void WriteAtomic(string path, byte[] bytes)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("n");
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Best effort.
            }
            throw;
        }
    }
}
