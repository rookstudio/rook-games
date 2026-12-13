using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Robust.LoaderApi;

namespace Re.Eco.SS14;

/// <summary>The built-in engine host. It performs the same work as the upstream
/// <c>SS14.Loader</c> process: verify the engine archive signature, load <c>Robust.Client</c> from
/// the archive, mount the content database and any overlay zip, then invoke the engine's
/// <see cref="ILoaderEntryPoint"/>. Running inside a dedicated <c>rl ss14 client</c> process means
/// the launcher's self-contained runtime is the engine runtime; no installed .NET or official
/// launcher is required.</summary>
public static class SS14InProcessLoader
{
    private const string ClientAssembly = "Robust.Client";

    /// <summary>Runs one engine session and returns the truthful exit result.</summary>
    public static async Task<SS14ClientResult> RunAsync(
        SS14ClientRun run,
        Action<Uri, string>? redial = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (!File.Exists(run.EnginePath))
        {
            return new SS14ClientResult(
                1, $"The Robust engine archive '{run.EnginePath}' is missing.");
        }
        if (!await SS14Signatures.VerifyFileAsync(
                run.EnginePath, run.Signature, run.PublicKeyPem, ct).ConfigureAwait(false))
        {
            return new SS14ClientResult(
                1, "The Robust engine archive does not match its published signature.");
        }

        Directory.CreateDirectory(run.NativeDirectory);
        using var engineArchive = ZipFile.OpenRead(run.EnginePath);
        var engineFiles = new ZipFileApi(engineArchive);
        ContentDbFileApi? content = null;
        ZipFileApi? overlay = null;
        Func<AssemblyLoadContext, AssemblyName, Assembly?>? resolving = null;
        Func<Assembly, string, IntPtr>? native = null;
        try
        {
            content = new ContentDbFileApi(run.ContentDatabase, run.ContentVersion);
            var mounts = new List<ApiMount> { new(content, "/") };
            if (!string.IsNullOrWhiteSpace(run.OverlayZip))
            {
                overlay = new ZipFileApi(ZipFile.OpenRead(run.OverlayZip), prefix: "");
                mounts.Insert(0, new ApiMount(overlay, "/"));
            }

            resolving = (_, name) => TryLoadAssembly(engineFiles, name.Name);
            native = (_, name) => TryLoadNative(engineArchive, run.NativeDirectory, name);
            AssemblyLoadContext.Default.Resolving += resolving;
            AssemblyLoadContext.Default.ResolvingUnmanagedDll += native;

            var client = TryLoadAssembly(engineFiles, ClientAssembly)
                ?? throw new SS14Exception(
                    "ss14.engine-invalid",
                    "The engine archive does not contain Robust.Client.dll.");
            var attribute = client.GetCustomAttribute<LoaderEntryPointAttribute>()
                ?? throw new SS14Exception(
                    "ss14.engine-invalid",
                    "Robust.Client does not declare a loader entry point.");
            if (Activator.CreateInstance(attribute.LoaderEntryPointType) is not ILoaderEntryPoint entry)
            {
                throw new SS14Exception(
                    "ss14.engine-invalid",
                    "The engine loader entry point does not implement ILoaderEntryPoint.");
            }

            SQLitePCL.Batteries_V2.Init();
            entry.Main(new MainArgs(
                [.. run.EngineArguments],
                engineFiles,
                redial is null ? null : new RedialBridge(redial),
                mounts));
            return new SS14ClientResult(0, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new SS14ClientResult(1, exception.Message);
        }
        finally
        {
            if (resolving is not null)
                AssemblyLoadContext.Default.Resolving -= resolving;
            if (native is not null)
                AssemblyLoadContext.Default.ResolvingUnmanagedDll -= native;
            overlay?.Dispose();
            content?.Dispose();
            engineFiles.Dispose();
        }
    }

    private static Assembly? TryLoadAssembly(ZipFileApi files, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        if (!files.TryOpen(name + ".dll", out var assembly))
            return null;
        Stream? pdb = files.TryOpen(name + ".pdb", out var symbols) ? symbols : null;
        try
        {
            return AssemblyLoadContext.Default.LoadFromStream(assembly, pdb);
        }
        finally
        {
            assembly.Dispose();
            pdb?.Dispose();
        }
    }

    private static IntPtr TryLoadNative(
        ZipArchive archive, string nativeDirectory, string name)
    {
        var candidate = Path.Combine(nativeDirectory, name);
        if (File.Exists(candidate))
        {
            if (NativeLibrary.TryLoad(candidate, out var cached))
                return cached;
            Console.Error.WriteLine($"[rook] native-load-failed name={name} reason=load");
        }

        var entry = FindNative(archive, name);
        if (entry is null)
            return IntPtr.Zero;
        var target = Path.Combine(nativeDirectory, Path.GetFileName(entry.FullName));
        try
        {
            if (!File.Exists(target))
            {
                Directory.CreateDirectory(nativeDirectory);
                entry.ExtractToFile(target, overwrite: true);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            Console.Error.WriteLine(
                $"[rook] native-load-failed name={name} reason=extract {exception.Message}");
            return IntPtr.Zero;
        }
        if (NativeLibrary.TryLoad(target, out var loaded))
            return loaded;
        Console.Error.WriteLine($"[rook] native-load-failed name={name} reason=load");
        return IntPtr.Zero;
    }

    private static ZipArchiveEntry? FindNative(ZipArchive archive, string name)
    {
        var candidates = new[]
        {
            name,
            "lib" + name,
            name + ".so",
            "lib" + name + ".so",
            name + ".dylib",
            "lib" + name + ".dylib",
            name + ".dll",
        };
        foreach (var candidate in candidates)
        {
            var direct = archive.GetEntry(candidate);
            if (direct is not null)
                return direct;
            var match = archive.Entries.FirstOrDefault(entry =>
                entry.Name.Length > 0
                && string.Equals(entry.Name, candidate, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                return match;
        }
        return archive.Entries.FirstOrDefault(entry =>
            entry.FullName.Contains("/native/", StringComparison.Ordinal)
            && string.Equals(
                Path.GetFileNameWithoutExtension(entry.Name),
                Path.GetFileNameWithoutExtension(name),
                StringComparison.OrdinalIgnoreCase));
    }
}
