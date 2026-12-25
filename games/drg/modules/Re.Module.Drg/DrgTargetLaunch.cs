using Re.Abi;
using Re.Eco.Drg;
using Re.Kernel.Contracts;
using Re.Vocab.Core;
using Re.Steam;

namespace Re.Module.Drg;

/// <summary>Steam owns the process. Profile selection and deployment are separate, planned writes;
/// neither preview nor start may silently change the installation.</summary>
internal sealed class DrgTargetLaunch(DrgGame game, DrgLaunch launch, IGameLaunchGate? gate)
    : ILaunchable, IStorageBoundaryProvider
{
    internal const string Kind = "drg:launch";
    internal const string VanillaId = "drg:vanilla";
    internal const string OfficialId = "drg:official";

    internal static bool IsVanilla(DrgStatus status) =>
        status.Integration.Kind == DrgIntegrationKind.None && !status.RuntimeFilePresent;

    public Task<StorageBoundaryDeclaration> DescribeAsync(EntityRef subject, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (subject.Kind != Kind) throw new ArgumentException("Not a DRG launch.", nameof(subject));
        // The handoff only reads the working directory. Deployment has separate write grants.
        var directory = game.Environment?.FindApp(DrgSteam.AppId)?.InstallDirectory;
        return Task.FromResult(new StorageBoundaryDeclaration([], directory is null ? [] :
            [new SealedSubtreeDeclaration("fs", directory, "store-owned", Custody.Borrowed)]));
    }

    public async Task<LaunchDescription> DescribeAsync(EntityRef subject, LaunchRequest request, CancellationToken ct)
    {
        if (subject.Kind != Kind) throw new ArgumentException("Not a DRG launch.", nameof(subject));
        if (request.ExecutableTarget is not null || request.Offline || request.ServerAddress is not null
            || request.ServerPort is not null || request.Arguments is { Count: > 0 }
            || request.Identity is { } identity && (identity.Mode != LaunchIdentityMode.Default || identity.Id is not null))
            throw new InvalidOperationException("Steam manages the executable, arguments and account for this game.");
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var builtIn = subject.Id is VanillaId or OfficialId;
        if (builtIn ? !IsVanilla(status) : status.ActiveProfile is not { Readable: true } active
            || active.Name != subject.Id || !(status.EnabledMods == 0 ? IsVanilla(status) : status.Integration.IsCurrent))
            throw new InvalidOperationException("The selected profile does not match the installed game files.");
        if (game.Environment is not { } steam || !status.App.Installed || !status.App.MainPakPresent || status.Running)
            throw new InvalidOperationException("Check the Steam installation and close any running game first.");
        IReadOnlyList<string> arguments = subject.Id == VanillaId ? ["-disablemodding"] : [];
        if (!builtIn)
        {
            var preview = await launch.LaunchAsync(false, [], ct, status).ConfigureAwait(false);
            if (!preview.Preview) throw new InvalidOperationException(preview.Error);
            arguments = preview.Arguments;
        }
        var command = new SteamClient(steam).LaunchSpec(DrgSteam.AppId, arguments);
        return new LaunchDescription(command.Program, command.Arguments, status.App.InstallDirectory!,
            new Dictionary<string, string>(), new Dictionary<string, SecretRef>(), ProcessOwnership.Handoff,
            Caveat: "Steam manages the game process and compatibility tool.",
            Play: new PlayDescriptor(DrgGameStatus.EcosystemId, DrgSteam.DisplayName, subject.Id,
                subject.Id switch { VanillaId => "Vanilla", OfficialId => "Official mod.io", _ => subject.Id },
                Tracking: PlayTracking.External));
    }

    public async Task<ProcessOutcome> StartAsync(EntityRef subject, LaunchRequest request,
        LaunchDescription approved, IProcessStarter starter, CancellationToken ct)
    {
        static ProcessOutcome Refused(string reason) => new(false, false, null, null, null, reason, TimeSpan.Zero);
        if (gate is not null)
        {
            var decision = await gate.PrepareLaunchAsync(DrgGameStatus.EcosystemId, subject.Id, ct).ConfigureAwait(false);
            if (!decision.Allowed) return Refused(decision.BlockingReason ?? "Launch blocked.");
        }
        LaunchDescription current;
        try
        {
            current = await DescribeAsync(subject, request, ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException error)
        {
            return Refused(error.Message);
        }
        if (approved.Executable != current.Executable || approved.WorkingArea != current.WorkingArea
            || !approved.Arguments.SequenceEqual(current.Arguments, StringComparer.Ordinal)
            || approved.Play != current.Play || approved.Ownership != current.Ownership
            || approved.Environment.Count != 0 || approved.Secrets.Count != 0 || approved.Areas is { Count: > 0 })
            return Refused("The Steam command or profile changed. Start the game again.");
        return await starter.StartAsync(new ProcessSpec(current.Executable, current.Arguments, current.WorkingArea,
            current.Areas, current.Environment, current.Secrets, WaitForExit: false,
            new Dictionary<string, string>(), ProcessOwnership.Handoff), ct).ConfigureAwait(false);
    }
}
