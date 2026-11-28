using Re.Abi;
using Re.Kernel.Contracts;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Eco.Sunrise.Tests;

internal sealed class VocabularyPlugin : IPlugin
{
    public static readonly PluginId Id = new("re.vocab");

    public void Configure(IPluginBuilder builder)
    {
        builder.DefineExtensionPoint<SubjectKindDeclaration>(
            VocabularyPoints.SubjectKinds,
            new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.DeclarationOrder,
                OnConflict.AllHonored,
                MinimumTrust: TrustLevel.Signed,
                Wire: WireMode.Serializable));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class FakeLauncher : ISunriseLauncher
{
    public string Executable => "/fake/sunrise-launcher";

    public List<SunriseInstance> Instances { get; } =
    [
        new(
            "sunrise",
            "Sunrise",
            "default",
            "/tmp/sunrise",
            null,
            null,
            true,
            null,
            null,
            null,
            0,
            null),
        new(
            "demo",
            "Demo",
            "own",
            "/tmp/sunrise/instances/demo",
            "#3fa7d6",
            "friends",
            false,
            "v2026.11.01",
            "Nightly 2026-11-01",
            null,
            3725,
            1_760_000_000_000),
    ];

    public SunriseVersions Versions { get; } = new(
        [new SunriseVersion("v2026.11.01", null, null, true, true, false)],
        "v2026.11.01");

    public SunriseAccounts Accounts { get; set; } = new(
        [new SunriseAccount("Alex", "uuid-alex", true, "ready", null)],
        true,
        true);

    public List<SunriseMod> Mods { get; } =
    [
        new("Zoom", "1.2.0", "Sunrise", "zoom", "zoom.smod", "sha256:abc", "mod"),
    ];

    public Task<SunriseStatus> StatusAsync(CancellationToken ct) =>
        Task.FromResult(new SunriseStatus(Executable, "sunrise-launcher test", Instances, Versions, Accounts));

    public Task<IReadOnlyList<SunriseInstance>> InstancesAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SunriseInstance>>(Instances);

    public Task<SunriseVersions> VersionsAsync(bool includeAvailable, CancellationToken ct) =>
        Task.FromResult(Versions);

    public Task<SunriseAccounts> AccountsAsync(CancellationToken ct) =>
        Task.FromResult(Accounts);

    public Task<IReadOnlyList<SunriseMod>> ModsAsync(string instanceId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SunriseMod>>(Mods);
}

internal sealed class FakeGames : ISunriseGames
{
    public SunriseGameInstallation Locate(SunriseInstance instance, string versionTag) =>
        new(
            versionTag,
            versionTag,
            $"/games/sunrise/versions/{versionTag}",
            $"/games/sunrise/versions/{versionTag}/sunrise-client",
            $"/games/sunrise/versions/{versionTag}/.local/sunrise-client/26.3",
            instance.Home,
            "26.3",
            "/games/sunrise/sessions");
}

internal sealed class FakeSessions(SunriseSession? session) : ISunriseSessionSource
{
    public Task<bool> CanProvideAsync(CancellationToken ct) =>
        Task.FromResult(session is not null);

    public Task<SunriseSession?> GetAsync(CancellationToken ct) =>
        Task.FromResult(session);
}

internal sealed class SessionCapturingStarter : IProcessStarter
{
    public ProcessSpec? Spec { get; private set; }
    public string? SessionPath { get; private set; }
    public string? SessionJson { get; private set; }
    public UnixFileMode? SessionMode { get; private set; }

    public Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct)
    {
        Spec = spec;
        SessionPath = spec.Environment["SUNRISE_SESSION_FILE"];
        SessionJson = File.ReadAllText(SessionPath!);
        if (!OperatingSystem.IsWindows())
            SessionMode = File.GetUnixFileMode(SessionPath!);
        return Task.FromResult(new ProcessOutcome(
            Started: true,
            Successful: true,
            ExitCode: 0,
            StandardOutput: null,
            StandardError: null,
            Error: null,
            Duration: TimeSpan.Zero));
    }
}

internal sealed class RecordingStarter : IProcessStarter
{
    public ProcessSpec? Spec { get; private set; }

    public ProcessOutcome Outcome { get; init; } = new(
        Started: true,
        Successful: true,
        ExitCode: 0,
        StandardOutput: null,
        StandardError: null,
        Error: null,
        Duration: TimeSpan.Zero);

    public Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct)
    {
        Spec = spec;
        return Task.FromResult(Outcome);
    }
}
