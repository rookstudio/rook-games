using System.Text;
using Re.Abi;
using Re.Eco.Drg;
using Re.GameKit;

namespace Re.Module.DrgMint;

/// <summary>The contract handler the separate Mint module contributes to the DRG integration
/// point. Every reply is bounded strict JSON; exported files and edited assets are resolved
/// through <see cref="ExtensionOperationScope.Current"/> when a guest caller is active.</summary>
internal static class DrgMintContract
{
    internal const string ProviderId = "drg-mint";
    internal const string ProviderVersion = "0.1.0-pre";
    internal const string RuntimeFileName = "x3daudio1_7.dll";

    private static readonly Lazy<byte[]> LazyDescriptor = new(
        CreateDescriptorBytes,
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<string> LazyDescriptorText = new(
        () => Encoding.UTF8.GetString(DescriptorBytes),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly IReadOnlyDictionary<string, Action<string>> Patchers =
        new Dictionary<string, Action<string>>(StringComparer.Ordinal)
        {
            [DrgMintPatches.PatchPlayerControllerBase] =
                DrgAssetPatcher.PatchPlayerControllerBase,
            [DrgMintPatches.ReplaceModdedChecks] =
                DrgAssetPatcher.ReplaceModdedChecks,
            [DrgMintPatches.HideModdingTabButton] =
                DrgAssetPatcher.HideModdingTabButton,
            [DrgMintPatches.RedirectModdingTabItem] =
                DrgAssetPatcher.RedirectModdingTabItem,
            [DrgMintPatches.PatchServerListEntry] =
                DrgAssetPatcher.PatchServerListEntry,
        };

    /// <summary>The canonical descriptor JSON bytes returned by <c>describe</c>.</summary>
    internal static byte[] DescriptorBytes => LazyDescriptor.Value;

    /// <summary>The contribution descriptor string contributed at plugin configure time.</summary>
    internal static string DescriptorText => LazyDescriptorText.Value;

    internal static DrgIntegrationDescriptor CreateDescriptor()
    {
        var files = DrgMintAssets.ReadAll();
        var hook = DrgMintHook.ReadAll();
        return new DrgIntegrationDescriptor(
            ProviderId,
            ProviderVersion,
            LaunchArguments: ["-disablemodding"],
            RuntimeFileName: RuntimeFileName,
            RuntimeSha256: AtomicFile.Sha256(hook),
            RuntimeSize: hook.LongLength,
            FilesDigest: DrgIntegrationJson.ComputeFilesDigest(files),
            FilesCount: files.Count,
            Edits: DrgMintPatches.All);
    }

    /// <summary>Handles one bounded operation of the DRG integration contract.</summary>
    public static ValueTask<ExtensionOperationReply> HandleAsync(
        string operation,
        ReadOnlyMemory<byte> request,
        CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return ValueTask.FromCanceled<ExtensionOperationReply>(ct);
        return operation switch
        {
            DrgIntegrationPoint.DescribeOperation => ValueTask.FromResult(Describe(request)),
            DrgIntegrationPoint.ExportOperation => ValueTask.FromResult(Export(request, ct)),
            DrgIntegrationPoint.ApplyEditOperation => ValueTask.FromResult(ApplyEdit(request, ct)),
            _ => ValueTask.FromResult(ExtensionOperationReply.Failure(
                "extension.operation-unknown",
                $"The DRG Mint integration contract does not declare operation '{operation}'.")),
        };
    }

    private static byte[] CreateDescriptorBytes()
    {
        var bytes = DrgIntegrationJson.SerializeDescriptor(CreateDescriptor());
        if (bytes.Length > DrgIntegrationJson.MaxDescriptorBytes)
            throw new InvalidOperationException(
                "The DRG Mint integration descriptor exceeds its bounded size.");
        return bytes;
    }

    private static ExtensionOperationReply Describe(ReadOnlyMemory<byte> request)
    {
        try
        {
            DrgIntegrationJson.ParseDescribeRequest(request);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
        {
            return Failure("drg.request-invalid", exception.Message);
        }
        return ExtensionOperationReply.Success(DescriptorBytes);
    }

    private static ExtensionOperationReply Export(
        ReadOnlyMemory<byte> request,
        CancellationToken ct)
    {
        string targetDirectory;
        try
        {
            targetDirectory = DrgIntegrationJson.ParseExportRequest(request);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
        {
            return Failure("drg.request-invalid", exception.Message);
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            var baseDir = ResolveWritableDirectory(targetDirectory);
            Directory.CreateDirectory(baseDir);
            baseDir = ResolveWritableDirectory(baseDir);
            var runtimeDir = EnsureChildDirectory(baseDir, "runtime");
            var filesDir = EnsureChildDirectory(baseDir, "files");
            var runtimePath = ResolveWritableFile(Path.Combine(runtimeDir, RuntimeFileName));
            if (!IsWithin(runtimeDir, runtimePath))
                throw new InvalidDataException("The runtime file path escapes the export target.");
            File.WriteAllBytes(runtimePath, DrgMintHook.ReadAll());
            var assets = DrgMintAssets.ReadAll()
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .ToArray();
            foreach (var (rawPath, bytes) in assets)
            {
                ct.ThrowIfCancellationRequested();
                var relative = DrgIntegrationJson.NormalizeRelativePath(rawPath);
                var destination = EnsureRelativeFile(filesDir, relative);
                File.WriteAllBytes(destination, bytes);
            }
            return ExtensionOperationReply.Success(
                DrgIntegrationJson.SerializeExportReply(runtimePath, filesDir));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException
            and not OutOfMemoryException)
        {
            return Failure("drg.export-invalid", exception.Message);
        }
    }

    private static ExtensionOperationReply ApplyEdit(
        ReadOnlyMemory<byte> request,
        CancellationToken ct)
    {
        string edit;
        string assetPath;
        try
        {
            (edit, assetPath) = DrgIntegrationJson.ParseApplyEditRequest(request);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
        {
            return Failure("drg.request-invalid", exception.Message);
        }
        if (!Patchers.TryGetValue(edit, out var patcher))
            return Failure("drg.edit-unknown", $"No DRG Mint asset edit named '{edit}' exists.");
        try
        {
            ct.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(assetPath))
                return Failure("drg.asset-invalid", "The asset path is not absolute.");
            var extension = Path.GetExtension(assetPath);
            if (!extension.Equals(".uasset", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".umap", StringComparison.OrdinalIgnoreCase))
            {
                return Failure(
                    "drg.asset-invalid", "The asset path must name a .uasset or .umap file.");
            }
            var companion = Path.ChangeExtension(assetPath, ".uexp");
            var resolvedAsset = ResolveWritableFile(assetPath);
            var resolvedCompanion = ResolveWritableFile(companion);
            if (!File.Exists(resolvedAsset) || !File.Exists(resolvedCompanion))
            {
                return Failure(
                    "drg.asset-invalid", "The asset or its companion .uexp file does not exist.");
            }
            patcher(resolvedAsset);
            return ExtensionOperationReply.Success(DrgIntegrationJson.SerializeAppliedReply());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException
            and not OutOfMemoryException)
        {
            return Failure("drg.asset-invalid", exception.Message);
        }
    }

    private static string ResolveWritableDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidDataException("The path is not absolute.");
        var resolved = ExtensionOperationScope.Current is { } scope
            ? scope.ResolveWritableDirectory(path)
            : Path.GetFullPath(path);
        if (!Path.IsPathFullyQualified(resolved))
            throw new InvalidDataException("The resolved path is not absolute.");
        EnsureNoLinks(resolved);
        return resolved;
    }

    private static string ResolveWritableFile(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidDataException("The path is not absolute.");
        var resolved = ExtensionOperationScope.Current is { } scope
            ? scope.ResolveWritableFile(path)
            : Path.GetFullPath(path);
        if (!Path.IsPathFullyQualified(resolved))
            throw new InvalidDataException("The resolved path is not absolute.");
        EnsureNoLinks(resolved);
        return resolved;
    }

    private static void EnsureNoLinks(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
            throw new InvalidDataException("The path has no filesystem root.");
        var current = root;
        foreach (var segment in fullPath[root.Length..].Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (IsLink(current))
            {
                throw new InvalidDataException(
                    "The export path traverses a symbolic link.");
            }
        }
    }

    private static bool IsLink(string path)
    {
        try
        {
            if (new FileInfo(path).LinkTarget is not null
                || new DirectoryInfo(path).LinkTarget is not null)
            {
                return true;
            }
            if (!File.Exists(path) && !Directory.Exists(path))
                return false;
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            throw new InvalidDataException("The path cannot be inspected for links.", exception);
        }
    }

    private static string EnsureChildDirectory(string parent, string name)
    {
        var combined = Path.Combine(parent, name);
        var resolved = ResolveWritableDirectory(combined);
        if (!IsWithin(parent, resolved))
            throw new InvalidDataException("A directory escapes the export target.");
        Directory.CreateDirectory(resolved);
        return ResolveWritableDirectory(resolved);
    }

    private static string EnsureRelativeFile(string root, string relative)
    {
        var segments = relative.Split('/');
        var current = root;
        for (var index = 0; index < segments.Length - 1; index++)
            current = EnsureChildDirectory(current, segments[index]);
        var resolved = ResolveWritableFile(Path.Combine(current, segments[^1]));
        if (!IsWithin(root, resolved))
            throw new InvalidDataException("A file escapes the export target.");
        return resolved;
    }

    private static bool IsWithin(string root, string path)
    {
        var rootFull = Path.GetFullPath(root);
        var full = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(rootFull, full);
        return relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }

    private static ExtensionOperationReply Failure(string code, string? message) =>
        ExtensionOperationReply.Failure(code, Bound(message));

    private static string Bound(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return "The DRG Mint integration operation failed.";
        return message.Length <= 512 ? message : message[..512];
    }
}
