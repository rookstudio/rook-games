using Re.GameKit;
using System.Security.Cryptography;
using System.IO.Compression;
using Re.Kernel;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft.Instances;

/// <summary>A component operation refusal with a stable code the command surface can branch on.</summary>
internal sealed class MinecraftComponentException(
    string code, string message, Exception? inner = null) : InvalidOperationException(message, inner)
{
    public string Code { get; } = code;
}

/// <summary>Reads and edits the user-pinned component list on an instance. Metadata components are
/// validated against the live source; a local jar is copied into <c>patches/</c> once and then
/// described by its instance-relative path, so a later plan or launch never reaches the machine
/// path the person typed.</summary>
internal sealed class MinecraftComponentService(
    MinecraftInstanceRegistry instances,
    IMetaSource metadata,
    string? worldRoot = null)
{
    internal const string UidErrorCode = "minecraft.component.uid";
    internal const string VersionErrorCode = "minecraft.component.version";
    internal const string OrderErrorCode = "minecraft.component.order";
    internal const string DuplicateErrorCode = "minecraft.component.exists";
    internal const string NotFoundErrorCode = "minecraft.component.not-found";
    internal const string ReservedErrorCode = "minecraft.component.reserved";
    internal const string LocalErrorCode = "minecraft.component.local";
    internal const string JarErrorCode = "minecraft.component.jar";
    internal const string MetadataErrorCode = "minecraft.component.metadata";

    private const long MaxLocalJarBytes = 512L << 20;
    private const int MaxJvmArguments = 64;
    private const int MaxJvmArgumentChars = 2048;

    public async Task<(MinecraftInstance Instance, IReadOnlyList<MinecraftComponent> Components)>
        ListAsync(string? instance, CancellationToken ct = default)
    {
        var target = await ResolveAsync(instance, ct).ConfigureAwait(false);
        return (target, target.Components.OrderBy(component => component.Order)
            .ThenBy(component => component.Uid, StringComparer.Ordinal).ToArray());
    }

    /// <summary>Pins one metadata component. The source must serve the exact version, so a typo
    /// fails here rather than after the next install has already changed the world.</summary>
    public async Task<(MinecraftInstance Instance, MinecraftComponent Component)> AddAsync(
        string? instance,
        string uid,
        string version,
        string? name,
        int? order,
        CancellationToken ct = default)
    {
        ValidateUid(uid);
        if (MinecraftComponents.ReservedUids.Contains(uid))
            throw new MinecraftComponentException(
                ReservedErrorCode,
                $"Component '{uid}' is a base root and is changed with the version, loader or Java " +
                "commands, not pinned as an extra.");
        version = ValidateVersion(version);
        name = ValidateName(name);

        var target = await ResolveAsync(instance, ct).ConfigureAwait(false);
        var existing = target.Components.FirstOrDefault(
            component => string.Equals(component.Uid, uid, StringComparison.Ordinal));
        var nextOrder = ValidateOrder(order ?? existing?.Order ?? MinecraftComponents.DefaultOrder);
        if (existing is { Jar: not null })
            throw new MinecraftComponentException(
                LocalErrorCode,
                $"Component '{uid}' is a local jar; remove it before adding a metadata component " +
                "with the same uid.");

        try
        {
            var metadataComponent = await metadata.GetComponentAsync(uid, version, ct)
                .ConfigureAwait(false)
                ?? throw new MinecraftComponentException(
                    MetadataErrorCode,
                    $"Metadata source has no component '{uid} {version}'.");
            name ??= metadataComponent.Name;
        }
        catch (MinecraftComponentException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new MinecraftComponentException(
                MetadataErrorCode,
                $"Component '{uid} {version}' could not be read from the metadata source: " +
                exception.Message,
                exception);
        }

        var component = new MinecraftComponent
        {
            Uid = uid,
            Version = version,
            Name = name,
            Enabled = true,
            Order = nextOrder,
        };
        var updated = Replace(target, component);
        var saved = await instances.SetComponentsAsync(target.Id, updated, ct).ConfigureAwait(false);
        return (saved, component);
    }

    /// <summary>Copies a jar into the instance's <c>patches/</c> directory and pins it as a local
    /// component. The uid defaults to a digest-derived stable id, so adding the same bytes twice
    /// updates one component rather than creating two.</summary>
    public async Task<(MinecraftInstance Instance, MinecraftComponent Component)> AddLocalAsync(
        string? instance,
        string path,
        string? uid,
        string? name,
        int? order,
        string? mainClass,
        string? tweaker,
        string? jvmArguments,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var source = Path.GetFullPath(path);
        if (!File.Exists(source))
            throw new MinecraftComponentException(JarErrorCode, $"Jar '{source}' does not exist.");
        var info = new FileInfo(source);
        if (info.Length <= 0 || info.Length > MaxLocalJarBytes)
            throw new MinecraftComponentException(
                JarErrorCode,
                $"Jar '{source}' must be between 1 and {MaxLocalJarBytes} bytes.");
        if (!string.Equals(info.Extension, ".jar", StringComparison.OrdinalIgnoreCase))
            throw new MinecraftComponentException(JarErrorCode, $"'{source}' is not a .jar file.");
        EnsureZip(source);

        var target = await ResolveAsync(instance, ct).ConfigureAwait(false);
        var storageRoot = worldRoot is null
            ? Path.GetFullPath(target.StorageRoot)
            : PathSafety.CombineWithin(worldRoot, target.StorageRoot);
        var digest = await Sha256Async(source, ct).ConfigureAwait(false);
        var nextUid = string.IsNullOrWhiteSpace(uid) ? $"local.{digest[..16]}" : ValidateUid(uid);
        if (!nextUid.StartsWith("local.", StringComparison.Ordinal))
            throw new MinecraftComponentException(
                UidErrorCode,
                "A local component uid must start with 'local.' so it cannot shadow a metadata uid.");
        if (MinecraftComponents.ReservedUids.Contains(nextUid))
            throw new MinecraftComponentException(
                ReservedErrorCode, $"Component '{nextUid}' is reserved.");
        var existing = target.Components.FirstOrDefault(
            component => string.Equals(component.Uid, nextUid, StringComparison.Ordinal));
        var nextOrder = ValidateOrder(order ?? existing?.Order ?? MinecraftComponents.DefaultOrder);
        name = ValidateName(name) ?? Path.GetFileNameWithoutExtension(source);
        mainClass = ValidateClass(mainClass, "--main-class");
        tweaker = ValidateClass(tweaker, "--tweak-class");
        var extraJvm = ParseJvmArguments(jvmArguments);

        var safeName = SafeFilePart(Path.GetFileName(source));
        var relative = $"patches/{SafeFilePart(nextUid)}-{safeName}";
        var patchRoot = Path.Combine(storageRoot, "patches");
        Directory.CreateDirectory(patchRoot);
        var destination = Path.GetFullPath(Path.Combine(patchRoot, $"{SafeFilePart(nextUid)}-{safeName}"));
        var rootPrefix = Path.GetFullPath(storageRoot).TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!destination.StartsWith(rootPrefix, comparison))
            throw new MinecraftComponentException(JarErrorCode, "The local jar target escaped the instance.");
        if (!string.Equals(source, destination, StringComparison.Ordinal))
        {
            var temporary = destination + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                await using (var input = new FileStream(
                    source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                await using (var output = new FileStream(
                    temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
                    FileOptions.Asynchronous))
                    await input.CopyToAsync(output, ct).ConfigureAwait(false);
                File.Move(temporary, destination, overwrite: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                TryDelete(temporary);
                throw new MinecraftComponentException(
                    JarErrorCode,
                    $"The local jar could not be copied into the instance: {exception.Message}",
                    exception);
            }
        }

        var component = new MinecraftComponent
        {
            Uid = nextUid,
            Version = $"sha256-{digest[..16]}",
            Name = name,
            Enabled = true,
            Order = nextOrder,
            Jar = relative,
            MainClass = mainClass,
            Tweakers = tweaker is null ? [] : [tweaker],
            JvmArguments = extraJvm,
        };
        var updated = Replace(target, component);
        var saved = await instances.SetComponentsAsync(target.Id, updated, ct).ConfigureAwait(false);
        return (saved, component);
    }

    public async Task<(MinecraftInstance Instance, MinecraftComponent Component)> SetEnabledAsync(
        string? instance,
        string uid,
        bool enabled,
        CancellationToken ct = default)
    {
        var target = await ResolveAsync(instance, ct).ConfigureAwait(false);
        var component = Find(target, uid);
        var next = component with { Enabled = enabled };
        var saved = await instances.SetComponentsAsync(
            target.Id, Replace(target, next), ct).ConfigureAwait(false);
        return (saved, next);
    }

    public async Task<(MinecraftInstance Instance, MinecraftComponent Component)> SetOrderAsync(
        string? instance,
        string uid,
        int order,
        CancellationToken ct = default)
    {
        var target = await ResolveAsync(instance, ct).ConfigureAwait(false);
        var component = Find(target, uid);
        var next = component with { Order = ValidateOrder(order) };
        var saved = await instances.SetComponentsAsync(
            target.Id, Replace(target, next), ct).ConfigureAwait(false);
        return (saved, next);
    }

    public async Task<(MinecraftInstance Instance, MinecraftComponent Component)> RemoveAsync(
        string? instance,
        string uid,
        CancellationToken ct = default)
    {
        var target = await ResolveAsync(instance, ct).ConfigureAwait(false);
        ValidateUid(uid);
        var component = Find(target, uid);
        var updated = target.Components
            .Where(existing => !string.Equals(existing.Uid, uid, StringComparison.Ordinal))
            .ToArray();
        var saved = await instances.SetComponentsAsync(target.Id, updated, ct).ConfigureAwait(false);
        return (saved, component);
    }

    private static MinecraftComponent Find(MinecraftInstance instance, string uid) =>
        instance.Components.FirstOrDefault(
            component => string.Equals(component.Uid, uid, StringComparison.Ordinal))
        ?? throw new MinecraftComponentException(
            NotFoundErrorCode, $"Instance '{instance.Id}' has no component '{uid}'.");

    private static IReadOnlyList<MinecraftComponent> Replace(
        MinecraftInstance instance, MinecraftComponent component)
    {
        var list = instance.Components
            .Where(existing => !string.Equals(existing.Uid, component.Uid, StringComparison.Ordinal))
            .Append(component)
            .OrderBy(existing => existing.Order)
            .ThenBy(existing => existing.Uid, StringComparer.Ordinal)
            .ToArray();
        return list;
    }

    private async Task<MinecraftInstance> ResolveAsync(string? instance, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(instance))
            return await instances.GetAsync(instance, ct).ConfigureAwait(false)
                ?? throw new MinecraftInstanceNotFoundException(instance);
        var selected = await instances.SelectedAsync(ct).ConfigureAwait(false)
            ?? throw new MinecraftComponentException(
                NotFoundErrorCode,
                "No Minecraft instance is selected; name one or run 'instance use' first.");
        return await instances.GetAsync(selected.Id, ct).ConfigureAwait(false)
            ?? throw new MinecraftInstanceNotFoundException(selected.Id);
    }

    private static string ValidateUid(string value)
    {
        var uid = MinecraftInstanceRules.MetadataId(value, nameof(value));
        if (uid.Contains('/') || uid.Contains('\\') || uid is "." or "..")
            throw new MinecraftComponentException(
                UidErrorCode, $"Component uid '{value}' is not a path-free identifier.");
        return uid;
    }

    private static string ValidateVersion(string value) =>
        MinecraftInstanceRules.MetadataId(value, nameof(value));

    private static int ValidateOrder(int value)
    {
        if (value is < -1000 or > 1000)
            throw new MinecraftComponentException(
                OrderErrorCode, "Component order must be between -1000 and 1000.");
        return value;
    }

    private static string? ValidateName(string? value)
    {
        if (value is null)
            return null;
        var name = value.Trim();
        if (name.Length == 0)
            return null;
        if (name.Length > 128 || name.Any(char.IsControl))
            throw new MinecraftComponentException(
                UidErrorCode, "Component names must be at most 128 characters and control-free.");
        return name;
    }

    private static string? ValidateClass(string? value, string option)
    {
        if (value is null)
            return null;
        var name = value.Trim();
        if (name.Length == 0 || name.Length > 256 || name.Any(char.IsWhiteSpace)
            || name.Contains('\0'))
            throw new MinecraftComponentException(
                UidErrorCode, $"{option} must be one Java class name.");
        return name;
    }

    private static IReadOnlyList<string> ParseJvmArguments(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];
        var tokens = value.Split(
            (char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length > MaxJvmArguments
            || tokens.Any(token => token.Length > MaxJvmArgumentChars || token.Contains('\0')))
            throw new MinecraftComponentException(
                UidErrorCode,
                $"At most {MaxJvmArguments} JVM arguments of {MaxJvmArgumentChars} characters are allowed.");
        return tokens;
    }

    private static void EnsureZip(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            _ = archive.Entries.Count;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            throw new MinecraftComponentException(
                JarErrorCode, $"'{path}' is not a readable jar archive.", exception);
        }
    }

    private static async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private static string SafeFilePart(string value)
    {
        var safe = new string(value.Select(character =>
            character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'
                or '.' or '-' or '_' ? character : '-').ToArray());
        safe = safe.Trim('.', '-', '_');
        return safe.Length == 0 ? "component" : safe[..Math.Min(safe.Length, 96)];
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover temporary jar is noise the next add overwrites; the command already failed.
        }
    }
}
