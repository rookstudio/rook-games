using Re.Abi;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.RimWorld;

/// <summary>Describes and starts RimWorld's native process. The executable and its fixed arguments
/// are what discovery already resolved; the only additions are the arguments a person typed after
/// <c>--args</c>. Nothing is written here: the description names a target, and the bound process
/// boundary decides whether it may run.
///
/// <para>RimWorld is launched as a detached child with the game directory as its working area and no
/// environment changes, which is what the direct <see cref="RimWorldLauncher"/> path does; the game
/// is expected to outlive the launcher. The Steam fallback and Steam-owned install stay below this
/// seam, in discovery and the launcher.</para></summary>
public sealed class RimWorldLaunch(
    RimWorldWorkspace workspace,
    IReadOnlyList<string>? extraArguments = null) : ILaunchable
{
    private readonly IReadOnlyList<string> _extraArguments = extraArguments ?? [];

    /// <inheritdoc />
    public Task<LaunchDescription> DescribeAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, RimWorldSubject.Kind, StringComparison.Ordinal))
            throw new ArgumentException("The subject is not a RimWorld install.", nameof(subject));
        ct.ThrowIfCancellationRequested();

        var install = workspace.RequireInstall();
        var executable = RimWorldLauncher.FindExecutable(
                install.GameDir!, RuntimePlatformExtensions.From(workspace.Platform))
            ?? throw new InvalidOperationException(
                "No RimWorld executable was found. Set the install directory with: "
                + "rl rimworld setup --game-dir <path>");

        // The game directory is where the child starts, exactly as a direct start does; the module's
        // journal grants that read for the one process it starts. No placeholder areas are used
        // because this is a native executable, not a JVM launch.
        return Task.FromResult(new LaunchDescription(
            executable.Program,
            [.. executable.Arguments, .. _extraArguments],
            install.GameDir!,
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, SecretRef>(StringComparer.Ordinal),
            ProcessOwnership.Detached,
            Caveat: null));
    }

    /// <inheritdoc />
    public Task<ProcessOutcome> StartAsync(
        EntityRef subject,
        LaunchRequest request,
        LaunchDescription approved,
        IProcessStarter starter,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(approved);
        ArgumentNullException.ThrowIfNull(starter);
        var spec = new ProcessSpec(
            approved.Executable,
            approved.Arguments,
            approved.WorkingArea,
            approved.Areas,
            new Dictionary<string, string>(StringComparer.Ordinal),
            approved.Secrets,
            WaitForExit: false,
            new Dictionary<string, string>(StringComparer.Ordinal),
            ProcessOwnership.Detached);
        return starter.StartAsync(spec, ct);
    }
}
