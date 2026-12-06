using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Eco.Valheim;
using Re.Product.Sharing;

namespace Re.Module.Valheim;

/// <summary>Exports and materializes Valheim profiles as shared launcher documents. The payload
/// pins the exact Thunderstore packages a profile recorded; user config files travel only when the
/// caller explicitly includes them, under the same per-file and total size caps the sharing core
/// accepts.</summary>
public sealed class ValheimShareGame(
    ValheimProfiles profiles,
    ValheimMods mods,
    ValheimLayout layout,
    BepInExLoader loader,
    Func<bool>? isGameRunning = null) : IShareGame
{
    /// <summary>The adapter's payload schema name.</summary>
    public const string PayloadKind = "valheim.profile.v1";

    private readonly Func<bool> _isGameRunning = isGameRunning ?? ValheimProcess.IsRunning;

    private const long MaximumAttachmentBytes = 512 * 1024;
    private const long MaximumAttachmentsBytes = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web);

    private static readonly ShareSource[] PackageSources =
    [
        new(
            "https",
            "https://thunderstore.io/",
            "Thunderstore package metadata and the pinned version downloads."),
        new(
            "https",
            "https://gcdn.thunderstore.io/",
            "Thunderstore's content CDN that serves package zip files."),
    ];

    internal const string GameIdentifier = "eco:valheim";

    /// <inheritdoc />
    public string GameId => GameIdentifier;

    /// <inheritdoc />
    public string DisplayName => "Valheim";

    /// <inheritdoc />
    public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<ShareLocalTarget> targets = profiles.List()
            .Select(profile => new ShareLocalTarget(
                GameId,
                DisplayName,
                profile.Name,
                profile.Name,
                profile.Active ? "active" : "inactive",
                $"{profile.Enabled} of {profile.Packages} packages enabled"
                    + (profile.Active ? ", active profile" : string.Empty),
                profile.Packages))
            .ToArray();
        return Task.FromResult(targets);
    }

    /// <inheritdoc />
    public Task<ShareCapture> CaptureAsync(
        ShareCaptureRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        var name = request.Target.Id;
        var document = profiles.Read(name);
        var packages = document.Packages
            .OrderBy(package => package.Namespace, StringComparer.Ordinal)
            .ThenBy(package => package.Name, StringComparer.Ordinal)
            .Select(package => new ValheimSharePackage(
                package.Namespace,
                package.Name,
                package.Version,
                package.Enabled))
            .ToArray();
        IReadOnlyList<ShareAttachment> attachments = request.IncludeUserFiles
            ? CollectAttachments(name)
            : [];
        var payload = new ValheimSharePayload(name, packages);
        return Task.FromResult(new ShareCapture(
            new ShareGamePayload(PayloadKind, JsonSerializer.Serialize(payload, Json)),
            attachments,
            PackageSources,
            0,
            attachments.Count == 0 && request.IncludeUserFiles
                ? "No readable BepInEx config files were found to include."
                : null));
    }

    /// <inheritdoc />
    public Task<SharePreview> PreviewAsync(
        SharePreviewRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        var payload = ReadPayload(request.Profile);
        var enabled = payload.Packages.Count(package => package.Enabled);
        var running = _isGameRunning();
        var state = loader.Inspect();
        var steps = new List<string>();
        var conflicts = new List<string>();
        var warnings = new List<string>();

        var targetName = request.LocalTargetId is { Length: > 0 } existingId
            ? existingId
            : DefaultName(request.Profile);
        var exists = request.LocalTargetId is { Length: > 0 }
            && profiles.List().Any(profile => string.Equals(
                profile.Name, request.LocalTargetId, StringComparison.OrdinalIgnoreCase));

        steps.Add(
            $"Create profile '{targetName}' with {payload.Packages.Count} packages "
            + $"({enabled} enabled).");
        if (payload.Packages.Count > 0)
        {
            steps.Add("Download and install every pinned Thunderstore package and its dependencies.");
        }
        if (!state.Installed)
        {
            steps.Add("Bootstrap BepInEx into the Valheim install.");
        }
        steps.Add($"Activate profile '{targetName}' and link it into the game.");
        if (request.Profile.Attachments.Count > 0)
        {
            steps.Add(
                $"Write {request.Profile.Attachments.Count} included config files under the profile.");
        }

        if (!state.Installed)
        {
            warnings.Add(state.Detail);
        }
        if (exists)
        {
            warnings.Add(
                request.Replace
                    ? $"Target profile '{request.LocalTargetId}' exists and will be replaced."
                    : $"Target profile '{request.LocalTargetId}' exists; a new profile name "
                        + "will be used.");
        }
        if (running)
        {
            conflicts.Add("Valheim is running. Close the game before importing a profile.");
        }

        return Task.FromResult(new SharePreview(
            !running,
            $"Valheim profile '{request.Profile.Name}' with {payload.Packages.Count} packages "
                + $"({enabled} enabled).",
            steps,
            request.Profile.Sources,
            0,
            conflicts,
            warnings));
    }

    /// <inheritdoc />
    public async Task<ShareApplyResult> ApplyAsync(
        ShareApplyRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (!request.AllowWrite)
        {
            return new ShareApplyResult(
                false,
                null,
                "Writing a Valheim profile was not allowed.",
                [],
                []);
        }

        var payload = ReadPayload(request.Profile);
        if (payload.Packages.Count > 0 && !request.AllowNetwork)
        {
            return new ShareApplyResult(
                false,
                null,
                "Installing Thunderstore packages requires network consent.",
                [],
                []);
        }

        var applied = new List<string>();
        var warnings = new List<string>();
        string? name = null;
        try
        {
            (name, var previous) = ResolveProfileName(request);
            profiles.Create(name);
            applied.Add($"Created profile '{name}'.");
            var activation = profiles.Activate(name, adopt: false);
            applied.Add($"Activated profile '{name}'.");
            warnings.AddRange(activation.Warnings);
            if (previous is not null
                && !string.Equals(previous, name, StringComparison.Ordinal))
            {
                applied.Add($"Previous profile '{previous}' kept for rollback.");
            }

            if (payload.Packages.Count > 0)
            {
                var tokens = payload.Packages
                    .Select(package =>
                        $"{package.Namespace}/{package.Name}@{package.Version}")
                    .ToArray();
                var install = await mods.InstallAsync(tokens, ct).ConfigureAwait(false);
                applied.AddRange(install.Installed.Select(item => $"Installed {item}."));
                warnings.AddRange(install.Warnings);
                ApplyEnabledState(name, payload, applied);
            }

            if (request.AllowUserData)
            {
                await WriteAttachmentsAsync(
                        layout.ProfileRoot(name), request.Profile.Attachments, applied, warnings, ct)
                    .ConfigureAwait(false);
            }
            else if (request.Profile.Attachments.Count > 0)
            {
                warnings.Add(
                    $"Skipped {request.Profile.Attachments.Count} included config file(s): "
                    + "user data was not allowed.");
            }
            return new ShareApplyResult(
                true,
                name,
                $"Created and activated Valheim profile '{name}'.",
                applied,
                warnings);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or HttpRequestException
            or ThunderstoreException)
        {
            return new ShareApplyResult(
                false,
                name,
                exception.Message,
                applied,
                warnings);
        }
    }

    /// <inheritdoc />
    public Task<string?> FingerprintAsync(
        string localTargetId,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(localTargetId))
        {
            return Task.FromResult<string?>(null);
        }

        var summary = profiles.List().FirstOrDefault(profile => string.Equals(
            profile.Name, localTargetId, StringComparison.OrdinalIgnoreCase));
        if (summary is null)
        {
            return Task.FromResult<string?>(null);
        }

        var document = profiles.Read(summary.Name);
        var lines = new List<string>();
        foreach (var package in document.Packages
                     .OrderBy(package => package.Namespace, StringComparer.Ordinal)
                     .ThenBy(package => package.Name, StringComparer.Ordinal))
        {
            lines.Add(
                $"package|{package.Key}|{package.Version}|"
                + (package.Enabled ? "enabled" : "disabled"));
        }
        foreach (var file in EnumerateConfigFiles(summary.Path))
        {
            var fileHash = HashFile(file);
            if (fileHash is null)
            {
                continue;
            }
            var relative = Path.GetRelativePath(summary.Path, file).Replace('\\', '/');
            lines.Add($"config|{relative}|{fileHash}");
        }
        lines.Sort(StringComparer.Ordinal);
        var hash = Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
        return Task.FromResult<string?>(hash);
    }

    private static ValheimSharePayload ReadPayload(ShareProfileDocument profile)
    {
        if (!string.Equals(profile.Payload.Kind, PayloadKind, StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"Expected a '{PayloadKind}' payload but the profile declares "
                + $"'{profile.Payload.Kind}'.");
        }
        ValheimSharePayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<ValheimSharePayload>(
                profile.Payload.Json, Json);
        }
        catch (JsonException exception)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "The Valheim payload is not readable JSON: " + exception.Message);
        }
        if (payload is null
            || string.IsNullOrWhiteSpace(payload.ProfileName)
            || payload.Packages is null)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "The Valheim payload is missing its profile name or package list.");
        }
        foreach (var package in payload.Packages)
        {
            if (string.IsNullOrWhiteSpace(package.Namespace)
                || string.IsNullOrWhiteSpace(package.Name)
                || string.IsNullOrWhiteSpace(package.Version))
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    "A Valheim package in the payload has an empty name or version.");
            }
        }
        return payload;
    }

    private List<ShareAttachment> CollectAttachments(string profileName)
    {
        var root = layout.ProfileRoot(profileName);
        var config = Path.Combine(root, "BepInEx", "config");
        var attachments = new List<ShareAttachment>();
        if (!Directory.Exists(config))
        {
            return attachments;
        }

        string[] files;
        try
        {
            files = Directory.GetFiles(config, "*", SearchOption.AllDirectories);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or DirectoryNotFoundException)
        {
            return attachments;
        }

        long total = 0;
        foreach (var file in files.OrderBy(path => path, StringComparer.Ordinal))
        {
            try
            {
                var info = new FileInfo(file);
                if (!info.Exists
                    || info.Length > MaximumAttachmentBytes
                    || total + info.Length > MaximumAttachmentsBytes)
                {
                    continue;
                }
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (!IsPortablePath(relative))
                {
                    continue;
                }
                var bytes = File.ReadAllBytes(file);
                if (bytes.LongLength > MaximumAttachmentBytes
                    || total + bytes.LongLength > MaximumAttachmentsBytes)
                {
                    continue;
                }
                attachments.Add(new ShareAttachment(
                    relative,
                    Convert.ToHexStringLower(SHA256.HashData(bytes)),
                    bytes.LongLength,
                    Convert.ToBase64String(bytes)));
                total += bytes.LongLength;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or NotSupportedException)
            {
                // A file that vanished or cannot be read is skipped, not fatal.
            }
        }
        return attachments;
    }

    private (string Name, string? Previous) ResolveProfileName(ShareApplyRequest request)
    {
        var desired = request.LocalTargetId is { Length: > 0 } existing
            ? existing
            : DefaultName(request.Profile);
        if (!IsValidName(desired))
        {
            desired = DefaultName(request.Profile);
        }

        var taken = profiles.List()
            .Select(profile => profile.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var exists = taken.Contains(desired) || Directory.Exists(layout.ProfileRoot(desired));
        if (!exists)
        {
            return (desired, null);
        }

        var owned = request.LocalTargetId is { Length: > 0 };
        if (!owned)
        {
            // A different record already produced this default name; never delete it.
            return (FreshName(desired, taken), null);
        }

        // An update never destroys the generation it might need to fall back to. The new profile
        // gets a fresh name; the previous one stays on disk until the person deletes it.
        return (FreshName(desired, taken), desired);
    }

    private string FreshName(string desired, HashSet<string> taken)
    {
        var baseName = desired.Length > 56 ? desired[..56].TrimEnd('-') : desired;
        for (var suffix = 2; suffix < 1000; suffix++)
        {
            var candidate = $"{baseName}-{suffix}";
            if (!taken.Contains(candidate)
                && !Directory.Exists(layout.ProfileRoot(candidate)))
            {
                return candidate;
            }
        }
        throw new InvalidOperationException(
            "Could not find a free Valheim profile name for the import.");
    }

    private void ApplyEnabledState(
        string name,
        ValheimSharePayload payload,
        List<string> applied)
    {
        var desired = payload.Packages.ToDictionary(
            package => ValheimSteam.Key(package.Namespace, package.Name),
            package => package.Enabled,
            StringComparer.OrdinalIgnoreCase);
        var document = profiles.Read(name);
        var packages = document.Packages
            .Select(package => desired.TryGetValue(package.Key, out var enabled)
                ? package with { Enabled = enabled }
                : package)
            .ToArray();
        profiles.Save(document with { Packages = packages });
        applied.Add($"Applied the enabled state for {desired.Count} packages.");
    }

    private static async Task WriteAttachmentsAsync(
        string root,
        IReadOnlyList<ShareAttachment> attachments,
        List<string> applied,
        List<string> warnings,
        CancellationToken ct)
    {
        foreach (var attachment in attachments)
        {
            if (attachment.Data is null)
            {
                warnings.Add($"Skipped config '{attachment.Path}': no bytes in this profile.");
                continue;
            }

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(attachment.Data);
            }
            catch (FormatException)
            {
                warnings.Add($"Skipped config '{attachment.Path}': invalid base64 bytes.");
                continue;
            }
            if (bytes.LongLength != attachment.Size)
            {
                warnings.Add(
                    $"Skipped config '{attachment.Path}': size does not match its declaration.");
                continue;
            }
            var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (!string.Equals(actual, attachment.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add(
                    $"Skipped config '{attachment.Path}': SHA-256 does not match.");
                continue;
            }

            string path;
            try
            {
                path = CombineChecked(root, attachment.Path);
            }
            catch (InvalidDataException exception)
            {
                warnings.Add($"Skipped config '{attachment.Path}': {exception.Message}");
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);
            applied.Add($"Wrote config '{attachment.Path}'.");
        }
    }

    private static string? HashFile(string path)
    {
        try
        {
            return Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            return null;
        }
    }

    private static IEnumerable<string> EnumerateConfigFiles(string profileRoot)
    {
        var config = Path.Combine(profileRoot, "BepInEx", "config");
        if (!Directory.Exists(config))
        {
            return [];
        }
        try
        {
            return Directory.GetFiles(config, "*", SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or DirectoryNotFoundException)
        {
            return [];
        }
    }

    private static string CombineChecked(string root, string relative)
    {
        var normalized = relative.Replace('\\', '/');
        var segments = normalized.Split('/');
        if (normalized.StartsWith('/')
            || normalized.Contains(':')
            || segments.Any(segment =>
                segment.Length == 0
                || segment is "." or ".."
                || segment.Contains('\0')))
        {
            throw new InvalidDataException("the path is not a portable relative path.");
        }
        var basePath = Path.GetFullPath(root);
        var combined = Path.GetFullPath(
            Path.Combine(basePath, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var prefix = basePath.EndsWith(Path.DirectorySeparatorChar)
            ? basePath
            : basePath + Path.DirectorySeparatorChar;
        if (!combined.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new InvalidDataException("the path escapes the profile directory.");
        }
        return combined;
    }

    private static bool IsPortablePath(string path)
    {
        var normalized = path.Replace('\\', '/');
        if (normalized.Length is 0 or > 512
            || normalized.StartsWith('/')
            || normalized.Contains(':'))
        {
            return false;
        }
        return normalized.Split('/').All(segment =>
            segment.Length > 0
            && segment is not "." and not ".."
            && !segment.Contains('\0'));
    }

    private static bool IsValidName(string name)
    {
        try
        {
            ValheimProfiles.ValidateName(name);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string DefaultName(ShareProfileDocument profile) =>
        $"share-{Slug(profile.Name)}-r{profile.Revision}";

    private static string Slug(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                builder.Append(character);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }
        var slug = builder.ToString().Trim('-');
        if (slug.Length == 0)
        {
            return "profile";
        }
        return slug.Length > 40 ? slug[..40].TrimEnd('-') : slug;
    }
}

/// <summary>One pinned Thunderstore package inside a shared Valheim profile.</summary>
internal sealed record ValheimSharePackage(
    string Namespace,
    string Name,
    string Version,
    bool Enabled);

/// <summary>The game-owned schema written into a shared profile's payload.</summary>
internal sealed record ValheimSharePayload(
    string ProfileName,
    IReadOnlyList<ValheimSharePackage> Packages);
