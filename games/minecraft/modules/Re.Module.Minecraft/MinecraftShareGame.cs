using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Abi;
using Re.Application.Reconciliation;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Eco.Minecraft.Packs;
using Re.GameKit;
using Re.Kernel;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Module.Minecraft;

// Both the game menu and the sharing page describe what CaptureAsync will export.
// Pending mods can be shown in the editor but must not inflate the shared count.
internal readonly record struct MinecraftInstanceContent(
    MinecraftPackDesiredState? Pack, MinecraftModDesiredState? Mods)
{
    public int ShareCount => Pack?.Active is { } pack
        ? pack.Downloads.Count + pack.Overrides.Count
        : Mods?.Active?.Recipe.Items.Count ?? 0;

    public static async ValueTask<MinecraftInstanceContent> ReadAsync(
        IStore store, string instanceId, CancellationToken ct) => new(
        await store.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, instanceId), ct).ConfigureAwait(false),
        await store.GetAsync<MinecraftModDesiredState>(
            new EntityRef(MinecraftModDesiredState.ComponentId, instanceId), ct).ConfigureAwait(false));
}

/// <summary>Minecraft's contribution to game-neutral shared profiles. A target is one local
/// instance; a capture writes its active pack generation (or a projection of a hand-built instance)
/// as a deterministic <c>.mrpack</c> attachment and names the hosts a later import may reach. An
/// apply recreates the same instance shape, imports the archive through the pack desired-state
/// workflow, stages its overrides, reconciles its downloads under the caller's consent, and only
/// then promotes that generation to active.</summary>
internal sealed class MinecraftShareGame(
    Func<IStore> store,
    MinecraftPlugin minecraft,
    KernelWorkspace workspace,
    IReconciliationWorkflow reconciliation,
    MinecraftContentDeployment? deployment = null,
    string? scratchDirectory = null) : IShareGame, IShareGamePayloadContract
{
    private readonly string _scratchDirectory = string.IsNullOrWhiteSpace(scratchDirectory)
        ? Path.Combine(workspace.Root, ".rook-minecraft-scratch")
        : Path.GetFullPath(scratchDirectory);

    internal const string GameIdentifier = "eco:minecraft";

    /// <summary>The payload keeps the game-owned mrpack identity and attachment format; the
    /// per-file content view travels separately as the normalized manifest. Callers therefore treat
    /// the payload JSON as opaque and compare manifest entries, not payload references.</summary>
    public SharePayloadContract PayloadContract =>
        SharePayloadContract.GameOwned("Minecraft share payload is game-owned");

    internal const string PayloadKind = "minecraft.mrpack";
    internal const string PackFormat = "mrpack";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private MinecraftInstanceRegistry Instances() => new(store());

    private MinecraftPackRegistry Packs() =>
        minecraft.PackRegistry(logical => WorldFileExists(workspace.World, logical));

    private MinecraftModRegistry Mods() => minecraft.CreateModRegistry(store());

    /// <inheritdoc />
    public string GameId => GameIdentifier;

    /// <inheritdoc />
    public string DisplayName => "Minecraft";

    /// <inheritdoc />
    public async Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
        CancellationToken ct = default)
    {
        var instances = await Instances().ListAsync(ct).ConfigureAwait(false);
        var source = store();
        var targets = new List<ShareLocalTarget>(instances.Count);
        foreach (var instance in instances)
        {
            var content = await MinecraftInstanceContent.ReadAsync(source, instance.Id, ct).ConfigureAwait(false);
            targets.Add(new ShareLocalTarget(
                GameId,
                DisplayName,
                instance.Id,
                instance.DisplayName,
                instance.GameVersion,
                LoaderDetail(instance.Loader),
                content.ShareCount));
        }
        return targets;
    }

    /// <inheritdoc />
    public async Task<ShareCapture> CaptureAsync(
        ShareCaptureRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var instance = await Instances().GetAsync(request.Target.Id, ct).ConfigureAwait(false)
            ?? throw new ShareException(
                ShareCodes.ProfileNotFound,
                $"Minecraft instance '{request.Target.Id}' no longer exists.");

        var packs = Packs();
        var state = await packs.GetAsync(instance.Id, ct).ConfigureAwait(false);
        PackGenerationRecipe recipe;
        PackProvenance provenance;
        if (state?.Active is { } active)
        {
            recipe = active;
            provenance = state.Provenance;
        }
        else
        {
            var modState = await Mods().GetAsync(instance.Id, ct).ConfigureAwait(false);
            recipe = InstancePackProjection.Project(instance, modState?.Active?.Recipe);
            provenance = InstancePackProjection.Provenance(instance);
        }

        var embedded = PackDesiredStatePlanner.EmbeddedBlobPromises(recipe, PackFormat);
        Func<string, Stream>? openBlob = null;
        if (embedded.Count != 0)
        {
            var content = new ContentStore(
                workspace.StoreRoots, workspace.StoreCapacities ?? []);
            var missing = embedded.Count(promise =>
                !BlobId.TryParse(promise, out var id) || !content.Has(id));
            if (missing != 0)
            {
                throw new ShareException(
                    ShareCodes.ApplyFailed,
                    $"The active generation of '{instance.Id}' carries {missing} override file(s) "
                    + "whose bytes the launcher content store no longer holds, so the shared profile "
                    + "would be missing them. Re-import the pack into the instance to restore those "
                    + "bytes, then share it again.");
            }
            openBlob = promise =>
            {
                var path = content.PathOf(BlobId.Parse(promise));
                return File.Exists(path)
                    ? File.OpenRead(path)
                    : throw new ShareException(
                        ShareCodes.ApplyFailed,
                        $"The content store no longer holds override blob '{promise}', so the "
                        + "shared pack would be incomplete. Re-import the pack, then share it again.");
            };
        }

        byte[] archive;
        try
        {
            archive = PackDesiredStatePlanner.Export(recipe, provenance, PackFormat, openBlob);
        }
        catch (PackResolutionException exception)
        {
            throw new ShareException(ShareCodes.ApplyFailed, exception.Message);
        }

        var attachmentPath = $"minecraft/{instance.Id}.{PackFormat}";
        var attachment = new ShareAttachment(
            attachmentPath,
            Convert.ToHexStringLower(SHA256.HashData(archive)),
            archive.LongLength,
            Convert.ToBase64String(archive));

        var payload = new MinecraftSharePayload(
            PackFormat,
            attachmentPath,
            instance.GameVersion,
            instance.Loader?.Uid,
            instance.Loader?.Version,
            instance.DisplayName);

        var sources = DeclaredSources(recipe);
        var bytes = recipe.Downloads.Sum(download => download.ExactSize)
            + recipe.Overrides.Sum(item => item.ExactSize);
        var warning = request.IncludeUserFiles && state?.Active is null
            ? "User-owned files (configs, saves, screenshots) are not captured from an instance "
                + "built by hand; only its game, loader and active mod set travel in the profile."
            : null;

        return new ShareCapture(
            new ShareGamePayload(PayloadKind, JsonSerializer.Serialize(payload, Json)),
            [attachment],
            sources,
            bytes,
            warning)
        {
            Manifest = Manifest(recipe, instance),
        };
    }

    /// <inheritdoc />
    public async Task<SharePreview> PreviewAsync(
        SharePreviewRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.PreserveLocalAdditions)
        {
            return new SharePreview(
                false,
                "Minecraft pack generations are exact desired state, so local extra mods cannot "
                + "be preserved safely across an update.",
                [],
                request.Profile.Sources,
                0,
                ["This Minecraft adapter cannot safely preserve local additions; turn the "
                    + "option off or apply the exact pack."],
                [])
            {
                PreserveLocalAdditionsSupported = false,
                RefusalCode = ShareCodes.PreserveUnsupported,
            };
        }
        var steps = new List<string>();
        var conflicts = new List<string>();
        var warnings = new List<string>();
        var downloadBytes = 0L;

        MinecraftSharePayload? payload = null;
        ShareAttachment? attachment = null;
        try
        {
            payload = ReadPayload(request.Profile);
            attachment = FindAttachment(request.Profile, payload.Attachment);
        }
        catch (ShareException exception)
        {
            conflicts.Add(exception.Message);
        }

        if (!string.Equals(request.Profile.GameId, GameId, StringComparison.Ordinal))
        {
            conflicts.Add(
                $"No installed share adapter owns game '{request.Profile.GameId}'; this profile "
                + "cannot be applied by the Minecraft adapter.");
        }

        if (payload is not null)
        {
            if (!string.Equals(payload.Format, PackFormat, StringComparison.OrdinalIgnoreCase))
            {
                conflicts.Add(
                    $"The profile declares pack format '{payload.Format}', but this adapter only "
                    + $"knows '{PackFormat}'.");
            }
            if (string.IsNullOrWhiteSpace(payload.GameVersion))
                conflicts.Add("The profile declares no Minecraft game version.");
            if (!ValidateLoader(payload, out var loaderProblem) && loaderProblem is not null)
                conflicts.Add(loaderProblem);

            var targetId = string.IsNullOrWhiteSpace(request.LocalTargetId)
                ? SuggestedTargetId(request.Profile)
                : request.LocalTargetId;
            steps.Add(
                $"Create or reuse Minecraft instance '{targetId}' for {DisplayName} "
                + $"{payload.GameVersion}.");
        }

        if (attachment is not null)
        {
            var archivePath = await WriteTempArchiveAsync(attachment, ct).ConfigureAwait(false);
            try
            {
                var pack = await PackArchive.InspectAsync(archivePath, null, ct).ConfigureAwait(false);
                downloadBytes = pack.Downloads.Sum(download => download.ExactSize);
                conflicts.AddRange(pack.Conflicts);
                steps.Add($"Fetch {pack.Downloads.Count} file(s) declared by the pack.");
                if (pack.Overrides.Count > 0)
                {
                    steps.Add(
                        $"Write {pack.Overrides.Count} override(s) embedded in the pack.");
                    if (!request.Replace)
                    {
                        warnings.Add(
                            "An override that already exists in the target instance needs "
                            + "replacement consent (--replace) before it can be imported.");
                    }
                }
                steps.Add("Activate the imported generation and select the instance.");
                if (string.IsNullOrWhiteSpace(payload?.GameVersion))
                {
                    var minecraftRoot = pack.ComponentRoots.FirstOrDefault(
                        root => root.Uid == ReLib.Meta.Abstractions.WellKnownUids.Minecraft);
                    if (minecraftRoot is not null)
                        steps.Add($"Pack pins Minecraft {minecraftRoot.Version}.");
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                conflicts.Add(exception.Message);
            }
            finally
            {
                DeleteIfPresent(archivePath);
            }
        }
        else if (conflicts.Count == 0)
        {
            conflicts.Add("The profile carries no readable .mrpack attachment.");
        }

        var canApply = conflicts.Count == 0;
        var summary = canApply
            ? $"Import {payload!.InstanceName} ({payload.GameVersion}) as a local Minecraft instance."
            : "The profile cannot be imported into Minecraft as it is.";
        return new SharePreview(
            canApply,
            summary,
            steps,
            request.Profile.Sources,
            downloadBytes,
            conflicts,
            warnings)
        {
            Files = await FileChangesAsync(request, ct).ConfigureAwait(false),
            Stage = canApply
                && payload is not null
                && string.IsNullOrWhiteSpace(request.LocalTargetId)
                ? new ShareStagePlan(
                    GameTargetKind.Instance,
                    SuggestedTargetId(request.Profile),
                    StageOptions(payload))
                : null,
        };
    }

    /// <summary>The platform creates the staging instance from the profile's own version and
    /// loader, so the adapter reuses it instead of inventing a second target.</summary>
    private static IReadOnlyDictionary<string, string> StageOptions(
        MinecraftSharePayload payload)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["version"] = payload.GameVersion,
        };
        if (!string.IsNullOrWhiteSpace(payload.LoaderUid)
            && !string.IsNullOrWhiteSpace(payload.LoaderVersion))
        {
            options["loaderUid"] = payload.LoaderUid;
            options["loaderVersion"] = payload.LoaderVersion;
        }
        return options;
    }

    /// <inheritdoc />
    public async Task<ShareApplyResult> ApplyAsync(
        ShareApplyRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.PreserveLocalAdditions)
        {
            throw new ShareException(
                ShareCodes.PreserveUnsupported,
                "Minecraft pack generations are exact desired state, so local extra mods cannot "
                + "be preserved safely across an update.");
        }
        if (!request.AllowWrite)
        {
            return Failed(
                "Local writes were not granted. Re-run with --allow-write to create or update the "
                + "instance.");
        }

        var applied = new List<string>();
        var warnings = new List<string>();
        string? targetId = null;
        try
        {
            var payload = ReadPayload(request.Profile);
            var attachment = FindAttachment(request.Profile, payload.Attachment);
            var archivePath = await WriteTempArchiveAsync(attachment, ct).ConfigureAwait(false);
            try
            {
                targetId = string.IsNullOrWhiteSpace(request.LocalTargetId)
                    ? SuggestedTargetId(request.Profile)
                    : request.LocalTargetId;
                var instances = Instances();
                var instance = await instances.GetAsync(targetId, ct).ConfigureAwait(false);
                if (instance is null)
                {
                    instance = await instances.CreateAsync(
                        new CreateMinecraftInstance(
                            MinecraftInstanceRules.Slug(targetId, nameof(targetId)),
                            request.LocalTargetName
                                ?? (string.IsNullOrWhiteSpace(payload.InstanceName)
                                    ? request.Profile.Name
                                    : payload.InstanceName),
                            payload.GameVersion,
                            PayloadLoader(payload)),
                        ct).ConfigureAwait(false);
                    applied.Add($"instance:{instance.Id}:created");
                }
                else
                {
                    applied.Add($"instance:{instance.Id}:reused");
                }
                targetId = instance.Id;

                var pack = await PackArchive.InspectAsync(archivePath, null, ct).ConfigureAwait(false);
                var selection = Select(pack, request.Include, request.Exclude);
                if (selection.Error is not null)
                {
                    return new ShareApplyResult(
                        false, targetId, selection.Error, applied, warnings);
                }
                pack = selection.Pack;
                warnings.AddRange(pack.Conflicts);
                var packs = Packs();
                var pending = await packs.ImportAsync(
                    instance.Id,
                    pack,
                    new PackImportOptions(
                        AllowUserOwnedOverrides: request.AllowUserData,
                        ReplaceExisting: request.Replace || request.Force),
                    provenance: null,
                    ct: ct).ConfigureAwait(false);
                applied.Add($"pack:r{pending.State.Revision}:{pending.Recipe.Generation}");

                if (pending.Recipe.Overrides.Count > 0)
                {
                    var steps = await packs.OverrideStepsAsync(instance.Id, pending.Recipe, ct)
                        .ConfigureAwait(false);
                    var staged = await reconciliation.StageOverridesAsync(
                        new ReconciliationTarget(instance.Id, MinecraftPlugin.Kind),
                        archivePath,
                        steps,
                        ct).ConfigureAwait(false);
                    if (!staged.Succeeded)
                    {
                        return new ShareApplyResult(
                            false,
                            instance.Id,
                            "Staging the pack overrides failed; the previous generation remains "
                            + "active. Failed steps: " + Failures(staged),
                            applied,
                            warnings);
                    }
                    applied.Add($"overrides:{staged.Applied}");
                }

                var granted = request.Sources.Any
                    ? request.Sources
                    : request.AllowNetwork
                        ? ShareSourceConsent.All
                        : ShareSourceConsent.None;
                var consent = granted.AllDeclared
                    ? ReconciliationSourceConsent.All
                    : new ReconciliationSourceConsent(false, granted.Prefixes.ToArray());
                var result = await reconciliation.InstallAsync(
                    new ReconciliationApplyRequest(
                        new ReconciliationTarget(instance.Id, MinecraftPlugin.Kind),
                        consent,
                        []),
                    ct).ConfigureAwait(false);
                if (!result.Succeeded)
                {
                    return new ShareApplyResult(
                        false,
                        instance.Id,
                        "Materializing the pack downloads failed; the previous generation remains "
                        + "active. Failed steps: " + Failures(result)
                        + (result.UnconsentedSources.Count == 0
                            ? string.Empty
                            : " Unconsented sources: "
                                + string.Join(", ", result.UnconsentedSources) + "."),
                        applied,
                        warnings);
                }
                applied.Add($"downloads:{result.Applied}");

                if (deployment is not null)
                {
                    var plan = await deployment.PlanAsync(
                            instance.Id, ContentDeploymentMethods.Copy, ct)
                        .ConfigureAwait(false);
                    await deployment.ApplyAsync(
                        new ContentDeploymentRequest(
                            instance.Id,
                            Confirmed: true,
                            Method: ContentDeploymentMethods.Copy,
                            ExpectedPlanHash: plan.PlanHash),
                        progress: null,
                        ct).ConfigureAwait(false);
                }
                await PackAssetDelivery.SeedAsync(workspace, instance.StorageRoot, pending.Recipe, ct)
                    .ConfigureAwait(false);
                await packs.ConfirmAppliedAsync(
                    instance.Id,
                    pending.State.Revision,
                    pending.Recipe.Generation,
                    ct).ConfigureAwait(false);
                applied.Add($"pack:active:r{pending.State.Revision}");
                await instances.SelectAsync(instance.Id, ct).ConfigureAwait(false);
                applied.Add($"selected:{instance.Id}");

                return new ShareApplyResult(
                    true,
                    instance.Id,
                    $"Materialized '{pack.Name} {pack.Version}' as Minecraft instance "
                    + $"'{instance.Id}'.",
                    applied,
                    warnings);
            }
            finally
            {
                DeleteIfPresent(archivePath);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new ShareApplyResult(false, targetId, exception.Message, applied, warnings);
        }
    }

    /// <inheritdoc />
    public async Task<string?> FingerprintAsync(
        string localTargetId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localTargetId);
        var instance = await Instances().GetAsync(localTargetId, ct).ConfigureAwait(false);
        if (instance is null)
            return null;

        var pack = await Packs().GetAsync(instance.Id, ct).ConfigureAwait(false);
        var canonical = string.Join(
            '\n',
            instance.Id,
            instance.GameVersion,
            instance.Loader?.Uid ?? string.Empty,
            instance.Loader?.Version ?? string.Empty,
            pack?.ActiveGeneration ?? string.Empty,
            pack?.Revision.ToString(CultureInfo.InvariantCulture) ?? "0",
            instance.DesiredModRevision.ToString(CultureInfo.InvariantCulture));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static ShareContentManifest Manifest(
        PackGenerationRecipe recipe,
        MinecraftInstance instance)
    {
        var entries = new List<ShareContentEntry>(
            recipe.Downloads.Count + recipe.Overrides.Count);
        foreach (var download in recipe.Downloads)
        {
            entries.Add(new ShareContentEntry(
                download.Target,
                Path.GetFileName(download.Target),
                ShareContentKinds.Mod,
                Version: download.ProviderVersionId,
                Provider: download.ProviderProjectId is null ? "pack" : "curseforge",
                ProjectId: download.ProviderProjectId,
                FileId: download.ProviderVersionId,
                Sha256: Sha256(download.Promise),
                Size: download.ExactSize,
                Required: true,
                Source: download.Mirrors.FirstOrDefault()?.Host));
        }
        foreach (var over in recipe.Overrides)
        {
            entries.Add(new ShareContentEntry(
                over.Target,
                Path.GetFileName(over.Target),
                ShareContentKinds.Override,
                Sha256: Sha256(over.Promise),
                Size: over.ExactSize,
                Required: false));
        }
        return new ShareContentManifest(
            entries.OrderBy(entry => entry.Id, StringComparer.Ordinal).ToArray(),
            "exact",
            instance.GameVersion,
            instance.Loader?.Uid);
    }

    private static string? Sha256(string promise) =>
        promise.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
            ? promise["sha256:".Length..].ToLowerInvariant()
            : null;

    private async Task<IReadOnlyList<ShareFileChange>> FileChangesAsync(
        SharePreviewRequest request,
        CancellationToken ct)
    {
        var manifest = request.Profile.Manifest;
        if (manifest is null || manifest.Entries.Count == 0)
            return [];

        PackGenerationRecipe? active = null;
        if (!string.IsNullOrWhiteSpace(request.LocalTargetId))
        {
            var targetId = request.LocalTargetId;
            if (await Instances().GetAsync(targetId, ct).ConfigureAwait(false) is { } instance)
            {
                active = (await Packs().GetAsync(instance.Id, ct).ConfigureAwait(false))?.Active;
            }
        }

        var existing = active is null
            ? new Dictionary<string, PlannedPackDownload>(StringComparer.OrdinalIgnoreCase)
            : active.Downloads.ToDictionary(
                download => download.Target, StringComparer.OrdinalIgnoreCase);
        var existingOverrides = active is null
            ? new Dictionary<string, PlannedPackOverride>(StringComparer.OrdinalIgnoreCase)
            : active.Overrides.ToDictionary(
                over => over.Target, StringComparer.OrdinalIgnoreCase);
        var changes = new List<ShareFileChange>(manifest.Entries.Count);
        var incoming = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in manifest.Entries)
        {
            incoming.Add(entry.Id);
            var hasDownload = existing.TryGetValue(entry.Id, out var download);
            var hasOverride = existingOverrides.TryGetValue(entry.Id, out var over);
            var present = hasDownload || hasOverride;
            var same = hasDownload
                ? SameDigest(entry.Sha256, download!.Promise)
                : hasOverride && SameDigest(entry.Sha256, over!.Promise);
            changes.Add(new ShareFileChange(
                entry.Id,
                present ? same ? ShareFileChanges.Keep : ShareFileChanges.Update
                    : ShareFileChanges.Add,
                entry.Name,
                entry.Version,
                entry.Size,
                entry.Required,
                Trusted: entry.Sha256 is not null,
                Reason: present && !same && request.Replace
                    ? null
                    : present && !same
                        ? "needs --replace to overwrite the existing file"
                        : null));
        }

        foreach (var download in existing.Values)
        {
            if (incoming.Add(download.Target))
            {
                changes.Add(new ShareFileChange(
                    download.Target, ShareFileChanges.Remove,
                    Path.GetFileName(download.Target), null, download.ExactSize,
                    Required: false, Trusted: true));
            }
        }
        foreach (var over in existingOverrides.Values)
        {
            if (incoming.Add(over.Target))
            {
                changes.Add(new ShareFileChange(
                    over.Target, ShareFileChanges.Remove,
                    Path.GetFileName(over.Target), null, over.ExactSize,
                    Required: false, Trusted: true));
            }
        }
        return changes.OrderBy(change => change.Id, StringComparer.Ordinal).ToArray();
    }

    private static bool SameDigest(string? sha256, string promise) =>
        sha256 is not null
        && promise.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
        && string.Equals(
            sha256, promise["sha256:".Length..], StringComparison.OrdinalIgnoreCase);

    private static (InspectedPack Pack, string? Error) Select(
        InspectedPack pack,
        IReadOnlyList<string>? include,
        IReadOnlyList<string>? exclude)
    {
        var includeIds = include?.ToHashSet(StringComparer.OrdinalIgnoreCase)
            ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var excludeIds = exclude?.ToHashSet(StringComparer.OrdinalIgnoreCase)
            ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (includeIds.Count == 0 && excludeIds.Count == 0)
            return (pack, null);
        var known = pack.Downloads.Select(download => download.Target)
            .Concat(pack.Overrides.Select(over => over.Target))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unknown = includeIds.Concat(excludeIds).Where(id => !known.Contains(id)).ToArray();
        if (unknown.Length != 0)
        {
            return (pack,
                "The profile has no content entry: " + string.Join(", ", unknown)
                + ". Run 'rl share preview' to list its exact ids.");
        }

        static bool Keep(
            string target,
            HashSet<string> includeIds,
            HashSet<string> excludeIds) =>
            (includeIds.Count == 0 || includeIds.Contains(target))
            && !excludeIds.Contains(target);
        return (pack with
        {
            Downloads = pack.Downloads.Where(download =>
                Keep(download.Target, includeIds, excludeIds)).ToArray(),
            Overrides = pack.Overrides.Where(over =>
                Keep(over.Target, includeIds, excludeIds)).ToArray(),
        }, null);
    }

    private static MinecraftSharePayload ReadPayload(ShareProfileDocument document)
    {
        if (!string.Equals(document.Payload.Kind, PayloadKind, StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"The profile carries '{document.Payload.Kind}', not the '{PayloadKind}' payload "
                + "this Minecraft adapter writes.");
        }
        try
        {
            return JsonSerializer.Deserialize<MinecraftSharePayload>(document.Payload.Json, Json)
                ?? throw new ShareException(
                    ShareCodes.InvalidProfile,
                    "The Minecraft share payload is empty.");
        }
        catch (JsonException exception)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "The Minecraft share payload is not readable: " + exception.Message);
        }
    }

    private static ShareAttachment FindAttachment(
        ShareProfileDocument document, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "The Minecraft share payload names no .mrpack attachment.");
        }
        return document.Attachments.FirstOrDefault(attachment => string.Equals(
                   attachment.Path, path, StringComparison.OrdinalIgnoreCase))
            ?? throw new ShareException(
                ShareCodes.InvalidProfile,
                $"The profile declares '{path}' but carries no such attachment.");
    }

    private async Task<string> WriteTempArchiveAsync(
        ShareAttachment attachment, CancellationToken ct)
    {
        if (attachment.Data is null)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"Attachment '{attachment.Path}' has no bytes in this profile.");
        }
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(attachment.Data);
        }
        catch (FormatException)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"Attachment '{attachment.Path}' is not valid base64.");
        }
        if (bytes.LongLength != attachment.Size)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"Attachment '{attachment.Path}' is {bytes.LongLength} bytes but declares "
                + $"{attachment.Size}.");
        }
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(hash, attachment.Sha256, StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"Attachment '{attachment.Path}' does not match its SHA-256.");
        }

        var root = _scratchDirectory;
        Directory.CreateDirectory(root);
        var name = $"rook-share-{Guid.NewGuid():N}.{PackFormat}";
        using var set = new ConfinedFileSet(root);
        set.Write(name, bytes);
        await set.CommitAsync(ct).ConfigureAwait(false);
        return Path.Combine(root, name);
    }

    private static void DeleteIfPresent(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
    }

    private static IReadOnlyList<ShareSource> DeclaredSources(PackGenerationRecipe recipe)
    {
        var sources = new List<ShareSource>();
        var prefixes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mirror in recipe.Downloads.SelectMany(download => download.Mirrors))
        {
            if (!string.Equals(mirror.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                continue;
            var prefix = mirror.IsDefaultPort
                ? $"{mirror.Scheme}://{mirror.Host}/"
                : $"{mirror.Scheme}://{mirror.Host}:{mirror.Port}/";
            if (prefixes.Add(prefix))
            {
                sources.Add(new ShareSource(
                    "https",
                    prefix,
                    "Download the mod files this profile pins."));
            }
        }
        if (prefixes.Add("https://"))
        {
            sources.Add(new ShareSource(
                "https",
                "https://",
                "Download the Minecraft version and loader this profile pins."));
        }
        return sources;
    }

    private static string LoaderDetail(MinecraftLoader? loader) =>
        loader is null ? "vanilla" : $"{loader.Uid} {loader.Version}";

    private static bool WorldFileExists(string world, string logicalTarget)
    {
        var segments = logicalTarget.Split(
            ['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return segments.Length != 0 && File.Exists(Path.Combine([world, .. segments]));
    }

    private static bool ValidateLoader(
        MinecraftSharePayload payload, out string? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(payload.LoaderUid)
            && string.IsNullOrWhiteSpace(payload.LoaderVersion))
            return true;
        if (string.IsNullOrWhiteSpace(payload.LoaderUid)
            || string.IsNullOrWhiteSpace(payload.LoaderVersion))
        {
            problem = "The profile declares an incomplete loader (a uid and a version are both "
                + "required).";
            return false;
        }
        try
        {
            _ = MinecraftInstanceRules.Loader(
                new MinecraftLoader(payload.LoaderUid, payload.LoaderVersion), "loader");
            return true;
        }
        catch (ArgumentException exception)
        {
            problem = exception.Message;
            return false;
        }
    }

    private static MinecraftLoader? PayloadLoader(MinecraftSharePayload payload)
    {
        if (!ValidateLoader(payload, out var problem))
            throw new ShareException(ShareCodes.InvalidProfile, problem!);
        return string.IsNullOrWhiteSpace(payload.LoaderUid)
            ? null
            : new MinecraftLoader(payload.LoaderUid, payload.LoaderVersion!);
    }

    private static string SuggestedTargetId(ShareProfileDocument document)
    {
        var slug = CanonicalSlug(document.Name)
            ?? CanonicalSlug(document.ProfileId)
            ?? "shared";
        if (slug.Length > 48)
            slug = slug[..48].TrimEnd('-');
        return $"share-{slug}-r{document.Revision}";
    }

    private static string? CanonicalSlug(string value)
    {
        try
        {
            return MinecraftInstanceRules.Canonicalize(value, nameof(value));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string Failures(ReconciliationApplyResult result) =>
        result.Failed.Count == 0
            ? "none"
            : string.Join("; ", result.Failed.Select(failure => $"{failure.Step.Value}: {failure.Code}"));

    private static ShareApplyResult Failed(string detail) =>
        new(false, null, detail, [], []);

    /// <summary>The game-owned schema written into <see cref="ShareGamePayload.Json"/>.</summary>
    internal sealed record MinecraftSharePayload(
        string Format,
        string Attachment,
        string GameVersion,
        string? LoaderUid,
        string? LoaderVersion,
        string InstanceName);
}
