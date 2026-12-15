using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Eco.RimWorld;
using Re.Product.Sharing;

namespace Re.Module.RimWorld;

/// <summary>The portable RimWorld load order. Only package ids and the game version travel;
/// mods themselves must already be installed on the receiving machine.</summary>
internal sealed record RimWorldSharePayload(
    string Profile,
    string? GameVersion,
    IReadOnlyList<string> ActiveMods);

/// <summary>One active mod in the v2 shared load order, with the catalog metadata a receiver
/// needs to install and compare it.</summary>
internal sealed record RimWorldShareMod(
    string PackageId,
    string? Name,
    string? Version,
    string? Source,
    ulong? PublishedFileId);

/// <summary>The v2 portable RimWorld load order. It carries the active list in order plus each
/// mod's known identity, while normalized <see cref="ShareGamePayload.References"/> carry the
/// install hints.</summary>
internal sealed record RimWorldSharePayloadV2(
    string Profile,
    string? GameVersion,
    IReadOnlyList<RimWorldShareMod> Mods);

/// <summary>The normalized view of a v1 or v2 shared load order used by preview and apply.</summary>
internal sealed record RimWorldLoadedPayload(
    string Profile,
    string? GameVersion,
    IReadOnlyList<string> ActiveMods,
    IReadOnlyList<RimWorldShareMod> Mods,
    IReadOnlyList<ShareContentEntry> References);

/// <summary>RimWorld's contribution to shared profiles. A target is one saved load-order profile,
/// plus the live <c>ModsConfig.xml</c> order as <c>active</c>. Capturing writes nothing; applying
/// stores the profile in the launcher's profile directory and then lets the existing workspace
/// writer replace only <c>activeMods</c>.</summary>
internal sealed class RimWorldShareGame(RimWorldWorkspace workspace)
    : IShareGame, IShareGamePayloadContract
{
    /// <summary>The legacy payload schema name, still readable for records written by earlier builds.</summary>
    internal const string PayloadKindV1 = "rimworld/loadorder-v1";

    /// <summary>The adapter's current payload schema name.</summary>
    internal const string PayloadKindV2 = "rimworld/loadorder-v2";

    /// <summary>The adapter's payload schema name; a new format is a new string.</summary>
    internal const string PayloadKind = PayloadKindV2;

    /// <summary>The id of the live load order when no saved profile already uses it.</summary>
    internal const string ActiveTargetId = "active";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal const string GameIdentifier = "eco:rimworld";

    /// <inheritdoc />
    public string GameId => GameIdentifier;

    /// <inheritdoc />
    public string DisplayName => "RimWorld";

    /// <inheritdoc />
    public SharePayloadContract PayloadContract => SharePayloadContract.Normalized;

    /// <inheritdoc />
    public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var profiles = workspace.ListProfiles().Profiles;
        var targets = profiles
            .Select(profile => new ShareLocalTarget(
                GameId,
                DisplayName,
                profile.Name,
                profile.Name,
                profile.GameVersion,
                $"{profile.ModCount.ToString(CultureInfo.InvariantCulture)} mods, saved "
                + profile.SavedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                profile.ModCount))
            .ToList();

        var install = workspace.ResolveInstall();
        var activeNameTaken = profiles.Any(profile => string.Equals(
            profile.Name, ActiveTargetId, StringComparison.OrdinalIgnoreCase));
        if (install.Found && !activeNameTaken)
        {
            var active = ReadActiveOrder(install);
            if (active is not null)
            {
                targets.Add(new ShareLocalTarget(
                    GameId,
                    DisplayName,
                    ActiveTargetId,
                    "Active load order",
                    install.GameVersion,
                    $"current ModsConfig.xml order, "
                    + $"{active.Count.ToString(CultureInfo.InvariantCulture)} mods",
                    active.Count));
            }
        }
        return Task.FromResult<IReadOnlyList<ShareLocalTarget>>(targets);
    }

    /// <inheritdoc />
    public Task<ShareCapture> CaptureAsync(
        ShareCaptureRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        var store = workspace.Profiles;
        var stored = store.Load(request.Target.Id);
        string profileName;
        string? gameVersion;
        IReadOnlyList<string> activeMods;
        if (stored is not null)
        {
            profileName = stored.Profile.Name;
            gameVersion = stored.Profile.GameVersion;
            activeMods = stored.Profile.ActiveMods;
        }
        else if (string.Equals(request.Target.Id, ActiveTargetId, StringComparison.OrdinalIgnoreCase))
        {
            var install = workspace.ResolveInstall();
            if (!install.Found)
            {
                throw new ShareException(
                    ShareCodes.ProfileNotFound,
                    "RimWorld is not installed, so there is no active load order to capture.");
            }
            var active = ReadActiveOrder(install)
                ?? throw new ShareException(
                    ShareCodes.ProfileNotFound,
                    "RimWorld has no configured load order yet. Start the game once or save a "
                    + "profile before sharing the active order.");
            profileName = "active";
            gameVersion = install.GameVersion;
            activeMods = active;
        }
        else
        {
            throw new ShareException(
                ShareCodes.ProfileNotFound,
                $"RimWorld has no saved profile '{request.Target.Id}'. Run: rl rimworld "
                + "profiles list");
        }

        var installed = InstalledMods();
        var mods = activeMods
            .Select(id => ShareMod(id, installed))
            .ToArray();
        var payload = JsonSerializer.Serialize(
            new RimWorldSharePayloadV2(profileName, gameVersion, mods),
            Json);
        var references = mods.Select(Reference).ToArray();
        var manifest = new ShareContentManifest(
            references
                .Select(reference => reference with { Required = false })
                .ToArray(),
            "exact",
            string.IsNullOrWhiteSpace(gameVersion) ? null : gameVersion);
        var warning = MissingWarning(activeMods);
        return Task.FromResult(new ShareCapture(
            new ShareGamePayload(PayloadKindV2, payload)
            {
                References = references,
            },
            Attachments: [],
            Sources: [],
            ApproximateBytes: 0,
            Warning: warning)
        {
            Manifest = manifest,
        });
    }

    /// <inheritdoc />
    public Task<SharePreview> PreviewAsync(
        SharePreviewRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        var steps = new List<string>();
        var conflicts = new List<string>();
        var warnings = new List<string>();
        if (!TryReadPayload(request.Profile.Payload, out var payload, out var payloadError))
        {
            conflicts.Add(payloadError!);
            return Task.FromResult(new SharePreview(
                CanApply: false,
                "The shared RimWorld payload cannot be read.",
                steps,
                [],
                DownloadBytes: 0,
                conflicts,
                warnings));
        }

        var selected = SelectPayload(payload, request.Include, request.Exclude);
        var install = workspace.ResolveInstall();
        if (!install.Found)
        {
            conflicts.Add(
                "RimWorld is not installed; the load order cannot be written to ModsConfig.xml.");
        }

        if (!TryResolveLocalName(
                request.LocalTargetId, request.Profile, out var localName, out var nameError))
        {
            conflicts.Add(nameError!);
            return Task.FromResult(new SharePreview(
                CanApply: false,
                "The shared RimWorld load order cannot be stored under that profile name.",
                steps,
                request.Profile.Sources,
                DownloadBytes: 0,
                conflicts,
                warnings));
        }

        var existing = LocalProfileExists(workspace.Profiles, localName);
        if (existing && !request.Replace)
        {
            conflicts.Add(
                $"A local RimWorld profile '{localName}' already exists. Importing this load "
                + "order needs replacement consent (--replace).");
        }
        steps.Add(existing
            ? $"Replace the local RimWorld profile '{localName}'."
            : $"Save the load order as RimWorld profile '{localName}'.");
        steps.Add(
            $"Write {selected.ActiveMods.Count.ToString(CultureInfo.InvariantCulture)} active "
            + "mods to ModsConfig.xml.");
        steps.Add("Nothing is downloaded; every mod must already be installed.");

        if (install.Found)
        {
            var candidate = new RimWorldProfile(
                RimWorldProfile.CurrentSchemaVersion,
                localName,
                payload.GameVersion,
                DateTimeOffset.UtcNow,
                selected.ActiveMods);
            var hints = InstallHints(selected);
            foreach (var finding in workspace.CheckProfile(candidate))
            {
                var line = $"[{finding.Code}] {finding.Message}";
                if (finding.Code == RimWorldDiagnosticCodes.ProfileMissingMod
                    && finding.PackageId is { } id
                    && hints.TryGetValue(id, out var hint))
                {
                    line += $" Install it with: {hint}";
                }
                if (string.Equals(finding.Severity, "error", StringComparison.Ordinal))
                    conflicts.Add(line);
                else
                    warnings.Add(line);
            }
        }
        else if (!string.IsNullOrWhiteSpace(payload.GameVersion))
        {
            warnings.Add(
                $"The profile targets RimWorld {payload.GameVersion}; no local install is "
                + "available to compare it with.");
        }

        var files = FileRows(payload, InstalledMods());
        return Task.FromResult(new SharePreview(
            CanApply: conflicts.Count == 0,
            $"Would apply {request.Profile.Name} r{request.Profile.Revision} to RimWorld as "
            + $"profile '{localName}' with "
            + $"{selected.ActiveMods.Count.ToString(CultureInfo.InvariantCulture)} active mods.",
            steps,
            request.Profile.Sources,
            DownloadBytes: 0,
            conflicts,
            warnings)
        {
            Files = files,
        });
    }

    /// <inheritdoc />
    public Task<ShareApplyResult> ApplyAsync(
        ShareApplyRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        if (!request.AllowWrite)
        {
            return Task.FromResult(Failed(
                "Importing a RimWorld load order writes a profile and ModsConfig.xml; write "
                + "consent was not granted. Re-run with --allow-write."));
        }
        if (!TryReadPayload(request.Profile.Payload, out var payload, out var payloadError))
            return Task.FromResult(Failed(payloadError!));
        var selected = SelectPayload(payload, request.Include, request.Exclude);
        if (workspace.IsGameRunning)
            return Task.FromResult(Failed(
                "RimWorld is running. Close it before applying a load order."));

        var install = workspace.ResolveInstall();
        if (!install.Found)
        {
            return Task.FromResult(Failed(
                "RimWorld is not installed; the load order cannot be written to ModsConfig.xml."));
        }

        if (!TryResolveLocalName(
                request.LocalTargetId, request.Profile, out var localName, out var nameError))
        {
            return Task.FromResult(Failed(nameError!));
        }
        var store = workspace.Profiles;
        var existing = LocalProfileExists(store, localName);
        if (existing && !request.Replace)
        {
            return Task.FromResult(Failed(
                $"A local RimWorld profile '{localName}' already exists. Re-run with --replace "
                + "to overwrite it."));
        }
        var profile = new RimWorldProfile(
            RimWorldProfile.CurrentSchemaVersion,
            localName,
            payload.GameVersion,
            DateTimeOffset.UtcNow,
            selected.ActiveMods);
        var overwrite = existing;
        var previous = existing ? store.Load(localName) : null;
        try
        {
            store.Save(profile, overwrite);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            return Task.FromResult(Failed(
                $"Cannot save RimWorld profile '{localName}': {exception.Message}"));
        }

        RimWorldProfileView view;
        try
        {
            view = workspace.ApplyProfile(localName);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            var rollback = RollbackFailedProfile(store, localName, existing, previous);
            return Task.FromResult(Failed(
                $"Applying RimWorld profile '{localName}' failed: {exception.Message}{rollback}"));
        }

        var applied = new List<string>
        {
            $"saved RimWorld profile '{localName}'",
            $"activated {view.Profile.ActiveMods.Count.ToString(CultureInfo.InvariantCulture)} mods "
            + $"in {view.Path}",
        };
        var warnings = new List<string>();
        if (view.MissingMods.Count > 0)
        {
            warnings.Add(
                "Not installed locally; RimWorld will report them missing: "
                + string.Join(", ", view.MissingMods) + ".");
        }
        return Task.FromResult(new ShareApplyResult(
            Succeeded: true,
            LocalTargetId: localName,
            Detail: $"Applied {request.Profile.Name} r{request.Profile.Revision} to RimWorld.",
            Applied: applied,
            Warnings: warnings));
    }

    /// <inheritdoc />
    public Task<string?> FingerprintAsync(
        string localTargetId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        RimWorldProfileFile? stored;
        try
        {
            stored = workspace.Profiles.Load(localTargetId);
        }
        catch (InvalidOperationException)
        {
            return Task.FromResult<string?>(null);
        }
        if (stored is null)
            return Task.FromResult<string?>(null);

        var text = new StringBuilder();
        text.Append(stored.Profile.GameVersion ?? string.Empty);
        foreach (var id in stored.Profile.ActiveMods)
        {
            text.Append('\n');
            text.Append(id);
        }
        var hash = Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
        return Task.FromResult<string?>(hash);
    }

    /// <summary>Removes a newly saved profile or restores the previous one after the game refused
    /// to apply it, so a failed import cannot leave an orphan or overwritten load order behind.</summary>
    private static string RollbackFailedProfile(
        RimWorldProfileStore store,
        string name,
        bool existed,
        RimWorldProfileFile? previous)
    {
        try
        {
            if (!existed)
            {
                return store.Delete(name)
                    ? $" The newly saved profile '{name}' was removed."
                    : string.Empty;
            }
            if (previous is not null)
            {
                store.Save(previous.Profile, overwrite: true);
                return $" The previous profile '{name}' was restored.";
            }
            return $" The previous profile '{name}' could not be restored because it was unreadable.";
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            return $" The profile '{name}' could not be rolled back: {exception.Message}";
        }
    }

    /// <summary>Whether a profile name is already taken, even when its file cannot be parsed; the
    /// file still exists and a silent save would replace it.</summary>
    private static bool LocalProfileExists(RimWorldProfileStore store, string name) =>
        store.Load(name) is not null
        || File.Exists(Path.Combine(store.Directory, name + ".json"));

    private IReadOnlyList<string>? ReadActiveOrder(RimWorldInstall install)
    {
        var path = install.ModsConfigPath;
        if (!File.Exists(path))
            return null;
        try
        {
            return new RimWorldModsConfigFile(path, workspace.SettingsStore.Backups)
                .Read()
                .ActiveMods;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            return null;
        }
    }

    private IReadOnlyList<string> MissingMods(IReadOnlyList<string> activeMods)
    {
        HashSet<string> installed;
        try
        {
            installed = workspace.ListMods(includeInactive: true)
                .Mods
                .Select(mod => mod.PackageId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            return [];
        }
        return activeMods
            .Where(id => !installed.Contains(id))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private string? MissingWarning(IReadOnlyList<string> activeMods)
    {
        var missing = MissingMods(activeMods);
        return missing.Count == 0
            ? null
            : "Not installed locally: " + string.Join(", ", missing) + ".";
    }

    /// <summary>Resolves the profile name a shared load order lands under, turning an unsafe
    /// caller-supplied id into a refusal the share surface can report instead of an exception.</summary>
    private bool TryResolveLocalName(
        string? localTargetId,
        ShareProfileDocument document,
        out string localName,
        out string? error)
    {
        try
        {
            localName = ResolveLocalName(localTargetId, document);
            error = null;
            return true;
        }
        catch (InvalidOperationException exception)
        {
            localName = string.Empty;
            error = exception.Message;
            return false;
        }
    }

    private string ResolveLocalName(
        string? localTargetId, ShareProfileDocument document)
    {
        if (!string.IsNullOrWhiteSpace(localTargetId))
            return RimWorldNames.RequireProfileName(localTargetId.Trim());

        var store = workspace.Profiles;
        var baseName = $"share-{Slug(document.Name)}-r"
            + document.Revision.ToString(CultureInfo.InvariantCulture);
        var candidate = RimWorldNames.RequireProfileName(baseName);
        for (var suffix = 2; store.Load(candidate) is not null; suffix++)
        {
            candidate = RimWorldNames.RequireProfileName(
                $"{baseName}-{suffix.ToString(CultureInfo.InvariantCulture)}");
        }
        return candidate;
    }

    private static bool TryReadPayload(
        ShareGamePayload gamePayload,
        out RimWorldLoadedPayload payload,
        out string? error)
    {
        payload = null!;
        error = null;
        if (string.Equals(gamePayload.Kind, PayloadKindV1, StringComparison.Ordinal))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<RimWorldSharePayload>(
                    gamePayload.Json, Json);
                if (parsed is null || parsed.ActiveMods is null)
                {
                    error = "The shared RimWorld load order has no active mod list.";
                    return false;
                }
                var activeMods = parsed.ActiveMods
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Select(id => id.Trim())
                    .ToArray();
                var mods = activeMods
                    .Select(id => new RimWorldShareMod(id, null, null, null, null))
                    .ToArray();
                payload = new RimWorldLoadedPayload(
                    parsed.Profile,
                    parsed.GameVersion,
                    activeMods,
                    mods,
                    gamePayload.References ?? []);
                return true;
            }
            catch (JsonException exception)
            {
                error = $"The shared RimWorld load order is not valid JSON: {exception.Message}";
                return false;
            }
        }

        if (!string.Equals(gamePayload.Kind, PayloadKindV2, StringComparison.Ordinal))
        {
            error = $"This profile uses '{gamePayload.Kind}', which this RimWorld adapter "
                + $"does not understand (expected '{PayloadKindV2}' or '{PayloadKindV1}').";
            return false;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<RimWorldSharePayloadV2>(
                gamePayload.Json, Json);
            if (parsed is null || parsed.Mods is null)
            {
                error = "The shared RimWorld load order has no mod list.";
                return false;
            }
            var mods = new List<RimWorldShareMod>(parsed.Mods.Count);
            foreach (var mod in parsed.Mods)
            {
                if (mod is null || string.IsNullOrWhiteSpace(mod.PackageId))
                {
                    error = "A mod in the shared RimWorld load order has no package id.";
                    return false;
                }
                mods.Add(mod with
                {
                    PackageId = mod.PackageId.Trim(),
                    Name = string.IsNullOrWhiteSpace(mod.Name) ? null : mod.Name.Trim(),
                    Version = string.IsNullOrWhiteSpace(mod.Version) ? null : mod.Version.Trim(),
                    Source = string.IsNullOrWhiteSpace(mod.Source) ? null : mod.Source.Trim(),
                });
            }
            var references = gamePayload.References
                ?? mods.Select(Reference).ToArray();
            payload = new RimWorldLoadedPayload(
                parsed.Profile,
                parsed.GameVersion,
                mods.Select(mod => mod.PackageId).ToArray(),
                mods,
                references);
            return true;
        }
        catch (JsonException exception)
        {
            error = $"The shared RimWorld load order is not valid JSON: {exception.Message}";
            return false;
        }
    }

    private static RimWorldShareMod ShareMod(
        string packageId,
        IReadOnlyDictionary<string, RimWorldMod> installed)
    {
        if (!installed.TryGetValue(packageId, out var mod))
            return new RimWorldShareMod(packageId, null, null, null, null);
        return new RimWorldShareMod(
            packageId,
            string.IsNullOrWhiteSpace(mod.Name) ? null : mod.Name,
            string.IsNullOrWhiteSpace(mod.ModVersion) ? null : mod.ModVersion,
            SourceToken(mod.Source),
            mod.PublishedFileId);
    }

    private IReadOnlyDictionary<string, RimWorldMod> InstalledMods()
    {
        var mods = new Dictionary<string, RimWorldMod>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var mod in workspace.ListMods(includeInactive: true).Mods)
                mods.TryAdd(mod.PackageId, mod);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            // Capture of a stored profile remains possible without an installed game; only the
            // package ids travel then.
        }
        return mods;
    }

    private static ShareContentEntry Reference(RimWorldShareMod mod)
    {
        var publishedFileId = mod.PublishedFileId?.ToString(CultureInfo.InvariantCulture);
        return new ShareContentEntry(
            mod.PackageId,
            string.IsNullOrWhiteSpace(mod.Name) ? mod.PackageId : mod.Name!,
            ShareContentKinds.Mod,
            Version: string.IsNullOrWhiteSpace(mod.Version) ? null : mod.Version,
            Provider: mod.Source,
            ProjectId: mod.PackageId,
            FileId: publishedFileId,
            Sha256: null,
            Size: 0,
            Side: null,
            Required: true)
        {
            InstallHint = publishedFileId is null
                ? null
                : $"rl rimworld mods install {publishedFileId}",
        };
    }

    private static RimWorldLoadedPayload SelectPayload(
        RimWorldLoadedPayload payload,
        IReadOnlyList<string>? include,
        IReadOnlyList<string>? exclude)
    {
        var only = include is { Count: > 0 } ? include : null;
        var skip = exclude is { Count: > 0 } ? exclude : null;
        if (only is null && skip is null)
            return payload;

        bool Selected(string id) =>
            (only is null || only.Contains(id, StringComparer.OrdinalIgnoreCase))
            && !(skip?.Contains(id, StringComparer.OrdinalIgnoreCase) ?? false);

        var mods = payload.Mods.Where(mod => Selected(mod.PackageId)).ToArray();
        return payload with
        {
            ActiveMods = mods.Select(mod => mod.PackageId).ToArray(),
            Mods = mods,
            References = payload.References.Where(reference => Selected(reference.Id)).ToArray(),
        };
    }

    private static IReadOnlyList<ShareFileChange> FileRows(
        RimWorldLoadedPayload payload,
        IReadOnlyDictionary<string, RimWorldMod> installed)
    {
        var rows = new List<ShareFileChange>(payload.Mods.Count);
        foreach (var mod in payload.Mods)
        {
            var has = installed.TryGetValue(mod.PackageId, out var local);
            string change;
            string? reason;
            if (!has)
            {
                change = ShareFileChanges.Add;
                reason = "not installed";
            }
            else if (!string.IsNullOrWhiteSpace(mod.Version)
                && !string.Equals(local!.ModVersion, mod.Version, StringComparison.Ordinal))
            {
                change = ShareFileChanges.Update;
                reason = $"installed {local.ModVersion ?? "unknown version"}";
            }
            else
            {
                change = ShareFileChanges.Keep;
                reason = null;
            }
            rows.Add(new ShareFileChange(
                mod.PackageId,
                change,
                mod.Name ?? mod.PackageId,
                mod.Version,
                0,
                Required: false,
                Trusted: mod.PublishedFileId is not null
                    || !string.IsNullOrWhiteSpace(mod.Source),
                reason));
        }
        return rows;
    }

    private static IReadOnlyDictionary<string, string> InstallHints(
        RimWorldLoadedPayload payload)
    {
        var hints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in payload.Mods)
        {
            if (mod.PublishedFileId is not { } id)
                continue;
            hints[mod.PackageId] =
                $"rl rimworld mods install {id.ToString(CultureInfo.InvariantCulture)}";
        }
        foreach (var reference in payload.References)
        {
            if (string.IsNullOrWhiteSpace(reference.InstallHint))
                continue;
            if (!string.IsNullOrWhiteSpace(reference.Id))
                hints[reference.Id] = reference.InstallHint;
            if (!string.IsNullOrWhiteSpace(reference.ProjectId))
                hints[reference.ProjectId] = reference.InstallHint;
        }
        return hints;
    }

    private static string SourceToken(RimWorldModSource source) => source switch
    {
        RimWorldModSource.Official => "official",
        RimWorldModSource.Workshop => "workshop",
        _ => "local",
    };

    private static string Slug(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "profile";
        var builder = new StringBuilder(name.Length);
        var separator = false;
        foreach (var character in name.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(character);
                separator = false;
            }
            else if (!separator && builder.Length > 0)
            {
                builder.Append('-');
                separator = true;
            }
        }
        var slug = builder.ToString().Trim('-');
        if (slug.Length == 0)
            slug = "profile";
        return slug.Length <= 80 ? slug : slug[..80].TrimEnd('-');
    }

    private static ShareApplyResult Failed(string detail) =>
        new(false, null, detail, [], []);
}
