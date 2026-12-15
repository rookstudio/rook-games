using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Eco.Terraria;
using Re.Platform;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Module.Terraria;

/// <summary>Exports and materializes the tModLoader enabled set as a shared launcher document.
/// The payload pins every installed mod name, Workshop id and enabled flag; installs go through
/// the Steam client, so the declared source is Steam rather than an HTTP host.</summary>
public sealed class TerrariaShareGame(
    TerrariaMods mods,
    IProcessQuery? processes = null) : IShareGame, IShareGamePayloadContract
{
    /// <summary>The adapter's payload schema name.</summary>
    public const string PayloadKind = "terraria.mods.v1";

    /// <summary>The platform target id shared with the content profile.</summary>
    public const string TargetId = "install";

    /// <summary>The pre-target id retained for records written by earlier builds.</summary>
    private const string LegacyTargetId = "enabled";

    private const string TargetName = "tModLoader enabled mods";

    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web);

    private static readonly ShareSource[] ModSources =
    [
        new(
            "https",
            "https://steamcommunity.com/",
            "Steam Workshop metadata for the pinned mod ids."),
        new(
            "steam",
            "steam://",
            "Steam client Workshop downloads; content is fetched by Steam, not HTTP."),
    ];

    internal const string GameIdentifier = "eco:terraria";

    /// <inheritdoc />
    public string GameId => GameIdentifier;

    /// <inheritdoc />
    public string DisplayName => "Terraria";

    /// <inheritdoc />
    public SharePayloadContract PayloadContract => SharePayloadContract.Normalized;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
        CancellationToken ct = default)
    {
        var view = await mods.ListWithIssuesAsync(ct).ConfigureAwait(false);
        var enabled = view.Mods.Count(mod => mod.Enabled);
        return
        [
            new ShareLocalTarget(
                GameId,
                DisplayName,
                TargetId,
                TargetName,
                null,
                $"{enabled} of {view.Mods.Count} installed mods enabled",
                view.Mods.Count),
        ];
    }

    /// <inheritdoc />
    public async Task<ShareCapture> CaptureAsync(
        ShareCaptureRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureTarget(request.Target);
        var view = await mods.ListWithIssuesAsync(ct).ConfigureAwait(false);
        var entries = view.Mods
            .OrderBy(mod => mod.Name, StringComparer.Ordinal)
            .Select(mod => new TerrariaShareMod(
                mod.Name,
                mod.WorkshopId,
                mod.Version,
                mod.Enabled))
            .ToArray();
        var payload = new TerrariaSharePayload(entries);
        var references = entries.Select(Reference).ToArray();
        var manifest = new ShareContentManifest(
            references
                .Select(reference => reference with { Required = false })
                .ToArray(),
            "exact");
        var warning = view.Issues.Count == 0
            ? null
            : $"{view.Issues.Count} local mod files were skipped as malformed or ambiguous.";
        return new ShareCapture(
            new ShareGamePayload(PayloadKind, JsonSerializer.Serialize(payload, Json))
            {
                References = references,
            },
            [],
            ModSources,
            0,
            warning)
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
        EnsureLocalTarget(request.LocalTargetId);
        var fullPayload = ReadPayload(request.Profile);
        var payload = Select(fullPayload, request.Include, request.Exclude);
        var local = await mods.ListWithIssuesAsync(ct).ConfigureAwait(false);
        var running = TerrariaProcess.IsRunning(processes);
        var installedIds = local.Mods
            .Where(mod => mod.WorkshopId is not null)
            .Select(mod => mod.WorkshopId!.Value)
            .ToHashSet();
        var missing = payload.Mods
            .Where(mod => mod.WorkshopId is { } id && !installedIds.Contains(id))
            .ToArray();
        var enabled = payload.Mods.Where(mod => mod.Enabled).Select(mod => mod.Name).ToArray();
        var disabled = payload.Mods.Where(mod => !mod.Enabled).Select(mod => mod.Name).ToArray();
        var localNames = local.Mods
            .Select(mod => mod.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var uninstallable = payload.Mods
            .Where(mod => mod.WorkshopId is null
                && !localNames.Contains(mod.Name))
            .ToArray();

        var steps = new List<string>();
        var conflicts = new List<string>();
        var warnings = new List<string>();

        if (missing.Length > 0)
        {
            steps.Add(
                $"Install {missing.Length} Workshop mods through Steam: "
                + string.Join(", ", missing.Select(mod =>
                    mod.WorkshopId!.Value.ToString(CultureInfo.InvariantCulture))));
        }
        else
        {
            steps.Add("Every pinned Workshop mod is already installed; nothing to download.");
        }
        steps.Add(
            $"Enable {enabled.Length} mods: "
            + (enabled.Length == 0 ? "none" : string.Join(", ", enabled)));
        steps.Add(
            $"Disable {disabled.Length} mods: "
            + (disabled.Length == 0 ? "none" : string.Join(", ", disabled)));

        foreach (var mod in uninstallable)
        {
            warnings.Add(
                $"'{mod.Name}' has no Workshop id and is not installed locally; install it "
                + "by hand if the profile needs it.");
        }
        if (local.Issues.Count > 0)
        {
            warnings.Add(
                $"{local.Issues.Count} local mod files are malformed or ambiguous and were skipped.");
        }
        if (running)
        {
            conflicts.Add("tModLoader is running. Close it before importing mods.");
        }

        return new SharePreview(
            !running,
            $"tModLoader profile '{request.Profile.Name}' with {payload.Mods.Count} mods "
                + $"({enabled.Length} enabled).",
            steps,
            request.Profile.Sources,
            0,
            conflicts,
            warnings)
        {
            Files = FileRows(fullPayload, local.Mods),
        };
    }

    /// <inheritdoc />
    public async Task<ShareApplyResult> ApplyAsync(
        ShareApplyRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureLocalTarget(request.LocalTargetId);
        if (!request.AllowWrite)
        {
            return new ShareApplyResult(
                false,
                null,
                "Writing the tModLoader enabled set was not allowed.",
                [],
                []);
        }

        var fullPayload = ReadPayload(request.Profile);
        var payload = Select(fullPayload, request.Include, request.Exclude);
        var local = await mods.ListWithIssuesAsync(ct).ConfigureAwait(false);
        var installedIds = local.Mods
            .Where(mod => mod.WorkshopId is not null)
            .Select(mod => mod.WorkshopId!.Value)
            .ToHashSet();
        var missing = payload.Mods
            .Where(mod => mod.WorkshopId is { } id && !installedIds.Contains(id))
            .Select(mod => mod.WorkshopId!.Value)
            .ToArray();
        var granted = request.Sources.Any
            ? request.Sources
            : request.AllowNetwork
                ? ShareSourceConsent.All
                : ShareSourceConsent.None;
        if (missing.Length > 0 && !granted.Allows("steam://"))
        {
            return new ShareApplyResult(
                false,
                null,
                "Downloading missing Workshop mods requires consent for steam://.",
                [],
                []);
        }

        var applied = new List<string>();
        var warnings = new List<string>();
        try
        {
            if (missing.Length > 0)
            {
                var specs = missing
                    .Select(id => id.ToString(CultureInfo.InvariantCulture))
                    .ToArray();
                var install = await mods.InstallAsync(
                    specs, force: false, progress: null, ct).ConfigureAwait(false);
                applied.AddRange(install.Enabled.Select(name => $"Installed {name}."));
                warnings.AddRange(install.Warnings);
            }

            var current = await mods.ListWithIssuesAsync(ct).ConfigureAwait(false);
            foreach (var desired in payload.Mods)
            {
                var match = Find(current.Mods, desired);
                if (match is null)
                {
                    warnings.Add(
                        desired.WorkshopId is null
                            ? $"Skipped '{desired.Name}': it has no Workshop id and is not "
                                + "installed locally."
                            : $"Skipped '{desired.Name}': Steam did not provide Workshop item "
                                + $"{desired.WorkshopId.Value.ToString(CultureInfo.InvariantCulture)}.");
                    continue;
                }
                if (!string.Equals(match.Version, desired.Version, StringComparison.Ordinal))
                {
                    warnings.Add(
                        $"'{match.Name}' is version {match.Version}, but the profile pins "
                        + $"{desired.Version}.");
                }
                if (match.Enabled == desired.Enabled)
                {
                    continue;
                }
                if (await mods.SetEnabledAsync(match.Name, desired.Enabled, ct)
                        .ConfigureAwait(false))
                {
                    applied.Add(
                        $"{(desired.Enabled ? "Enabled" : "Disabled")} {match.Name}.");
                }
                else
                {
                    warnings.Add($"Could not change the enabled state of '{match.Name}'.");
                }
            }

            // The shared target is an exact enabled set, not only a list of additions. A local mod
            // the owner does not enable is disabled here too, so two machines actually load the
            // same content instead of one carrying extra mods.
            var after = await mods.ListWithIssuesAsync(ct).ConfigureAwait(false);
            foreach (var localMod in after.Mods.Where(mod => mod.Enabled))
            {
                if (payload.Mods.Any(desired => string.Equals(
                        desired.Name, localMod.Name, StringComparison.OrdinalIgnoreCase)
                    || desired.WorkshopId is { } id && localMod.WorkshopId == id))
                {
                    continue;
                }
                if (await mods.SetEnabledAsync(localMod.Name, false, ct).ConfigureAwait(false))
                {
                    applied.Add($"Disabled {localMod.Name} (not in the shared set).");
                }
            }

            return new ShareApplyResult(
                true,
                TargetId,
                $"Materialized the tModLoader enabled set for '{request.Profile.Name}'.",
                applied,
                warnings);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            return new ShareApplyResult(
                false,
                null,
                exception.Message,
                applied,
                warnings);
        }
    }

    /// <inheritdoc />
    public async Task<string?> FingerprintAsync(
        string localTargetId,
        CancellationToken ct = default)
    {
        if (!string.Equals(localTargetId, TargetId, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(localTargetId, LegacyTargetId, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var view = await mods.ListWithIssuesAsync(ct).ConfigureAwait(false);
        var lines = view.Mods
            .Select(mod =>
                $"{mod.Name}|"
                + (mod.WorkshopId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty)
                + $"|{(mod.Enabled ? "enabled" : "disabled")}")
            .OrderBy(line => line, StringComparer.Ordinal)
            .ToArray();
        var hash = Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
        return hash;
    }

    /// <summary>Refuses a capture whose target belongs to another game or is not this adapter's
    /// one local target, instead of silently exporting the enabled set for the wrong profile.</summary>
    private static bool IsLocalTarget(string targetId) =>
        string.Equals(targetId, TargetId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(targetId, LegacyTargetId, StringComparison.OrdinalIgnoreCase);

    private static void EnsureTarget(ShareLocalTarget target)
    {
        if (!string.Equals(target.GameId, GameIdentifier, StringComparison.Ordinal)
            || !IsLocalTarget(target.Id))
        {
            throw new ShareException(
                ShareCodes.ProfileNotFound,
                $"Terraria has no share target '{target.GameId}/{target.Id}'; the only target is "
                + $"'{GameIdentifier}/{TargetId}'.");
        }
    }

    /// <summary>A preview or apply may omit the local target id, but one it names must be the
    /// enabled set this adapter owns.</summary>
    private static void EnsureLocalTarget(string? localTargetId)
    {
        if (!string.IsNullOrWhiteSpace(localTargetId) && !IsLocalTarget(localTargetId))
        {
            throw new ShareException(
                ShareCodes.ProfileNotFound,
                $"Terraria has no local share target '{localTargetId}'; the only target is "
                + $"'{TargetId}'.");
        }
    }

    private static TerrariaSharePayload Select(
        TerrariaSharePayload payload,
        IReadOnlyList<string>? include,
        IReadOnlyList<string>? exclude)
    {
        var only = include is { Count: > 0 } ? include : null;
        var skip = exclude is { Count: > 0 } ? exclude : null;
        if (only is null && skip is null)
            return payload;

        bool Selected(TerrariaShareMod mod)
        {
            var id = ReferenceId(mod);
            return (only is null || only.Contains(id, StringComparer.OrdinalIgnoreCase))
                && !(skip?.Contains(id, StringComparer.OrdinalIgnoreCase) ?? false);
        }

        return payload with { Mods = payload.Mods.Where(Selected).ToArray() };
    }

    private static IReadOnlyList<ShareFileChange> FileRows(
        TerrariaSharePayload payload,
        IReadOnlyList<TerrariaMod> local)
    {
        var rows = new List<ShareFileChange>(payload.Mods.Count);
        foreach (var desired in payload.Mods)
        {
            var match = Find(local, desired);
            string change;
            string? reason;
            if (match is null)
            {
                change = ShareFileChanges.Add;
                reason = "not installed";
            }
            else if (match.Enabled != desired.Enabled)
            {
                change = ShareFileChanges.Update;
                reason = $"locally {(match.Enabled ? "enabled" : "disabled")}";
            }
            else
            {
                change = ShareFileChanges.Keep;
                reason = null;
            }
            rows.Add(new ShareFileChange(
                ReferenceId(desired),
                change,
                desired.Name,
                string.IsNullOrWhiteSpace(desired.Version) ? null : desired.Version,
                0,
                Required: false,
                Trusted: desired.WorkshopId is not null,
                reason));
        }
        return rows;
    }

    private static string ReferenceId(TerrariaShareMod mod) =>
        mod.WorkshopId is { } value
            ? $"workshop:{value.ToString(CultureInfo.InvariantCulture)}"
            : $"tmodloader:{mod.Name}";

    /// <summary>The normalized, platform-comparable view of one pinned mod. The v1 JSON payload
    /// keeps its original shape, so records written by earlier builds still read unchanged.</summary>
    private static ShareContentEntry Reference(TerrariaShareMod mod)
    {
        var workshopId = mod.WorkshopId?.ToString(CultureInfo.InvariantCulture);
        var id = ReferenceId(mod);
        return new ShareContentEntry(
            id,
            mod.Name,
            ShareContentKinds.Mod,
            Version: string.IsNullOrWhiteSpace(mod.Version) ? null : mod.Version,
            Provider: mod.WorkshopId is null ? "local" : "steam-workshop",
            ProjectId: workshopId,
            Required: true)
        {
            InstallHint = workshopId is null
                ? null
                : $"rl terraria mods install {workshopId} --allow-sources --allow-launch",
        };
    }

    private static TerrariaSharePayload ReadPayload(ShareProfileDocument profile)
    {
        if (!string.Equals(profile.Payload.Kind, PayloadKind, StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                $"Expected a '{PayloadKind}' payload but the profile declares "
                + $"'{profile.Payload.Kind}'.");
        }
        TerrariaSharePayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<TerrariaSharePayload>(
                profile.Payload.Json, Json);
        }
        catch (JsonException exception)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "The tModLoader payload is not readable JSON: " + exception.Message);
        }
        if (payload is null || payload.Mods is null)
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "The tModLoader payload is missing its mod list.");
        }
        foreach (var mod in payload.Mods)
        {
            if (string.IsNullOrWhiteSpace(mod.Name))
            {
                throw new ShareException(
                    ShareCodes.InvalidProfile,
                    "A mod in the tModLoader payload has an empty name.");
            }
        }
        return payload;
    }

    private static TerrariaMod? Find(
        IReadOnlyList<TerrariaMod> local,
        TerrariaShareMod desired)
    {
        if (desired.WorkshopId is { } id)
        {
            var byId = local.FirstOrDefault(mod => mod.WorkshopId == id);
            if (byId is not null)
            {
                return byId;
            }
        }
        return local.FirstOrDefault(mod => string.Equals(
            mod.Name, desired.Name, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>One pinned tModLoader mod inside a shared enabled set.</summary>
internal sealed record TerrariaShareMod(
    string Name,
    ulong? WorkshopId,
    string Version,
    bool Enabled);

/// <summary>The game-owned schema written into a shared profile's payload.</summary>
internal sealed record TerrariaSharePayload(IReadOnlyList<TerrariaShareMod> Mods);
