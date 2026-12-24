using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Eco.Drg;
using Re.GameKit;
using Re.Product.Sharing;

namespace Re.Module.Drg;

/// <summary>The integration provider requirement captured from the DRG extension point. Only the
/// provider's identity and plan digest travel; never its runtime binary, exported files or asset
/// edit plan. A receiver must already have the same provider installed.</summary>
internal sealed record DrgShareIntegration(
    string ProviderId,
    string ProviderVersion,
    string CacheKey,
    string? FilesDigest);

/// <summary>One exact mod.io file in a shared DRG profile, in profile order.</summary>
internal sealed record DrgShareMod(
    string Name,
    bool Enabled,
    long ModIoModId,
    long ModIoFileId,
    string NameId,
    string? Version,
    string Sha256,
    long Size,
    IReadOnlyList<long>? ModIoDependencies);

/// <summary>The portable DRG profile payload. It carries named-profile metadata and exact mod.io
/// pins only: no local paths, direct URLs, mod bytes, provider binaries or user files.</summary>
internal sealed record DrgSharePayload(
    string Profile,
    IReadOnlyList<DrgShareMod> Mods,
    DrgShareIntegration? Integration);

/// <summary>Deep Rock Galactic's contribution to shared profiles. A target is one named DRG
/// profile. Capture pins each enabled profile entry to an exact mod.io mod/file and records the
/// integration provider requirement from the extension point; preview and apply refuse when that
/// provider is missing or different. Apply writes only the named profile and its content-addressed
/// library files, never activates a profile, and leaves the previous profile intact on failure.</summary>
internal sealed class DrgShareGame(
    DrgLayout layout,
    DrgProfiles profiles,
    DrgMods mods,
    DrgIntegrator integrator) : IShareGame, IShareGamePayloadContract
{
    internal const string PayloadKind = "drg/profile-v1";
    internal const string GameIdentifier = DrgGameStatus.EcosystemId;
    internal const string ModIoProvider = "modio";
    internal const string IntegrationProviderKind = "provider";

    internal const string ModIoApiPrefix = "https://mod.io/";
    internal const string ModIoDownloadPrefix = "https://g-2475.modapi.io/";

    private static readonly IReadOnlyList<ShareSource> ModIoSources =
    [
        new ShareSource(
            "https",
            ModIoApiPrefix,
            "Read mod.io Deep Rock Galactic mod metadata to resolve the profile's exact files."),
        new ShareSource(
            "https",
            ModIoDownloadPrefix,
            "Download the mod paks this profile pins."),
    ];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public string GameId => GameIdentifier;

    /// <inheritdoc />
    public string DisplayName => DrgSteam.DisplayName;

    /// <summary>The payload carries normalized per-mod references and a provider requirement
    /// entry the platform can compare and display without reading the opaque payload JSON.</summary>
    public SharePayloadContract PayloadContract => SharePayloadContract.Normalized;

    /// <inheritdoc />
    public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var targets = profiles.List()
            .Select(profile => new ShareLocalTarget(
                GameId,
                DisplayName,
                profile.Name,
                profile.Name,
                null,
                profile.Readable
                    ? $"{profile.Mods.ToString(CultureInfo.InvariantCulture)} mod(s), "
                        + $"{profile.Enabled.ToString(CultureInfo.InvariantCulture)} enabled"
                        + (profile.Active ? " (active)" : string.Empty)
                    : "unreadable profile document",
                profile.Mods))
            .ToArray();
        return Task.FromResult<IReadOnlyList<ShareLocalTarget>>(targets);
    }

    /// <inheritdoc />
    public async Task<ShareCapture> CaptureAsync(
        ShareCaptureRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (!PathSafety.TryFileStem(request.Target.Id, 64, out _))
        {
            throw new ShareException(
                ShareCodes.ProfileNotFound,
                $"DRG has no profile named '{request.Target.Id}'.");
        }

        var document = profiles.TryRead(request.Target.Id)
            ?? throw new ShareException(
                ShareCodes.ProfileNotFound,
                $"DRG has no readable profile '{request.Target.Id}'.");

        await integrator.RefreshProviderAsync(ct).ConfigureAwait(false);
        var snapshot = integrator.Snapshot();
        if (snapshot.Refusal is { } refusal)
        {
            throw new ShareException(
                ShareCodes.ApplyFailed,
                "The DRG integration provider point is not ready, so this profile cannot record "
                + $"its provider requirement: {refusal}");
        }

        var shareMods = new List<DrgShareMod>(document.Mods.Count);
        var entries = new List<ShareContentEntry>(document.Mods.Count);
        var seenModIds = new HashSet<long>();
        var omitted = 0;
        foreach (var mod in document.Mods)
        {
            ct.ThrowIfCancellationRequested();
            if (!TryPortable(mod, out var pin))
            {
                if (mod.Enabled)
                {
                    throw new ShareException(
                        ShareCodes.InvalidProfile,
                        $"DRG profile '{document.Name}' cannot be shared: enabled mod '{mod.Name}' "
                        + "has no exact mod.io mod/file pin. Install it through a mod.io catalogue "
                        + "link or disable it before sharing.");
                }

                omitted++;
                continue;
            }

            if (!seenModIds.Add(pin.ModIoModId))
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    $"DRG profile '{document.Name}' contains mod.io mod "
                    + $"{pin.ModIoModId.ToString(CultureInfo.InvariantCulture)} twice; remove or "
                    + "rename one entry before sharing.");
            }

            shareMods.Add(pin);
            entries.Add(Entry(pin));
        }

        DrgShareIntegration? integration = null;
        if (snapshot is { HasProvider: true, Descriptor: { } descriptor })
        {
            integration = new DrgShareIntegration(
                snapshot.ProviderId,
                snapshot.ProviderVersion,
                snapshot.CacheKey,
                descriptor.FilesDigest);
        }

        var payload = new DrgSharePayload(document.Name, shareMods, integration);
        var text = JsonSerializer.Serialize(payload, Json);
        var references = new List<ShareContentEntry>(entries);
        if (integration is not null)
            references.Add(ProviderReference(integration));
        var warnings = new List<string>();
        if (omitted > 0)
        {
            warnings.Add(
                $"{omitted.ToString(CultureInfo.InvariantCulture)} disabled local or URL-only "
                + "mod(s) were left out of the shared profile; only mod.io catalogue entries travel.");
        }

        if (integration is not null)
        {
            warnings.Add(
                $"The profile requires the DRG integration provider '{integration.ProviderId}' "
                + $"version '{integration.ProviderVersion}'; a receiver needs the same provider "
                + "installed before importing.");
        }

        if (shareMods.Count == 0)
        {
            warnings.Add(
                "This DRG profile has no portable mod.io entries; the shared profile carries no mods.");
        }

        return new ShareCapture(
            new ShareGamePayload(PayloadKind, text)
            {
                References = references,
            },
            Attachments: [],
            Sources: shareMods.Count == 0
                ? (IReadOnlyList<ShareSource>)Array.Empty<ShareSource>()
                : ModIoSources,
            ApproximateBytes: Encoding.UTF8.GetByteCount(text),
            Warning: warnings.Count == 0 ? null : string.Join(" ", warnings))
        {
            Manifest = new ShareContentManifest(entries, "exact"),
        };
    }

    /// <inheritdoc />
    public async Task<SharePreview> PreviewAsync(
        SharePreviewRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        var steps = new List<string>();
        var conflicts = new List<string>();
        var warnings = new List<string>();
        if (!TryReadPayload(request.Profile.Payload, out var payload, out var payloadError))
        {
            return new SharePreview(
                CanApply: false,
                "The shared DRG profile cannot be read.",
                steps,
                request.Profile.Sources,
                DownloadBytes: 0,
                Conflicts: [payloadError!],
                Warnings: warnings);
        }

        if (!string.Equals(request.Profile.GameId, GameId, StringComparison.Ordinal))
        {
            conflicts.Add(
                $"This profile is for '{request.Profile.GameId}', not {DisplayName}.");
        }

        await integrator.RefreshProviderAsync(ct).ConfigureAwait(false);
        CheckProvider(payload.Integration, integrator.Snapshot(), conflicts, warnings);

        var selected = Select(payload, request.Include, request.Exclude, warnings);
        DrgProfileDocument? existing = null;
        string? targetId;
        if (!string.IsNullOrWhiteSpace(request.LocalTargetId))
        {
            var requested = request.LocalTargetId.Trim();
            if (!PathSafety.TryFileStem(requested, 64, out _))
            {
                conflicts.Add($"'{requested}' is not a valid DRG profile name.");
                targetId = null;
            }
            else
            {
                targetId = requested;
                existing = profiles.TryRead(requested);
                if (existing is null)
                {
                    conflicts.Add(TargetExists(requested)
                        ? $"DRG profile '{requested}' cannot be read; repair or remove it before "
                            + "importing."
                        : $"DRG has no DRG profile '{requested}' to update. Import this profile as "
                            + "a new target instead.");
                }
            }
        }
        else
        {
            targetId = SuggestedTargetName(request.Profile);
        }

        var rows = new List<ShareFileChange>();
        var downloadBytes = 0L;
        var missing = 0;
        var existingMods = existing?.Mods ?? [];
        var existingById = existingMods
            .Where(mod => mod.ModIoModId is not null)
            .GroupBy(mod => mod.ModIoModId!.Value)
            .ToDictionary(group => group.Key, group => group.First());
        var selectedIds = selected.Select(mod => mod.ModIoModId).ToHashSet();
        foreach (var mod in selected)
        {
            var id = ModKey(mod);
            var libraryReady = LibraryReady(mod);
            if (!existingById.TryGetValue(mod.ModIoModId, out var local))
            {
                missing++;
                if (!libraryReady)
                    downloadBytes = AddBytes(downloadBytes, mod.Size);
                rows.Add(new ShareFileChange(
                    id,
                    ShareFileChanges.Add,
                    mod.Name,
                    mod.Version,
                    mod.Size,
                    Required: false,
                    Trusted: true,
                    Reason: libraryReady
                        ? "already in the local mod library"
                        : "not installed in this DRG profile"));
                continue;
            }

            var sameFile = local.ModIoFileId == mod.ModIoFileId
                && string.Equals(local.Sha256, mod.Sha256, StringComparison.OrdinalIgnoreCase);
            if (!libraryReady)
                downloadBytes = AddBytes(downloadBytes, mod.Size);
            rows.Add(new ShareFileChange(
                id,
                sameFile ? ShareFileChanges.Keep : ShareFileChanges.Update,
                mod.Name,
                mod.Version,
                mod.Size,
                Required: false,
                Trusted: true,
                Reason: sameFile
                    ? local.Enabled != mod.Enabled
                        ? $"enabled state changes to {(mod.Enabled ? "enabled" : "disabled")}"
                        : !libraryReady
                            ? "the library file needs to be fetched again"
                            : null
                    : $"installed file {local.ModIoFileId?.ToString(CultureInfo.InvariantCulture) ?? "none"} "
                        + $"moves to {mod.ModIoFileId.ToString(CultureInfo.InvariantCulture)}"));
        }

        var removed = existingMods
            .Where(local => local.ModIoModId is not { } id || !selectedIds.Contains(id))
            .ToArray();
        var unmanaged = removed
            .Where(local => !RemovalManaged(local, request.Previous, request.Replace))
            .ToArray();
        foreach (var local in removed)
        {
            rows.Add(new ShareFileChange(
                local.ModIoModId is { } id
                    ? ModKey(id)
                    : "local:" + local.Name,
                ShareFileChanges.Remove,
                local.Name,
                local.ModIoVersion ?? local.PakVersion,
                local.Size,
                Required: false,
                Trusted: false,
                Reason: "not in this shared profile"));
        }

        if (unmanaged.Length > 0)
        {
            conflicts.Add(RemovalConflict(targetId ?? "target", unmanaged));
        }

        if (selected.Count == 0)
        {
            warnings.Add(
                "Every content entry is excluded by the selection; nothing would install.");
        }

        if (targetId is not null)
        {
            steps.Add(existing is null
                ? $"Create DRG profile '{targetId}' with "
                    + $"{selected.Count.ToString(CultureInfo.InvariantCulture)} mod.io mod(s)."
                : $"Write {selected.Count.ToString(CultureInfo.InvariantCulture)} mod.io mod(s) "
                    + $"into DRG profile '{targetId}'.");
        }

        if (downloadBytes > 0)
        {
            steps.Add(
                $"Download {downloadBytes.ToString(CultureInfo.InvariantCulture)} bytes of mod.io "
                + "files into the local mod library.");
        }
        else if (missing > 0)
        {
            steps.Add("Reuse the pinned mod.io files already in the local mod library.");
        }

        if (removed.Length > 0)
        {
            steps.Add(
                $"Remove {removed.Length.ToString(CultureInfo.InvariantCulture)} mod(s) that this "
                + "shared profile does not include.");
        }

        steps.Add("The imported profile is not made active; switch to it separately.");
        steps.Add("No mod bytes, provider binaries, local mods or user files travel in the profile.");
        steps.Add("Nothing is downloaded or written until the import is confirmed.");
        var canApply = conflicts.Count == 0;
        var summary = canApply
            ? $"{request.Profile.Name} r{request.Profile.Revision.ToString(CultureInfo.InvariantCulture)} "
                + $"carries {selected.Count.ToString(CultureInfo.InvariantCulture)} mod.io mod(s) for "
                + $"DRG profile '{targetId}'."
            : "The shared DRG profile cannot be imported as it is.";
        return new SharePreview(
            canApply,
            summary,
            steps,
            request.Profile.Sources,
            downloadBytes,
            conflicts,
            warnings)
        {
            Files = rows,
            Stage = canApply
                && string.IsNullOrWhiteSpace(request.LocalTargetId)
                && targetId is not null
                    ? new ShareStagePlan(GameTargetKind.Profile, targetId)
                    : null,
            RequiresUserData = false,
        };
    }

    /// <inheritdoc />
    public async Task<ShareApplyResult> ApplyAsync(
        ShareApplyRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!TryReadPayload(request.Profile.Payload, out var payload, out var payloadError))
            return Failed(payloadError!);
        if (!string.Equals(request.Profile.GameId, GameId, StringComparison.Ordinal))
        {
            return Failed(
                $"This profile is for '{request.Profile.GameId}', not {DisplayName}.");
        }

        var providerConflicts = new List<string>();
        var providerWarnings = new List<string>();
        await integrator.RefreshProviderAsync(ct).ConfigureAwait(false);
        CheckProvider(
            payload.Integration, integrator.Snapshot(), providerConflicts, providerWarnings);
        if (providerConflicts.Count > 0)
            return Failed(string.Join(" ", providerConflicts));
        if (!request.AllowWrite)
        {
            return Failed(
                "Importing a DRG profile writes a named profile and mod library; write consent "
                + "was not granted. Re-run with --allow-write or --yes after previewing.");
        }

        var warnings = new List<string>(providerWarnings);
        var selected = Select(payload, request.Include, request.Exclude, warnings);
        var target = ResolveTargetName(request, out var targetError);
        if (target is null)
            return Failed(targetError!);

        var missingLibrary = selected.Any(mod => !LibraryReady(mod));
        if (missingLibrary)
            RequireNetworkConsent(request);

        var selectedIds = selected.Select(mod => mod.ModIoModId).ToHashSet();
        var preExisting = profiles.TryRead(target);
        if (preExisting is null && TargetExists(target))
        {
            return Failed(
                $"DRG profile '{target}' cannot be read; repair or remove it before importing.");
        }

        if (preExisting is not null)
        {
            var preRemoved = preExisting.Mods
                .Where(local => local.ModIoModId is not { } id || !selectedIds.Contains(id))
                .ToArray();
            var preUnmanaged = preRemoved
                .Where(local => !RemovalManaged(local, request.Previous, request.Replace))
                .ToArray();
            if (preUnmanaged.Length > 0)
                return Failed(RemovalConflict(target, preUnmanaged));
        }

        try
        {
            using var mutation = profiles.Lock();
            var existing = profiles.TryRead(target);
            if (existing is null && TargetExists(target))
            {
                return Failed(
                    $"DRG profile '{target}' cannot be read; repair or remove it before importing.");
            }

            var existingMods = existing?.Mods ?? [];
            var removed = existingMods
                .Where(local => local.ModIoModId is not { } id || !selectedIds.Contains(id))
                .ToArray();
            var unmanaged = removed
                .Where(local => !RemovalManaged(local, request.Previous, request.Replace))
                .ToArray();
            if (unmanaged.Length > 0)
                return Failed(RemovalConflict(target, unmanaged));

            var pins = selected
                .Select(mod => new DrgSharedModPin(
                    mod.Name,
                    mod.Enabled,
                    mod.ModIoModId,
                    mod.ModIoFileId,
                    mod.NameId,
                    mod.Version,
                    mod.Sha256,
                    mod.Size,
                    mod.ModIoDependencies ?? []))
                .ToArray();
            var materialized = await mods
                .MaterializeSharedModsLockedAsync(pins, missingLibrary, ct)
                .ConfigureAwait(false);
            var createdProfile = existing is null;
            var document = new DrgProfileDocument(
                target,
                DrgProfileDocument.CurrentSchema,
                existing?.CreatedAt ?? DateTimeOffset.UtcNow,
                materialized.Mods.ToList());
            try
            {
                profiles.Save(document);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                foreach (var path in materialized.CreatedLibraryFiles)
                    DrgConfinement.TryDeleteFile(layout.LauncherRoot, path);
                if (createdProfile)
                {
                    DrgConfinement.TryDeleteDirectory(
                        layout.LauncherRoot,
                        DrgConfinement.Relative(layout.LauncherRoot, layout.ProfileRoot(target)));
                }

                return Failed($"Cannot write DRG profile '{target}': {exception.Message}");
            }

            warnings.AddRange(materialized.Warnings);
            var applied = new List<string>();
            var previousById = existingMods
                .Where(mod => mod.ModIoModId is not null)
                .GroupBy(mod => mod.ModIoModId!.Value)
                .ToDictionary(group => group.Key, group => group.First());
            foreach (var mod in selected)
            {
                if (!previousById.TryGetValue(mod.ModIoModId, out var local))
                {
                    applied.Add($"installed {mod.Name}");
                }
                else if (local.ModIoFileId != mod.ModIoFileId
                    || !string.Equals(local.Sha256, mod.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    applied.Add($"updated {mod.Name}");
                }
                else
                {
                    applied.Add(local.Enabled == mod.Enabled
                        ? $"kept {mod.Name}"
                        : $"{(mod.Enabled ? "enabled" : "disabled")} {mod.Name}");
                }
            }

            foreach (var local in removed)
                applied.Add($"removed {local.Name}");

            return new ShareApplyResult(
                Succeeded: true,
                LocalTargetId: target,
                Detail: $"Applied {request.Profile.Name} r"
                    + $"{request.Profile.Revision.ToString(CultureInfo.InvariantCulture)} to DRG "
                    + $"profile '{target}' ({selected.Count.ToString(CultureInfo.InvariantCulture)} "
                    + "mod.io mod(s)).",
                Applied: applied,
                Warnings: warnings.Distinct(StringComparer.Ordinal).ToArray());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Failed(exception.Message);
        }
    }

    /// <inheritdoc />
    public Task<string?> FingerprintAsync(
        string localTargetId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(localTargetId))
            return Task.FromResult<string?>(null);
        var name = localTargetId.Trim();
        if (!PathSafety.TryFileStem(name, 64, out _))
            return Task.FromResult<string?>(null);
        var document = profiles.TryRead(name);
        if (document is null)
            return Task.FromResult<string?>(null);
        var projection = new
        {
            document.Name,
            Mods = document.Mods.Select(mod => new
            {
                mod.Name,
                mod.Enabled,
                mod.Sha256,
                mod.Size,
                mod.ModIoModId,
                mod.ModIoFileId,
                mod.ModIoVersion,
                Dependencies = mod.Dependencies,
                mod.PakVersion,
                mod.MountPoint,
                mod.InitSpacerig,
                mod.InitCave,
            }).ToArray(),
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(projection, Json);
        return Task.FromResult<string?>(Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    private static bool TryPortable(DrgProfileMod mod, out DrgShareMod pin)
    {
        pin = null!;
        if (mod.ModIoModId is not { } modId || mod.ModIoFileId is not { } fileId
            || modId <= 0 || fileId <= 0)
        {
            return false;
        }

        if (!TryNameId(mod.Url, out var nameId) && !TryNameId(mod.Source, out nameId))
            return false;
        var sha = mod.Sha256;
        if (sha is not { Length: 64 }
            || !sha.All(char.IsAsciiHexDigit)
            || mod.Size <= 0)
        {
            return false;
        }

        pin = new DrgShareMod(
            mod.Name,
            mod.Enabled,
            modId,
            fileId,
            nameId,
            string.IsNullOrWhiteSpace(mod.ModIoVersion) ? null : mod.ModIoVersion,
            sha.ToLowerInvariant(),
            mod.Size,
            mod.Dependencies.ToArray());
        return true;
    }

    private static bool TryNameId(string? value, out string nameId)
    {
        nameId = string.Empty;
        if (!DrgModIoLink.TryParse(value, out var link))
            return false;
        nameId = link.NameId;
        return true;
    }

    private static ShareContentEntry Entry(DrgShareMod mod) => new(
        ModKey(mod),
        mod.Name,
        ShareContentKinds.Mod,
        Version: mod.Version,
        Provider: ModIoProvider,
        ProjectId: mod.ModIoModId.ToString(CultureInfo.InvariantCulture),
        FileId: mod.ModIoFileId.ToString(CultureInfo.InvariantCulture),
        Sha256: mod.Sha256,
        Size: mod.Size,
        Required: false);

    private static string ModKey(DrgShareMod mod) => ModKey(mod.ModIoModId);

    private static string ModKey(long modId) =>
        ModIoProvider + ":" + modId.ToString(CultureInfo.InvariantCulture);

    private static ShareContentEntry ProviderReference(DrgShareIntegration integration)
    {
        var provider = PrintableToken(integration.ProviderId, 64, "drg-integration");
        var version = PrintableToken(integration.ProviderVersion, 128, "unknown");
        return new ShareContentEntry(
            "provider:" + PrintableToken(integration.ProviderId, 180, "drg-integration"),
            $"DRG integration provider {provider}",
            IntegrationProviderKind,
            Version: version,
            Provider: provider,
            ProjectId: version,
            Required: true);
    }

    private static string PrintableToken(string? value, int max, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;
        var cleaned = new string(value.Trim().Where(ch => !char.IsControl(ch)).ToArray());
        if (cleaned.Length == 0)
            return fallback;
        return cleaned.Length <= max ? cleaned : cleaned[..max].TrimEnd();
    }

    private static void CheckProvider(
        DrgShareIntegration? required,
        DrgIntegrationSnapshot snapshot,
        List<string> conflicts,
        List<string> warnings)
    {
        if (required is null)
        {
            if (snapshot.HasProvider)
            {
                warnings.Add(
                    "This profile records no DRG integration provider requirement; the installed "
                    + $"provider '{snapshot.ProviderId}' version '{snapshot.ProviderVersion}' will "
                    + "still be used when a mod pak is built locally.");
            }

            if (snapshot.Refusal is { } localRefusal)
                warnings.Add(localRefusal);
            return;
        }

        var requirement =
            $"integration provider '{required.ProviderId}' version '{required.ProviderVersion}' "
            + $"(plan {required.CacheKey})";
        if (snapshot.Refusal is { } refusal)
        {
            conflicts.Add(
                $"This DRG profile requires {requirement}. The local DRG integration point is not "
                + $"ready: {refusal} Open Modules and resolve the provider installation, then "
                + "preview again. The profile's mod files were not changed.");
            return;
        }

        if (!snapshot.HasProvider)
        {
            conflicts.Add(
                $"This DRG profile requires {requirement}, but no DRG integration provider is "
                + "installed. Open Modules and install or enable the matching provider package, "
                + "then preview again. The profile's mod files were not changed.");
            return;
        }

        if (!string.Equals(snapshot.ProviderId, required.ProviderId, StringComparison.Ordinal)
            || !string.Equals(
                snapshot.ProviderVersion, required.ProviderVersion, StringComparison.Ordinal)
            || !string.Equals(
                snapshot.CacheKey, required.CacheKey, StringComparison.OrdinalIgnoreCase)
            || (required.FilesDigest is not null
                && snapshot.Descriptor is not null
                && !string.Equals(
                    snapshot.Descriptor.FilesDigest,
                    required.FilesDigest,
                    StringComparison.OrdinalIgnoreCase)))
        {
            conflicts.Add(
                $"This DRG profile requires {requirement}, but the installed provider is "
                + $"'{snapshot.ProviderId}' version '{snapshot.ProviderVersion}' "
                + $"(plan {snapshot.CacheKey}). Open Modules and install or enable the exact "
                + "provider package that produced the profile, or remove the other provider, then "
                + "preview again. The profile's mod files were not changed.");
        }
    }

    private static IReadOnlyList<DrgShareMod> Select(
        DrgSharePayload payload,
        IReadOnlyList<string>? include,
        IReadOnlyList<string>? exclude,
        List<string> warnings)
    {
        var only = include is { Count: > 0 }
            ? include.ToHashSet(StringComparer.Ordinal)
            : null;
        var skip = exclude is { Count: > 0 }
            ? exclude.ToHashSet(StringComparer.Ordinal)
            : null;
        var selected = new List<DrgShareMod>(payload.Mods.Count);
        foreach (var mod in payload.Mods)
        {
            var id = ModKey(mod);
            if (only is not null && !only.Contains(id))
                continue;
            if (skip is not null && skip.Contains(id))
                continue;
            selected.Add(mod);
        }

        var unknown = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in (only ?? []).Concat(skip ?? []))
        {
            if (!payload.Mods.Any(mod => string.Equals(ModKey(mod), id, StringComparison.Ordinal)))
                unknown.Add(id);
        }

        if (unknown.Count > 0)
        {
            warnings.Add(
                "Ignored selection ids the profile does not declare: "
                + string.Join(", ", unknown.Order(StringComparer.Ordinal)) + ".");
        }

        return selected;
    }

    private bool LibraryReady(DrgShareMod mod)
    {
        try
        {
            var path = layout.LibraryFile(mod.Sha256);
            return mod.Size > 0 && File.Exists(path) && new FileInfo(path).Length == mod.Size;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or NotSupportedException)
        {
            return false;
        }
    }

    private static bool RemovalManaged(
        DrgProfileMod local, ShareProfileDocument? previous, bool replace)
    {
        if (replace)
            return true;
        if (local.ModIoModId is not { } id || previous is null)
            return false;
        if (!TryReadPayload(previous.Payload, out var prior, out _))
            return false;
        return prior.Mods.Any(mod => mod.ModIoModId == id);
    }

    private static string RemovalConflict(string target, IReadOnlyList<DrgProfileMod> unmanaged)
    {
        var names = unmanaged
            .Select(mod => mod.Name)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Take(3)
            .ToArray();
        var listed = string.Join(", ", names.Select(name => $"'{name}'"));
        if (unmanaged.Count > names.Length)
            listed += $", and {unmanaged.Count - names.Length} more";
        return $"DRG profile '{target}' has {unmanaged.Count.ToString(CultureInfo.InvariantCulture)} "
            + $"mod(s) this shared profile does not include ({listed}). Re-run with --replace to "
            + "overwrite the profile, or import under another profile name.";
    }

    private static void RequireNetworkConsent(ShareApplyRequest request)
    {
        var needed = new[] { ModIoApiPrefix, ModIoDownloadPrefix };
        if (request.Sources.Any)
        {
            var missing = needed.Where(prefix => !request.Sources.Allows(prefix)).ToArray();
            if (missing.Length > 0)
            {
                throw new ShareException(
                    ShareCodes.SourcesNotAllowed,
                    "This DRG profile needs mod.io source(s) the import did not grant: "
                    + string.Join(", ", missing) + ". Review the preview, then re-run with "
                    + "--allow-sources " + string.Join(",", missing) + ".");
            }

            return;
        }

        if (request.AllowNetwork)
            return;
        throw new ShareException(
            ShareCodes.SourcesNotAllowed,
            "This DRG profile downloads mod paks from: " + string.Join(", ", needed)
            + ". Re-run with --allow-network and --allow-sources for those prefixes after "
            + "reviewing the preview.");
    }

    private string? ResolveTargetName(ShareApplyRequest request, out string? error)
    {
        error = null;
        if (!string.IsNullOrWhiteSpace(request.LocalTargetId))
        {
            var requested = request.LocalTargetId.Trim();
            if (!PathSafety.TryFileStem(requested, 64, out var reason))
            {
                error = $"'{requested}' is not a valid DRG profile name: {reason}";
                return null;
            }

            return requested;
        }

        if (!string.IsNullOrWhiteSpace(request.LocalTargetName))
        {
            var named = request.LocalTargetName.Trim();
            if (PathSafety.TryFileStem(named, 64, out _))
                return named;
        }

        return SuggestedTargetName(request.Profile);
    }

    private string SuggestedTargetName(ShareProfileDocument profile)
    {
        var stem = CleanStem(profile.Name) ?? "shared";
        var candidate = stem;
        for (var suffix = 2; TargetExists(candidate); suffix++)
        {
            var tail = "-" + suffix.ToString(CultureInfo.InvariantCulture);
            var head = stem.Length + tail.Length > 64
                ? stem[..Math.Max(1, 64 - tail.Length)].TrimEnd()
                : stem;
            candidate = head + tail;
        }

        return candidate;
    }

    private static string? CleanStem(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var characters = value.Trim().Select(character =>
            char.IsControl(character)
                || character is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|'
                || character == ','
                ? ' '
                : character).ToArray();
        var cleaned = string.Join(
            ' ',
            new string(characters).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (cleaned.Length > 64)
            cleaned = cleaned[..64].TrimEnd();
        if (cleaned.Length == 0)
            return null;
        return PathSafety.TryFileStem(cleaned, 64, out _) ? cleaned : null;
    }

    private bool TargetExists(string name) =>
        Directory.Exists(layout.ProfileRoot(name)) || File.Exists(layout.ProfileFile(name));

    private static long AddBytes(long total, long size) =>
        size <= 0 || total > long.MaxValue - size ? total : total + size;

    private static bool TryReadPayload(
        ShareGamePayload gamePayload,
        out DrgSharePayload payload,
        out string? error)
    {
        payload = null!;
        error = null;
        if (!string.Equals(gamePayload.Kind, PayloadKind, StringComparison.Ordinal))
        {
            error = $"This profile uses '{gamePayload.Kind}', which this DRG adapter does not "
                + $"understand (expected '{PayloadKind}').";
            return false;
        }

        if (string.IsNullOrWhiteSpace(gamePayload.Json))
        {
            error = "The shared DRG profile payload is empty.";
            return false;
        }

        DrgSharePayload? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<DrgSharePayload>(gamePayload.Json, Json);
        }
        catch (JsonException exception)
        {
            error = $"The shared DRG profile is not valid JSON: {exception.Message}";
            return false;
        }

        if (parsed is null)
        {
            error = "The shared DRG profile payload is empty.";
            return false;
        }

        if (parsed.Mods is null)
        {
            error = "The shared DRG profile has no mod list.";
            return false;
        }

        if (parsed.Mods.Count > 10_000)
        {
            error = "The shared DRG profile declares too many mods.";
            return false;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<long>();
        var normalized = new List<DrgShareMod>(parsed.Mods.Count);
        foreach (var mod in parsed.Mods)
        {
            if (mod is null)
            {
                error = "The shared DRG profile contains a null mod entry.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(mod.Name))
            {
                error = "The shared DRG profile contains an invalid mod name: the name is empty.";
                return false;
            }

            if (!PathSafety.TryFileStem(mod.Name, 80, out var nameReason))
            {
                error = $"The shared DRG profile contains an invalid mod name: {nameReason}";
                return false;
            }

            if (!names.Add(mod.Name))
            {
                error = $"The shared DRG profile contains mod '{mod.Name}' twice.";
                return false;
            }

            if (mod.ModIoModId <= 0 || mod.ModIoFileId <= 0)
            {
                error = $"The shared DRG profile entry '{mod.Name}' does not pin an exact mod.io "
                    + "mod id and file id.";
                return false;
            }

            if (!ids.Add(mod.ModIoModId))
            {
                error = $"The shared DRG profile contains mod.io mod "
                    + $"{mod.ModIoModId.ToString(CultureInfo.InvariantCulture)} twice.";
                return false;
            }

            if (!TryValidNameId(mod.NameId))
            {
                error = $"The shared DRG profile entry '{mod.Name}' has an invalid mod.io name id.";
                return false;
            }

            var sha = mod.Sha256;
            if (sha is not { Length: 64 } || !sha.All(char.IsAsciiHexDigit))
            {
                error = $"The shared DRG profile entry '{mod.Name}' has no valid SHA-256 pin.";
                return false;
            }

            if (mod.Size <= 0)
            {
                error = $"The shared DRG profile entry '{mod.Name}' has no valid pinned size.";
                return false;
            }

            string? version = null;
            if (!string.IsNullOrWhiteSpace(mod.Version))
            {
                version = mod.Version.Trim();
                if (version.Length > 128 || version.Any(char.IsControl))
                {
                    error = $"The shared DRG profile entry '{mod.Name}' has an invalid version.";
                    return false;
                }
            }

            var dependencies = new List<long>();
            if (mod.ModIoDependencies is not null)
            {
                if (mod.ModIoDependencies.Count > 256)
                {
                    error = $"The shared DRG profile entry '{mod.Name}' has too many dependencies.";
                    return false;
                }

                foreach (var dependency in mod.ModIoDependencies)
                {
                    if (dependency <= 0)
                    {
                        error = $"The shared DRG profile entry '{mod.Name}' has an invalid mod.io "
                            + "dependency id.";
                        return false;
                    }

                    dependencies.Add(dependency);
                }
            }

            normalized.Add(new DrgShareMod(
                mod.Name,
                mod.Enabled,
                mod.ModIoModId,
                mod.ModIoFileId,
                mod.NameId,
                version,
                sha.ToLowerInvariant(),
                mod.Size,
                dependencies));
        }

        var integration = parsed.Integration;
        if (integration is not null)
        {
            if (!ValidProviderText(integration.ProviderId, 256))
            {
                error = "The shared DRG profile's integration provider id is invalid.";
                return false;
            }

            if (!ValidProviderText(integration.ProviderVersion, 256))
            {
                error = "The shared DRG profile's integration provider version is invalid.";
                return false;
            }

            if (!IsHex64(integration.CacheKey))
            {
                error = "The shared DRG profile's integration provider plan is invalid.";
                return false;
            }

            if (integration.FilesDigest is not null && !IsHex64(integration.FilesDigest))
            {
                error = "The shared DRG profile's integration provider files digest is invalid.";
                return false;
            }

            integration = integration with
            {
                CacheKey = integration.CacheKey.ToLowerInvariant(),
                FilesDigest = integration.FilesDigest?.ToLowerInvariant(),
            };
        }

        payload = parsed with { Mods = normalized, Integration = integration };
        return true;
    }

    private static bool TryValidNameId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 120
            || value.Any(char.IsControl) || value.Any(char.IsWhiteSpace))
        {
            return false;
        }

        foreach (var character in value)
        {
            if (character is '/' or '\\' or '#' or '?')
                return false;
        }

        return DrgModIoLink.TryParse("https://mod.io/g/drg/m/" + value, out var link)
            && string.Equals(link.NameId, value, StringComparison.Ordinal);
    }

    private static bool ValidProviderText(string? value, int max) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= max
        && !value.Any(char.IsControl)
        && value.Trim().Length == value.Length;

    private static bool IsHex64(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static ShareApplyResult Failed(string detail) =>
        new(false, null, detail, [], []);
}
