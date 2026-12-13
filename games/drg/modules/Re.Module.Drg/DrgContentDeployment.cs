using System.Diagnostics;
using Re.Eco.Drg;
using Re.GameKit;
using Re.Product;

namespace Re.Module.Drg;

/// <summary>Deep Rock Galactic's two generated outputs on the game-neutral deployment engine: the
/// integration <c>mods_P.pak</c> and Rook's Mint hook. The profile document stays intent; the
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
        return await Engine(instanceId).PlanAsync(InstallId, desired, method, ct)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ContentDeploymentResult> ApplyAsync(
        ContentDeploymentRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await ApplyCoreAsync(request.InstanceId, force: false, progress, ct)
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

    /// <summary>Applies with the product's explicit force consent for a foreign pak or hook.</summary>
    internal async Task<DrgApplyResult> ApplyProfileAsync(
        string profile,
        bool force,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var warnings = new List<string>();
        DrgBackups.Capture(layout, integrator.Inspect(profile), warnings);
        await ApplyCoreAsync(profile, force, progress, ct).ConfigureAwait(false);
        var state = integrator.Inspect(profile);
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
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct)
    {
        if (_isGameRunning())
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoApply,
                "Deep Rock Galactic is running. Close it before applying content.");
        }
        var desired = await DesiredAsync(profile, ct).ConfigureAwait(false);
        var engine = Engine(profile);
        var state = await engine.InspectAsync(InstallId, deep: false, ct).ConfigureAwait(false);
        if (!force)
            RefuseForeignTargets(profile, state);
        return await engine.ApplyAsync(
                InstallId,
                desired,
                new ContentDeploymentRequest(InstallId, Confirmed: true, ContentDeploymentMethods.Copy),
                progress,
                ct)
            .ConfigureAwait(false);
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
            RefuseForeignTargets(profile, state);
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
        var hook = DrgMintHook.Materialize(layout);
        var hookSha = AtomicFile.Sha256File(hook);
        var files = new List<ContentDeploymentFile>
        {
            new(
                "pak:" + sha256,
                new ContentFileTarget(PaksRoot, "mods_P.pak"),
                artifact,
                sha256,
                size,
                ContentDeploymentOrigins.Generated),
            new(
                "hook:" + hookSha,
                new ContentFileTarget(BinRoot, "x3daudio1_7.dll"),
                hook,
                hookSha,
                new FileInfo(hook).Length,
                ContentDeploymentOrigins.Generated),
        };
        if (layout.MintHookLog is { } log
            && DrgHookLog.Inspect(log, true).Status == DrgCheckStatus.Fail)
        {
            // The hook appends to this log. Applying a fresh hook is a new native attempt, so the
            // failed outcome is reset through the same journaled deployment instead of lingering
            // and blocking every later launch.
            files.Add(new ContentDeploymentFile(
                "hook-log:reset",
                new ContentFileTarget(BinRoot, "mint_hook.log"),
                HookLogResetSource(),
                ResetSha256,
                0,
                ContentDeploymentOrigins.Generated));
        }
        return files;
    }

    /// <summary>Resets a failed hook log before launch when the installed hook is the current build
    /// and the failure predates it, so an outdated attempt cannot block play forever. A failure
    /// newer than the installed hook is the current build's own result and is refused instead of
    /// retried in a loop.</summary>
    internal async Task<DrgHookLogPreparation> PrepareHookLogAsync(CancellationToken ct)
    {
        var logPath = layout.MintHookLog;
        var hookPath = layout.MintHook;
        if (logPath is null || hookPath is null || layout.ModsPak is not { } pak
            || !File.Exists(pak))
        {
            return new DrgHookLogPreparation(false, null, null);
        }
        var state = DrgHookLog.Inspect(logPath, true);
        if (state.Status != DrgCheckStatus.Fail)
            return new DrgHookLogPreparation(false, null, null);
        if (!File.Exists(hookPath) || !DrgMintHook.IsBundled(hookPath))
        {
            // Launch reports the missing or foreign hook with its own fix; do not overwrite the
            // clearer refusal with a log reset.
            return new DrgHookLogPreparation(false, null, null);
        }
        var profile = layout.ActiveProfileName() ?? DrgProfiles.DefaultName;
        var document = new DrgProfiles(layout).TryRead(profile);
        if (document is null || !document.Mods.Any(mod => mod.Enabled))
        {
            // A deployment with no enabled mods would remove the owned pak; a stale pak is the
            // launch path's decision, not a reason to clear files.
            return new DrgHookLogPreparation(false, null, null);
        }
        if (!DrgHookLog.IsStale(logPath, hookPath))
        {
            return new DrgHookLogPreparation(
                false,
                "The native hook failed on the installed build: " + state.Detail
                + " That log is newer than the hook, so reinstalling the same build would repeat "
                + "it. Inspect FSD/Binaries/Win64/mint_hook.log, then try "
                + "rl drg mods apply --allow-write --force.",
                state.Detail);
        }
        if (_isGameRunning())
        {
            return new DrgHookLogPreparation(
                false,
                "Deep Rock Galactic is running. Close it before the hook log can be reset.",
                state.Detail);
        }
        await ApplyCoreAsync(profile, force: false, progress: null, ct).ConfigureAwait(false);
        var after = DrgHookLog.Inspect(logPath, true);
        return after.Status == DrgCheckStatus.Fail
            ? new DrgHookLogPreparation(
                false,
                "The hook log still reports a failure after it was reset: " + after.Detail,
                state.Detail)
            : new DrgHookLogPreparation(true, null, state.Detail);
    }

    private static readonly string ResetSha256 = AtomicFile.Sha256(ReadOnlySpan<byte>.Empty);

    private string HookLogResetSource()
    {
        var directory = Path.Combine(layout.CacheRoot, "hook");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "mint_hook.log.reset");
        if (!File.Exists(path) || new FileInfo(path).Length != 0)
            AtomicFile.Write(path, ReadOnlySpan<byte>.Empty);
        return path;
    }

    private void RefuseForeignTargets(string profile, ContentDeploymentState state)
    {
        var owned = state.Files
            .Where(file => file.EntryId is not null)
            .Select(file => (file.Target.RootId, file.Target.RelativePath))
            .ToHashSet();
        var pak = layout.ModsPak;
        if (pak is not null && File.Exists(pak) && !owned.Contains((PaksRoot, "mods_P.pak")))
        {
            var current = integrator.Inspect(profile);
            if (current.Kind is DrgIntegrationKind.Foreign or DrgIntegrationKind.Invalid)
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.NoApply,
                    current.Detail + " Pass --force after reviewing the existing pak.");
            }
        }
        var hook = layout.MintHook;
        if (hook is not null && File.Exists(hook)
            && !owned.Contains((BinRoot, "x3daudio1_7.dll"))
            && !DrgMintHook.IsBundled(hook))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoApply,
                "A different Mint proxy DLL is installed. Pass --force after reviewing it.");
        }
    }
}

/// <summary>What a launch-time hook-log preparation did. <see cref="Refusal"/> is set when the
/// current build's own hook failed and must be inspected instead of retried.</summary>
internal sealed record DrgHookLogPreparation(
    bool Reset,
    string? Refusal,
    string? Detail);
