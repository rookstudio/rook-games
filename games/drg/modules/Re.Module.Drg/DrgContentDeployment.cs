using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Re.Eco.Drg;
using Re.GameKit;
using Re.Product;

namespace Re.Module.Drg;

/// <summary>Deep Rock Galactic's two generated outputs on the game-neutral deployment engine: the
/// integration <c>mods_P.pak</c> and its optional runtime file. The profile document stays intent; the
/// artifact is built once per profile digest and reused by the plan and apply that follow it.</summary>
internal sealed class DrgContentDeployment(
    DrgLayout layout,
    DrgIntegrator integrator,
    Func<bool>? isGameRunning = null) : IContentDeployment, IContentDeploymentIngest
{
    private const string PaksRoot = "paks";
    private const string BinRoot = "bin";
    private readonly Func<bool> _isGameRunning = isGameRunning ?? DrgProcess.IsRunning;

    /// <inheritdoc />
    public string GameId => DrgGameStatus.EcosystemId;

    /// <inheritdoc />
    public async Task<ContentDeploymentState> InspectAsync(
        string instanceId, bool deep = false, CancellationToken ct = default)
    {
        var engine = Engine(instanceId);
        return await engine.InspectAsync(InstallId, deep, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ContentDeploymentPlan> PlanAsync(
        string instanceId,
        string method = ContentDeploymentMethods.Auto,
        CancellationToken ct = default)
    {
        var desired = await DesiredAsync(instanceId, ct).ConfigureAwait(false);
        var engine = Engine(instanceId);
        var plan = await engine.PlanAsync(InstallId, desired, method, ct).ConfigureAwait(false);
        if (desired.Count != 0 || !plan.CanApply) return plan;
        var state = await engine.InspectAsync(InstallId, deep: false, ct).ConfigureAwait(false);
        return (await WithLegacyBackupsAsync(instanceId, state, plan, ct).ConfigureAwait(false)).Plan;
    }

    /// <inheritdoc />
    public async Task<ContentDeploymentResult> ApplyAsync(
        ContentDeploymentRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await ApplyCoreAsync(request.InstanceId, force: false, request, progress, ct)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<ContentDeploymentIngestResult> IngestAsync(
        ContentDeploymentIngestRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Engine(request.InstanceId).IngestAsync(InstallId, request, ct);
    }

    /// <summary>Applies with the product's explicit force consent for a foreign pak or runtime.</summary>
    internal async Task<DrgApplyResult> ApplyProfileAsync(
        string profile,
        bool force,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var warnings = new List<string>();
        await integrator.RefreshProviderAsync(ct).ConfigureAwait(false);
        var previous = await integrator.InspectAsync(profile, ct).ConfigureAwait(false);
        DrgBackups.Capture(layout, previous, warnings);
        await ApplyCoreAsync(profile, force, request: null, progress, ct).ConfigureAwait(false);
        var state = await integrator.InspectAsync(profile, ct).ConfigureAwait(false);
        return new DrgApplyResult(
            true,
            profile,
            new DrgProfiles(layout).Read(profile).Mods.Count(mod => mod.Enabled),
            state.Path ?? layout.ModsPak ?? string.Empty,
            state.Size ?? 0,
            state.Sha256 ?? string.Empty,
            stopwatch.Elapsed,
            warnings);
    }

    private async Task<ContentDeploymentResult> ApplyCoreAsync(
        string profile,
        bool force,
        ContentDeploymentRequest? request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct)
    {
        if (_isGameRunning())
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoApply,
                "Deep Rock Galactic is running. Close it before applying content.");
        }
        await integrator.RefreshProviderAsync(ct).ConfigureAwait(false);
        var desired = await DesiredAsync(profile, ct).ConfigureAwait(false);
        var engine = Engine(profile);
        var state = await engine.InspectAsync(InstallId, deep: false, ct).ConfigureAwait(false);
        if (!force)
            await RefuseForeignTargetsAsync(profile, state, ct).ConfigureAwait(false);
        IReadOnlyList<ContentOperation> backups = [];
        if (request is not null && desired.Count == 0)
        {
            var enginePlan = await engine.PlanAsync(InstallId, desired, request.Method, ct).ConfigureAwait(false);
            var reviewed = await WithLegacyBackupsAsync(profile, state, enginePlan, ct).ConfigureAwait(false);
            if (!request.Confirmed || request.ExpectedPlanHash != reviewed.Plan.PlanHash)
                throw new ContentCapabilityException(ContentDeploymentErrorCodes.PlanMismatch,
                    "The installed files changed. Check the game again before switching.");
            backups = reviewed.Backups;
            request = request with { ExpectedPlanHash = enginePlan.PlanHash };
        }
        if (request is null)
        {
            var method = ContentDeploymentMethods.Copy;
            var plan = await engine.PlanAsync(InstallId, desired, method, ct)
                .ConfigureAwait(false);
            request = new ContentDeploymentRequest(
                InstallId,
                Confirmed: true,
                Method: method,
                ExpectedPlanHash: plan.PlanHash);
        }
        else
        {
            request = request with { InstanceId = InstallId };
        }
        var applied = await engine.ApplyAsync(InstallId, desired, request, progress, ct).ConfigureAwait(false);
        if (!applied.Applied || backups.Count == 0) return applied;
        ParkLegacyFiles(backups);
        return applied with { BackedUp = applied.BackedUp + backups.Count };
    }

    /// <inheritdoc />
    public async Task<ContentDeploymentRecovery> RecoverAsync(
        string instanceId, CancellationToken ct = default)
    {
        var engine = Engine(instanceId);
        return await engine.RecoverAsync(InstallId, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ContentDeploymentResult> PurgeAsync(
        ContentDeploymentPurgeRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_isGameRunning())
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoApply,
                "Deep Rock Galactic is running. Close it before removing content.");
        }
        return await Engine(request.InstanceId)
            .PurgeAsync(InstallId, request, progress, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Removes both generated outputs through the engine and returns the product result.
    /// A foreign artifact is left alone unless the caller passed force.</summary>
    internal async Task<DrgUninstallResult> UninstallAsync(bool force, CancellationToken ct)
    {
        if (layout.GameDirectory is null)
        {
            return new DrgUninstallResult(
                false, null, "No integration pak is installed.", []);
        }
        var profile = layout.ActiveProfileName() ?? DrgProfiles.DefaultName;
        var state = await Engine(profile).InspectAsync(InstallId, deep: false, ct)
            .ConfigureAwait(false);
        if (!force)
        {
            await RefuseForeignTargetsAsync(profile, state, ct).ConfigureAwait(false);
        }
        var before = layout.ModsPak is { } pak && File.Exists(pak);
        var result = await PurgeAsync(
                new ContentDeploymentPurgeRequest(InstallId, Confirmed: true, Force: force),
                progress: null,
                ct)
            .ConfigureAwait(false);
        return new DrgUninstallResult(
            before || result.Removed > 0,
            layout.ModsPak,
            before ? "Removed the integration pak and Rook's deployment record." :
                "No engine-owned integration was installed.",
            result.Warnings);
    }

    /// <summary>Forgets the install-level record when the game install is removed or repointed.</summary>
    internal Task<bool> ForgetAsync(CancellationToken ct = default) =>
        Engine(InstallId).ForgetAsync(InstallId, ct);

    private const string InstallId = "install";

    private ContentDeploymentEngine Engine(string instanceId)
    {
        _ = instanceId;
        var game = layout.GameDirectory
            ?? throw new ContentCapabilityException(
                ContentErrorCodes.NoGame,
                "Deep Rock Galactic is not installed.");
        var paks = Path.Combine(game, "FSD", "Content", "Paks");
        var bin = Path.Combine(game, "FSD", "Binaries", "Win64");
        return new ContentDeploymentEngine(
            Path.Combine(layout.LauncherRoot, "deployment", InstallId),
            new ContentDeploymentLayout(
                [new ContentRoot(PaksRoot, paks), new ContentRoot(BinRoot, bin)],
                [
                    new ContentFileTarget(PaksRoot, "FSD-WindowsNoEditor.pak"),
                    new ContentFileTarget(BinRoot, "FSD-Win64-Shipping.exe"),
                ],
                CaseInsensitive: null,
                DefaultMethod: ContentDeploymentMethods.Copy));
    }

    private async Task<IReadOnlyList<ContentDeploymentFile>> DesiredAsync(
        string instanceId,
        CancellationToken ct)
    {
        if (layout.GameDirectory is null)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoGame,
                "Deep Rock Galactic is not installed.");
        }
        if (layout.MainPak is not { } mainPak || !File.Exists(mainPak))
        {
            throw new InvalidOperationException(
                "FSD-WindowsNoEditor.pak is missing; verify the Steam install first.");
        }
        if (instanceId is DrgTargetLaunch.VanillaId or DrgTargetLaunch.OfficialId) return [];
        var active = layout.ActiveProfileName();
        if (active is null || !string.Equals(active, instanceId, StringComparison.Ordinal))
        {
            var current = await Engine(instanceId).InspectAsync(InstallId, deep: false, ct)
                .ConfigureAwait(false);
            if (current.Files.Any(file => file.EntryId is not null))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.NoInstance,
                    active is null
                        ? "No DRG profile is active; deployment owns files."
                        : $"DRG deploys only the active profile '{active}', not '{instanceId}'.");
            }
            return [];
        }

        var profiles = new DrgProfiles(layout);
        var document = profiles.Read(active);
        var enabled = document.Mods.Where(mod => mod.Enabled).ToArray();
        if (enabled.Length == 0)
            return [];

        var (artifact, size, sha256) = await integrator
            .BuildArtifactAsync(active, enabled, ct)
            .ConfigureAwait(false);
        var runtime = await integrator.MaterializeRuntimeFileAsync(ct).ConfigureAwait(false);
        var files = new List<ContentDeploymentFile>
        {
            new(
                "pak:" + sha256,
                new ContentFileTarget(PaksRoot, "mods_P.pak"),
                artifact,
                sha256,
                size,
                ContentDeploymentOrigins.Generated),
        };
        if (runtime is not null)
        {
            var runtimeSha = AtomicFile.Sha256File(runtime);
            files.Add(new ContentDeploymentFile(
                "runtime:" + runtimeSha,
                new ContentFileTarget(BinRoot, Path.GetFileName(runtime)),
                runtime,
                runtimeSha,
                new FileInfo(runtime).Length,
                ContentDeploymentOrigins.Generated));
        }
        return files;
    }

    // A previous launcher profile can leave a marked pak and a known runtime without this
    // installation's ownership record. Never claim these as engine-owned or delete them.
    private async Task<(ContentDeploymentPlan Plan, IReadOnlyList<ContentOperation> Backups)> WithLegacyBackupsAsync(
        string profile, ContentDeploymentState state, ContentDeploymentPlan plan, CancellationToken ct)
    {
        if (profile is not (DrgTargetLaunch.VanillaId or DrgTargetLaunch.OfficialId)
            && profile != layout.ActiveProfileName()) return (plan, []);
        var backups = new List<ContentOperation>(2);
        void Include(string root, string? path)
        {
            if (path is null || !File.Exists(path)) return;
            var target = new ContentFileTarget(root, Path.GetFileName(path));
            if (state.Files.Any(file => file.EntryId is not null && file.Target == target)) return;
            DrgConfinement.EnsureNoLinks(layout.GameDirectory!, path);
            backups.Add(new ContentOperation(ContentDeploymentOperationKinds.Backup, target, null,
                "previous-integration", AtomicFile.Sha256File(path)));
        }
        Include(PaksRoot, layout.ModsPak);
        Include(BinRoot, layout.RuntimeFile);
        if (backups.Count == 0) return (plan, []);
        await integrator.RefreshProviderAsync(ct).ConfigureAwait(false);
        await RefuseForeignTargetsAsync(profile, state, ct).ConfigureAwait(false);
        var fingerprint = string.Join('|', backups.Select(b => $"{b.Target.RootId}:{b.ExpectedSha256}"));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{plan.PlanHash}|{profile}|{fingerprint}"));
        return (plan with
        {
            PlanHash = Convert.ToHexStringLower(hash),
            Operations = [.. plan.Operations, .. backups],
            Warnings = [.. plan.Warnings, "Move the existing integration to .rook-backups in the game folder before playing."],
        }, backups);
    }

    private void ParkLegacyFiles(IReadOnlyList<ContentOperation> backups)
    {
        var root = layout.GameDirectory!;
        var folder = ".rook-backups/" + Guid.NewGuid().ToString("N");
        using var files = DrgConfinement.Files(root);
        files.CreateDirectory(folder);
        foreach (var backup in backups)
        {
            var path = backup.Target.RootId == PaksRoot ? layout.ModsPak! : layout.RuntimeFile!;
            DrgConfinement.EnsureNoLinks(root, path);
            using var input = File.OpenRead(path);
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(input)), backup.ExpectedSha256,
                StringComparison.OrdinalIgnoreCase))
                throw new ContentCapabilityException(ContentDeploymentErrorCodes.PlanMismatch, "The integration changed.");
            input.Position = 0;
            files.Write(folder + "/" + Path.GetFileName(path), input, DrgConfinement.DefaultMode, false);
            files.Remove(DrgConfinement.Relative(root, path));
        }
        files.Commit();
    }

    private async Task RefuseForeignTargetsAsync(
        string profile,
        ContentDeploymentState state,
        CancellationToken ct)
    {
        var owned = state.Files
            .Where(file => file.EntryId is not null)
            .Select(file => (file.Target.RootId, file.Target.RelativePath))
            .ToHashSet();
        var pak = layout.ModsPak;
        if (pak is not null && File.Exists(pak) && !owned.Contains((PaksRoot, "mods_P.pak")))
        {
            var active = profile is DrgTargetLaunch.VanillaId or DrgTargetLaunch.OfficialId
                ? layout.ActiveProfileName() ?? DrgProfiles.DefaultName : profile;
            var current = await integrator.InspectAsync(active, ct).ConfigureAwait(false);
            if (current.Kind is DrgIntegrationKind.Foreign or DrgIntegrationKind.Invalid)
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.NoApply,
                    current.Detail + " Pass --force after reviewing the existing pak.");
            }
        }
        var runtime = layout.RuntimeFile;
        if (runtime is not null && File.Exists(runtime)
            && !owned.Contains((BinRoot, "x3daudio1_7.dll"))
            && !integrator.IsCurrentRuntimeFile(runtime))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoApply,
                "A different runtime file is installed. Pass --force after reviewing it.");
        }
    }
}

