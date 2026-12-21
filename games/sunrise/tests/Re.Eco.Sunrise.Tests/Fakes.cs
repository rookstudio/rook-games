using Re.Abi;
using Re.GameKit;
using Re.Kernel.Contracts;
using Re.Platform;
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

internal sealed class TestPlatformEnvironment(bool? isWindows = null, bool? isLinux = null)
    : IPlatformEnvironment
{
    private readonly Dictionary<string, string> _variables = new(StringComparer.Ordinal);

    public TestPlatformEnvironment SetVariable(string name, string? value)
    {
        if (value is null)
            _variables.Remove(name);
        else
            _variables[name] = value;
        return this;
    }

    public string? GetEnvironmentVariable(string name) =>
        _variables.GetValueOrDefault(name);

    public string GetFolderPath(Environment.SpecialFolder folder) => string.Empty;

    public string ExpandEnvironmentVariables(string value) => value;

    public string UserName => "test";

    public bool IsWindows => isWindows ?? OperatingSystem.IsWindows();

    public bool IsLinux => isLinux ?? OperatingSystem.IsLinux();
}

internal sealed class TestJavaProbe : IJavaRuntimeProbe
{
    public List<(string Executable, int MinimumMajor)> Calls { get; } = [];

    public Func<string, int, JavaRuntimeInfo> OnInspect { get; set; } =
        (executable, _) => new JavaRuntimeInfo(
            executable, false, false, null, "Java executable was not found.");

    public Task<JavaRuntimeInfo> InspectAsync(
        string executable,
        int minimumMajor,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Calls.Add((executable, minimumMajor));
        return Task.FromResult(OnInspect(executable, minimumMajor));
    }
}

internal sealed class TestHostJavaProbe : IJavaRuntimeProbe, IJavaHomeProbe
{
    public List<(string Home, int MinimumMajor)> HomeCalls { get; } = [];

    public List<(string Executable, int MinimumMajor)> ExecutableCalls { get; } = [];

    public Func<string, int, JavaRuntimeInfo?> OnInspectHome { get; set; } =
        (_, _) => null;

    public Task<JavaRuntimeInfo> InspectAsync(
        string executable,
        int minimumMajor,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ExecutableCalls.Add((executable, minimumMajor));
        return Task.FromResult(new JavaRuntimeInfo(
            executable, false, false, null, "A host home probe must not inspect executables."));
    }

    public Task<JavaRuntimeInfo?> InspectHomeAsync(
        string home,
        int minimumMajor,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        HomeCalls.Add((home, minimumMajor));
        return Task.FromResult(OnInspectHome(home, minimumMajor));
    }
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

internal sealed class FakeProcessSessions : IProcessSessions
{
    public FakeProcessSession Session { get; } = new();

    public List<ProcessSessionSpec> Starts { get; } = [];

    public Task<IProcessSession> StartAsync(
        ProcessSessionSpec spec,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Starts.Add(spec);
        return Task.FromResult<IProcessSession>(Session);
    }

    public IReadOnlyList<IProcessSession> List() => [Session];

    public IProcessSession? Find(string id) =>
        string.Equals(id, Session.Id, StringComparison.Ordinal) ? Session : null;
}

internal sealed class FakeProcessSession : IProcessSession
{
    public string Id => "proc-fake";

    public int? ProcessId => 4242;

    public bool HasExited { get; private set; }

    public int? ExitCode { get; private set; }

    public string? OutputPath => null;

    public string Output { get; set; } = string.Empty;

    public bool Started { get; set; } = true;

    public bool Successful { get; set; } = true;

    public int ResultExitCode { get; set; }

    public string? Error { get; set; }

    public bool HangUntilCancelled { get; set; }

    public Action? OnWait { get; set; }

    public int WaitCalls { get; private set; }

    public int StopCalls { get; private set; }

    public int DisposeCalls { get; private set; }

    public CancellationToken LastStopToken { get; private set; }

    public TaskCompletionSource WaitStarted { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<ProcessSessionResult> WaitAsync(CancellationToken ct = default)
    {
        WaitCalls++;
        WaitStarted.TrySetResult();
        if (HangUntilCancelled)
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
        OnWait?.Invoke();
        HasExited = true;
        ExitCode = ResultExitCode;
        return new ProcessSessionResult(
            Started,
            Successful,
            ExitCode,
            Error,
            TimeSpan.FromMilliseconds(1));
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        StopCalls++;
        LastStopToken = ct;
        HasExited = true;
        return Task.CompletedTask;
    }

    public Task<string> ReadOutputAsync(
        int maxChars = 64 * 1024,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var output = Output;
        return Task.FromResult(
            output.Length <= maxChars ? output : output[^maxChars..]);
    }

    public ValueTask DisposeAsync()
    {
        DisposeCalls++;
        return ValueTask.CompletedTask;
    }
}
