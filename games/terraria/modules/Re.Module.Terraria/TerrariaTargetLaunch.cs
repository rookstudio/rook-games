using System.Globalization;
using Re.Abi;
using Re.Eco.Terraria;
using Re.Kernel.Contracts;
using Re.Product;
using Re.Steam;
using Re.Vocab.Core;

namespace Re.Module.Terraria;

internal sealed class TerrariaTargetLaunch(TerrariaGame game, IGameLaunchGate? gate)
    : ILaunchable, IStorageBoundaryProvider
{
    internal const string Kind = "terraria:launch";

    public Task<StorageBoundaryDeclaration> DescribeAsync(EntityRef subject, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (subject.Kind != Kind) throw new ArgumentException("Not a Terraria launch.", nameof(subject));
        if (!uint.TryParse(subject.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var app)
            || app is not (TerrariaSteam.VanillaAppId or TerrariaSteam.TModLoaderAppId))
            throw new ArgumentException("Unknown Terraria edition.", nameof(subject));
        var directory = game.Environment?.FindApp(app)?.InstallDirectory;
        return Task.FromResult(new StorageBoundaryDeclaration([], directory is null ? [] :
            [new SealedSubtreeDeclaration("fs", directory, "store-owned", Custody.Borrowed)]));
    }

    public async Task<LaunchDescription> DescribeAsync(EntityRef subject, LaunchRequest request, CancellationToken ct)
    {
        if (subject.Kind != Kind || !uint.TryParse(subject.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var app)
            || app is not (TerrariaSteam.VanillaAppId or TerrariaSteam.TModLoaderAppId))
            throw new InvalidOperationException("Unknown Terraria edition.");
        if (request.ExecutableTarget is not null || request.Offline || request.ServerAddress is not null
            || request.ServerPort is not null || request.Arguments is { Count: > 0 }
            || request.Identity is { } identity && (identity.Mode != LaunchIdentityMode.Default || identity.Id is not null))
            throw new InvalidOperationException("Steam manages the executable, arguments and account.");
        var modded = app == TerrariaSteam.TModLoaderAppId;
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        if (game.Environment is not { } steam || !status.Vanilla.Installed || modded && !status.TModLoader.Installed)
            throw new InvalidOperationException("Install the selected edition and Terraria in Steam first.");
        var command = new SteamClient(steam).LaunchSpec(app);
        var install = modded ? status.TModLoader : status.Vanilla;
        return new LaunchDescription(command.Program, command.Arguments, install.InstallDirectory!,
            new Dictionary<string, string>(), new Dictionary<string, SecretRef>(), ProcessOwnership.Handoff,
            Caveat: "Steam manages the game process.",
            Play: new PlayDescriptor(TerrariaGameStatus.EcosystemId, "Terraria", modded ? "install" : "vanilla",
                modded ? "tModLoader" : "Terraria", Tracking: PlayTracking.External));
    }

    public async Task<ProcessOutcome> StartAsync(EntityRef subject, LaunchRequest request,
        LaunchDescription approved, IProcessStarter starter, CancellationToken ct)
    {
        static ProcessOutcome Refused(string reason) => new(false, false, null, null, null, reason, TimeSpan.Zero);
        if (gate is not null)
        {
            var decision = await gate.PrepareLaunchAsync(TerrariaGameStatus.EcosystemId, ContentInstanceIds.Single, ct)
                .ConfigureAwait(false);
            if (!decision.Allowed) return Refused(decision.BlockingReason ?? "Launch blocked.");
        }
        var current = await DescribeAsync(subject, request, ct).ConfigureAwait(false);
        if (approved.Executable != current.Executable || approved.WorkingArea != current.WorkingArea
            || !approved.Arguments.SequenceEqual(current.Arguments, StringComparer.Ordinal)
            || approved.Play != current.Play || approved.Ownership != current.Ownership
            || approved.Environment.Count != 0 || approved.Secrets.Count != 0 || approved.Areas is { Count: > 0 })
            return Refused("The Steam command or edition changed. Start the game again.");
        return await starter.StartAsync(new ProcessSpec(approved.Executable, approved.Arguments, approved.WorkingArea,
            approved.Areas, approved.Environment, approved.Secrets, WaitForExit: false,
            new Dictionary<string, string>(), ProcessOwnership.Handoff), ct).ConfigureAwait(false);
    }
}
