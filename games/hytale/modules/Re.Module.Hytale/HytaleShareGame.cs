using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Eco.Hytale;
using Re.Product.Sharing;

namespace Re.Module.Hytale;

/// <summary>One catalog mod a shared Hytale profile pins. Only identity and the enabled bit
/// travel; the file itself is fetched by the receiving machine through the existing catalog
/// paths, and no game byte or world is part of a profile.</summary>
internal sealed record HytaleShareMod(
    string Provider,
    string ProjectId,
    string? FileId,
    string? Version,
    string? Name,
    string? FileName,
    string? Sha256 = null,
    long Size = 0,
    bool Enabled = true)
{
    /// <summary>The stable <c>source:project</c> id used by the manifest and the payload.</summary>
    public string Key => $"{Provider}:{ProjectId}";
}

/// <summary>The portable Hytale mod profile. It records the instance facts a receiver needs to
/// judge compatibility, plus the exact catalog file each mod was installed from. It never carries
/// mod bytes, saves or worlds.</summary>
internal sealed record HytaleSharePayload(
    string InstanceName,
    string? Branch,
    string? Build,
    string? GameVersion,
    IReadOnlyList<HytaleShareMod> Mods);

/// <summary>Hytale's contribution to shared profiles. A target is one launcher instance; capture
/// writes only catalog ids, pinned file ids and the enabled set, and apply installs the same pins
/// through <see cref="HytaleModsService"/> after the platform's consent. Mods outside the profile
/// and local file-only mods are left untouched.</summary>
internal sealed class HytaleShareGame(
    HytaleGame game,
    HytaleModsService mods) : IShareGame, IShareGamePayloadContract
{
    /// <summary>The adapter's payload schema name; a new format is a new string.</summary>
    internal const string PayloadKind = "hytale/mods-v1";

    internal const string GameIdentifier = HytaleGameStatus.EcosystemId;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public string GameId => GameIdentifier;

    /// <inheritdoc />
    public string DisplayName => "Hytale";

    /// <inheritdoc />
    public SharePayloadContract PayloadContract => SharePayloadContract.Normalized;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
        CancellationToken ct = default)
    {
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var targets = new List<ShareLocalTarget>(document.Instances.Count);
        foreach (var instance in document.Instances)
        {
            ct.ThrowIfCancellationRequested();
            var catalog = CatalogMods(mods.Installed(instance));
            targets.Add(new ShareLocalTarget(
                GameId,
                DisplayName,
                instance.Id,
                instance.Name,
                HytaleGameVersion.Detect(instance),
                $"{catalog.Count.ToString(CultureInfo.InvariantCulture)} catalog mods, "
                + $"{catalog.Count(mod => mod.Enabled).ToString(CultureInfo.InvariantCulture)} "
                + $"enabled, {instance.Branch} build {instance.Build ?? "latest"}",
                catalog.Count));
        }

        return targets;
    }

    /// <inheritdoc />
    public async Task<ShareCapture> CaptureAsync(
        ShareCaptureRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        var instance = await FindInstanceAsync(request.Target.Id, ct).ConfigureAwait(false)
            ?? throw new ShareException(
                ShareCodes.ProfileNotFound,
                $"Hytale has no instance '{request.Target.Id}'.");
        var installed = mods.Installed(instance);
        var catalog = CatalogMods(installed);
        var locals = installed.Count - catalog.Count;
        var payload = new HytaleSharePayload(
            instance.Name,
            instance.Branch,
            instance.Build,
            HytaleGameVersion.Detect(instance),
            catalog.Select(mod => new HytaleShareMod(
                mod.Source,
                mod.ProjectId,
                string.IsNullOrWhiteSpace(mod.FileId) ? null : mod.FileId,
                string.IsNullOrWhiteSpace(mod.Version) ? null : mod.Version,
                mod.Name,
                mod.FileName,
                mod.Sha256,
                mod.SizeBytes ?? 0,
                mod.Enabled)).ToArray());
        var text = JsonSerializer.Serialize(payload, Json);
        var entries = catalog
            .Select(mod => new ShareContentEntry(
                $"{mod.Source}:{mod.ProjectId}",
                mod.Name,
                ShareContentKinds.Mod,
                Version: string.IsNullOrWhiteSpace(mod.Version) ? null : mod.Version,
                Provider: mod.Source,
                ProjectId: mod.ProjectId,
                FileId: string.IsNullOrWhiteSpace(mod.FileId) ? null : mod.FileId,
                Sha256: mod.Sha256,
                Size: mod.SizeBytes ?? 0,
                Required: false)
            {
                InstallHint = string.IsNullOrWhiteSpace(mod.FileName) ? null : mod.FileName,
            })
            .OrderBy(entry => entry.Id, StringComparer.Ordinal)
            .ToArray();
        var warnings = new List<string>();
        if (locals > 0)
        {
            warnings.Add(
                $"{locals.ToString(CultureInfo.InvariantCulture)} local mod(s) are not catalog-backed "
                + "and do not travel in the profile; the receiving instance needs the same files.");
        }

        if (catalog.Count == 0)
        {
            warnings.Add(
                "This instance has no catalog-installed mods, so the profile carries no downloads.");
        }

        if (catalog.Any(mod => string.IsNullOrWhiteSpace(mod.FileId)))
        {
            warnings.Add(
                "At least one mod has no recorded file id; a receiver would resolve its newest "
                + "compatible file instead of the exact one.");
        }

        var manifest = new ShareContentManifest(
            entries,
            "exact",
            payload.GameVersion);

        return new ShareCapture(
            new ShareGamePayload(PayloadKind, text)
            {
                References = entries,
            },
            Attachments: [],
            Sources: DeclaredSources(catalog.Select(mod => mod.Source)),
            ApproximateBytes: Encoding.UTF8.GetByteCount(text),
            Warning: warnings.Count == 0 ? null : string.Join(" ", warnings))
        {
            Manifest = manifest,
        };
    }

    /// <inheritdoc />
    public async Task<SharePreview> PreviewAsync(
        SharePreviewRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var steps = new List<string>();
        var conflicts = new List<string>();
        var warnings = new List<string>();
        if (!TryReadPayload(request.Profile.Payload, out var payload, out var error))
        {
            return new SharePreview(
                CanApply: false,
                "The shared Hytale profile cannot be read.",
                steps,
                request.Profile.Sources,
                DownloadBytes: 0,
                Conflicts: [error!],
                Warnings: warnings);
        }

        var selected = Select(payload, request.Include, request.Exclude, warnings);
        var instance = await TryResolveAsync(request.LocalTargetId, ct).ConfigureAwait(false);
        if (instance is null)
        {
            conflicts.Add(request.LocalTargetId is null
                ? "No Hytale instance is selected; pass the instance this profile should land in."
                : $"No Hytale instance matches '{request.LocalTargetId}'.");
        }

        IReadOnlyList<HytaleInstalledMod> installed = instance is null
            ? []
            : CatalogMods(mods.Installed(instance));
        var byKey = installed.ToDictionary(mod => $"{mod.Source}:{mod.ProjectId}",
            StringComparer.Ordinal);
        var rows = new List<ShareFileChange>(selected.Count);
        long downloadBytes = 0;
        var missing = 0;
        var pinned = 0;
        foreach (var mod in selected)
        {
            var has = byKey.TryGetValue(mod.Key, out var local);
            var sameFile = has
                && string.Equals(local!.FileId, mod.FileId, StringComparison.Ordinal);
            if (!has)
                missing++;
            if (!sameFile)
                downloadBytes += Math.Max(0, mod.Size);
            if (!string.IsNullOrWhiteSpace(mod.FileId))
                pinned++;
            rows.Add(new ShareFileChange(
                mod.Key,
                !has
                    ? ShareFileChanges.Add
                    : sameFile
                        ? ShareFileChanges.Keep
                        : ShareFileChanges.Update,
                mod.Name ?? mod.Key,
                mod.Version,
                mod.Size,
                Required: false,
                Trusted: !string.IsNullOrWhiteSpace(mod.Sha256),
                Reason: !has
                    ? "not installed in this instance"
                    : sameFile
                        ? null
                        : $"installed file {local!.FileId} moves to {mod.FileId ?? "latest"}"));
        }

        if (selected.Count == 0)
        {
            warnings.Add("Every content entry is excluded by the selection; nothing would install.");
        }
        else if (missing > 0)
        {
            warnings.Add(
                $"{missing.ToString(CultureInfo.InvariantCulture)} mod(s) are not installed and "
                + "would be downloaded from the declared sources.");
        }

        if (instance is not null && !string.IsNullOrWhiteSpace(payload.GameVersion))
        {
            var localVersion = HytaleGameVersion.Detect(instance);
            if (!string.IsNullOrWhiteSpace(localVersion)
                && !string.Equals(localVersion, payload.GameVersion, StringComparison.Ordinal))
            {
                warnings.Add(
                    $"The profile targets Hytale {payload.GameVersion}; this instance detects "
                    + $"{localVersion}. A pinned file that does not support this version is refused.");
            }
        }

        var disabled = selected.Count(mod => !mod.Enabled);
        var updates = rows.Count(row => row.Change == ShareFileChanges.Update);
        steps.Add(instance is null
            ? "Choose a Hytale instance, then install the selected catalog mods."
            : $"Install {missing.ToString(CultureInfo.InvariantCulture)} new and update "
                + $"{updates.ToString(CultureInfo.InvariantCulture)} existing catalog mods into "
                + $"'{instance.Name}'.");
        if (disabled > 0)
        {
            steps.Add(
                $"Disable {disabled.ToString(CultureInfo.InvariantCulture)} mod(s) after the "
                + "install, matching the shared enabled set.");
        }

        steps.Add("Mods outside this profile and local file-only mods are left in place.");
        steps.Add("Nothing is written until the import is confirmed.");

        return new SharePreview(
            CanApply: conflicts.Count == 0,
            $"{request.Profile.Name} r{request.Profile.Revision} carries "
            + $"{selected.Count.ToString(CultureInfo.InvariantCulture)} catalog mods "
            + $"({pinned.ToString(CultureInfo.InvariantCulture)} pinned to an exact file)"
            + (instance is null ? "." : $" for Hytale instance '{instance.Name}'."),
            steps,
            request.Profile.Sources,
            downloadBytes,
            conflicts,
            warnings)
        {
            Files = rows,
        };
    }

    /// <inheritdoc />
    public async Task<ShareApplyResult> ApplyAsync(
        ShareApplyRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.AllowWrite)
        {
            return Failed(
                "Importing a Hytale profile writes mod files; write consent was not granted. "
                + "Re-run with --yes.");
        }

        if (!TryReadPayload(request.Profile.Payload, out var payload, out var error))
            return Failed(error!);

        var warnings = new List<string>();
        var selected = Select(payload, request.Include, request.Exclude, warnings);
        var instance = await TryResolveAsync(request.LocalTargetId, ct).ConfigureAwait(false);
        if (instance is null)
        {
            return Failed(request.LocalTargetId is null
                ? "No Hytale instance is selected. Choose one with 'rl hytale instance use NAME' "
                    + "before importing a profile."
                : $"No Hytale instance matches '{request.LocalTargetId}'.");
        }

        var installed = CatalogMods(mods.Installed(instance))
            .ToDictionary(mod => $"{mod.Source}:{mod.ProjectId}", StringComparer.Ordinal);
        var missing = selected
            .Where(mod => !installed.TryGetValue(mod.Key, out var local)
                || !string.Equals(local.FileId, mod.FileId, StringComparison.Ordinal))
            .ToArray();
        var applied = new List<string>();
        try
        {
            if (missing.Length > 0)
            {
                RequireNetworkConsent(request, selected);
                var selections = selected
                    .Select(mod => new HytaleModSelection(mod.Provider, mod.ProjectId, mod.FileId))
                    .ToArray();
                var result = await mods.InstallAsync(
                        instance.Id, selections, allowDownload: true, progress: null, ct)
                    .ConfigureAwait(false);
                warnings.AddRange(result.Warnings);
                applied.AddRange(result.Changes.Select(change =>
                    string.IsNullOrWhiteSpace(change.Version)
                        ? $"{change.Action} {change.PackageId}"
                        : $"{change.Action} {change.PackageId} {change.Version}"));
                var selectedKeys = selected
                    .Select(mod => mod.Key)
                    .ToHashSet(StringComparer.Ordinal);
                var dependencies = result.Packages
                    .Where(package => !selectedKeys.Contains(package.Key))
                    .Select(package => package.Key)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                if (dependencies.Length > 0)
                {
                    warnings.Add(
                        "Installed as required dependencies of the profile: "
                        + string.Join(", ", dependencies) + ".");
                }
            }

            // Re-read after the install so a newly written file is toggled by its real name.
            var after = CatalogMods(mods.Installed(instance))
                .ToDictionary(mod => $"{mod.Source}:{mod.ProjectId}", StringComparer.Ordinal);
            foreach (var mod in selected)
            {
                if (!after.TryGetValue(mod.Key, out var local)
                    || local.Enabled == mod.Enabled)
                {
                    continue;
                }

                await mods.SetEnabledAsync(instance.Id, local.FileName, mod.Enabled, ct)
                    .ConfigureAwait(false);
                applied.Add($"{(mod.Enabled ? "enabled" : "disabled")} {mod.Key}");
            }
        }
        catch (HytaleException exception)
        {
            return Failed(exception.Message);
        }

        return new ShareApplyResult(
            Succeeded: true,
            LocalTargetId: instance.Id,
            Detail: $"Applied {request.Profile.Name} r{request.Profile.Revision} to Hytale "
                + $"instance '{instance.Name}' ({selected.Count.ToString(CultureInfo.InvariantCulture)} "
                + "catalog mods; mods outside the profile were left in place).",
            Applied: applied,
            Warnings: warnings.Distinct(StringComparer.Ordinal).ToArray());
    }

    /// <inheritdoc />
    public async Task<string?> FingerprintAsync(
        string localTargetId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(localTargetId))
            return null;
        var instance = await FindInstanceAsync(localTargetId, ct).ConfigureAwait(false);
        if (instance is null)
            return null;
        var entries = new HytaleContentState(game.State)
            .Read(instance.Id)
            .Entries
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Source)
                && !string.IsNullOrWhiteSpace(entry.ProjectId))
            .OrderBy(entry => entry.Source, StringComparer.Ordinal)
            .ThenBy(entry => entry.ProjectId, StringComparer.Ordinal);
        var text = new StringBuilder();
        text.Append(instance.Id).Append('\n')
            .Append(instance.Branch).Append('\n')
            .Append(instance.Build ?? string.Empty).Append('\n')
            .Append(HytaleGameVersion.Detect(instance) ?? string.Empty);
        foreach (var entry in entries)
        {
            text.Append('\n')
                .Append(entry.Source).Append(':')
                .Append(entry.ProjectId).Append('@')
                .Append(entry.FileId).Append('=')
                .Append(entry.Enabled ? '1' : '0');
        }

        return Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static IReadOnlyList<HytaleInstalledMod> CatalogMods(
        IReadOnlyList<HytaleInstalledMod> installed) =>
        installed
            .Where(mod => !string.IsNullOrWhiteSpace(mod.Source)
                && !string.IsNullOrWhiteSpace(mod.ProjectId))
            .ToArray();

    private static IReadOnlyList<HytaleShareMod> Select(
        HytaleSharePayload payload,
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
        var selected = new List<HytaleShareMod>(payload.Mods.Count);
        var unknown = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mod in payload.Mods)
        {
            if (only is not null && !only.Contains(mod.Key))
                continue;
            if (skip is not null && skip.Contains(mod.Key))
                continue;
            selected.Add(mod);
        }

        foreach (var id in (only ?? []).Concat(skip ?? []))
        {
            if (!payload.Mods.Any(mod => string.Equals(mod.Key, id, StringComparison.Ordinal)))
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

    private static IReadOnlyList<ShareSource> DeclaredSources(
        IEnumerable<string> providers)
    {
        var sources = new List<ShareSource>();
        var prefixes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var provider in providers
                     .Where(provider => !string.IsNullOrWhiteSpace(provider))
                     .Distinct(StringComparer.Ordinal)
                     .Order(StringComparer.Ordinal))
        {
            var (api, cdn) = provider == HytaleCatalogSources.CurseForge
                ? (HytaleCatalogEndpoints.CurseForgeApi, HytaleCatalogEndpoints.CurseForgeCdn)
                : (HytaleCatalogEndpoints.ModifoldApi, HytaleCatalogEndpoints.ModifoldCdn);
            if (prefixes.Add(HytaleCatalogEndpoints.Prefix(api)))
            {
                sources.Add(new ShareSource(
                    "https",
                    HytaleCatalogEndpoints.Prefix(api),
                    $"Read {provider} project metadata to resolve the profile's pins."));
            }

            if (prefixes.Add(HytaleCatalogEndpoints.Prefix(cdn)))
            {
                sources.Add(new ShareSource(
                    "https",
                    HytaleCatalogEndpoints.Prefix(cdn),
                    "Download the mod files this profile pins."));
            }
        }

        return sources;
    }

    private static void RequireNetworkConsent(
        ShareApplyRequest request,
        IReadOnlyList<HytaleShareMod> selected)
    {
        var needed = DeclaredSources(selected.Select(mod => mod.Provider))
            .Select(source => source.Prefix)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (request.Sources.Any)
        {
            var missing = needed
                .Where(prefix => !request.Sources.Allows(prefix))
                .ToArray();
            if (missing.Length > 0)
            {
                throw new ShareException(
                    ShareCodes.SourcesNotAllowed,
                    "This profile needs source(s) the import did not grant: "
                    + string.Join(", ", missing) + ". Review the preview, then re-run with "
                    + "--allow-sources " + string.Join(",", missing) + ".");
            }

            return;
        }

        if (request.AllowNetwork)
            return;

        throw new ShareException(
            ShareCodes.SourcesNotAllowed,
            "This profile downloads mods from: " + string.Join(", ", needed)
            + ". Re-run with --allow-network and --allow-sources for those prefixes after "
            + "reviewing the preview.");
    }

    private async Task<HytaleInstance?> FindInstanceAsync(
        string value, CancellationToken ct)
    {
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        return document.Instances.FirstOrDefault(instance =>
            string.Equals(instance.Id, value, StringComparison.Ordinal)
            || string.Equals(instance.Name, value, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<HytaleInstance?> TryResolveAsync(
        string? value, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(value))
            return await FindInstanceAsync(value.Trim(), ct).ConfigureAwait(false);
        try
        {
            return await game.ResolveInstanceAsync(null, ct).ConfigureAwait(false);
        }
        catch (HytaleException)
        {
            return null;
        }
    }

    private static bool TryReadPayload(
        ShareGamePayload payload,
        out HytaleSharePayload document,
        out string? error)
    {
        document = null!;
        error = null;
        if (!string.Equals(payload.Kind, PayloadKind, StringComparison.Ordinal))
        {
            error = $"This profile uses '{payload.Kind}', which this Hytale adapter does not "
                + $"understand (expected '{PayloadKind}').";
            return false;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<HytaleSharePayload>(payload.Json, Json);
            if (parsed?.Mods is null)
            {
                error = "The shared Hytale profile has no mod list.";
                return false;
            }

            var mods = new List<HytaleShareMod>(parsed.Mods.Count);
            foreach (var mod in parsed.Mods)
            {
                if (string.IsNullOrWhiteSpace(mod.Provider)
                    || string.IsNullOrWhiteSpace(mod.ProjectId))
                {
                    error = "The shared Hytale profile has a mod without a catalog provider or "
                        + "project id; refusing to resolve a partial identity.";
                    return false;
                }

                mods.Add(mod with
                {
                    Provider = mod.Provider.Trim(),
                    ProjectId = mod.ProjectId.Trim(),
                    FileId = string.IsNullOrWhiteSpace(mod.FileId) ? null : mod.FileId.Trim(),
                    Version = string.IsNullOrWhiteSpace(mod.Version) ? null : mod.Version.Trim(),
                });
            }

            document = parsed with { Mods = mods };
            return true;
        }
        catch (JsonException exception)
        {
            error = $"The shared Hytale profile is not valid JSON: {exception.Message}";
            return false;
        }
    }

    private static ShareApplyResult Failed(string detail) =>
        new(false, null, detail, [], []);
}
