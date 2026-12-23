using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Eco.HoYo;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Platform;
using Re.Platform.Local;
using Re.Product;
using Re.Testing;

namespace Re.Module.HoYo.Tests;

public sealed class ModulePlatform : IHoYoPlatform
{
    private readonly Dictionary<string, string> _environment = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _registry = new(StringComparer.Ordinal);

    public bool IsWindows { get; set; } = true;

    public string? ProgramFiles { get; set; }

    public string? ProgramFilesX86 { get; set; }

    public string? LocalAppData { get; set; }

    public string? UserProfile { get; set; }

    public bool StartResult { get; set; } = true;

    public string? StartError { get; set; }

    public List<HoYoProcessRequest> Started { get; } = [];

    public ModulePlatform SetEnvironment(string name, string? value)
    {
        if (value is null)
            _environment.Remove(name);
        else
            _environment[name] = value;
        return this;
    }

    public ModulePlatform SetRegistry(string keyPath, string? installLocation)
    {
        _registry[keyPath] = installLocation;
        return this;
    }

    public string? GetEnvironmentVariable(string name) =>
        _environment.TryGetValue(name, out var value) ? value : null;

    public bool MachineRegistryKeyExists(string keyPath) => _registry.ContainsKey(keyPath);

    public string? ReadMachineRegistryString(string keyPath, string valueName) =>
        _registry.TryGetValue(keyPath, out var value) ? value : null;

    public HoYoProcessStart Start(HoYoProcessRequest request)
    {
        Started.Add(request);
        return new HoYoProcessStart(StartResult, StartError);
    }
}

public sealed class FakeLaunchGate : IGameUpdateGate, IGameLaunchGate
{
    public GameUpdateGate Result { get; set; } = new(false, true);

    public LaunchGateDecision? Decision { get; set; }

    public string? LastGameId { get; private set; }

    public string? LastInstanceId { get; private set; }

    public Task<GameUpdateGate> PrepareLaunchAsync(
        string gameId,
        string? instanceId,
        CancellationToken ct = default)
    {
        Record(gameId, instanceId);
        return Task.FromResult(Result);
    }

    async Task<LaunchGateDecision> IGameLaunchGate.PrepareLaunchAsync(
        string gameId,
        string? instanceId,
        CancellationToken ct)
    {
        await Task.CompletedTask;
        Record(gameId, instanceId);
        if (Decision is { } decision)
            return decision;
        return Result.Satisfied
            ? new LaunchGateDecision(true)
            : new LaunchGateDecision(false, Result.BlockingReason, Result.Next);
    }

    private void Record(string gameId, string? instanceId)
    {
        LastGameId = gameId;
        LastInstanceId = instanceId;
    }
}

public sealed class FakeExternalPlaySessions : IExternalPlaySessions
{
    public List<ExternalPlayWatch> Started { get; } = [];

    public Task<PlaySession> BeginAsync(
        ExternalPlayWatch watch,
        CancellationToken ct = default)
    {
        Started.Add(watch);
        var start = watch.Start;
        return Task.FromResult(new PlaySession(
            start.SessionId ?? Guid.NewGuid().ToString("n"),
            start.GameId,
            start.GameName,
            start.InstanceId,
            start.InstanceName,
            start.AccountId,
            start.Version,
            start.Loader,
            start.Source,
            start.Tracking,
            PlaySessionStates.Running,
            start.StartedAt ?? DateTimeOffset.UtcNow,
            null,
            0,
            start.ProcessId,
            start.ProcessStartedAt,
            null,
            null,
            null));
    }

    public Task<bool> StopAsync(string sessionId, CancellationToken ct = default) =>
        Task.FromResult(true);
}

public sealed class HoYoModuleFixture : IAsyncDisposable
{
    private readonly string _root;
    private readonly HoYoModuleTestProfile _profile;

    private HoYoModuleFixture(
        string root,
        HoYoModuleTestProfile profile,
        ProductPaths paths,
        TestHttpHandler http,
        ModulePlatform platform,
        FakeLaunchGate gate,
        FakeExternalPlaySessions plays)
    {
        _root = root;
        _profile = profile;
        Paths = paths;
        Http = http;
        Platform = platform;
        Gate = gate;
        Plays = plays;
    }

    public ProductPaths Paths { get; }

    public TestHttpHandler Http { get; }

    public ModulePlatform Platform { get; }

    public FakeLaunchGate Gate { get; }

    public FakeExternalPlaySessions Plays { get; }

    public ModuleTestHost Host { get; private set; } = null!;

    public string Root => _root;

    public string GameRoot => Path.Combine(_root, _profile.FixtureGameRoot);

    public static async Task<HoYoModuleFixture> StartAsync(
        HoYoModuleTestProfile profile,
        bool install = true)
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            $"re-{profile.ModuleId}-module-tests",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        var paths = new ProductPaths(
            Path.Combine(root, "data"),
            Path.Combine(root, "config"),
            Path.Combine(root, "cache"),
            Path.Combine(root, "run"));
        var http = new TestHttpHandler();
        var platform = new ModulePlatform
        {
            IsWindows = true,
            ProgramFiles = root,
            LocalAppData = Path.Combine(root, "local"),
        };
        var gate = new FakeLaunchGate();
        var plays = new FakeExternalPlaySessions();
        var settingNames = HoYoModuleTestProfile.ManifestSettings;
        var configuration = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [profile.GameDirectoryVariable] = Path.Combine(root, profile.FixtureGameRoot),
            [HoYoComposition.LauncherDirectorySetting] = Path.Combine(root, "HoYoPlay"),
        };

        var services = new ModuleServices();
        services.Provide(paths);
        services.Provide(http.CreateClient());
        services.Provide<IStore>(new InMemoryStore());
        services.Provide<IPlatformEnvironment>(
            new TestPlatformEnvironment().SetVariable("HOME", Path.Combine(root, "home")));
        services.Provide<IHoYoPlatform>(platform);
        services.Provide<IGameUpdateGate>(gate);
        services.Provide<IGameLaunchGate>(gate);
        services.Provide<IExternalPlaySessions>(plays);
        services.Provide(new ModuleOptions(
            true,
            null,
            configuration)
            .WithSettings(settingNames));

        var fixture = new HoYoModuleFixture(
            root, profile, paths, http, platform, gate, plays);
        if (install)
            fixture.WriteInstall();
        fixture.Host = await ModuleTestHost.StartAsync(
            new HoYoModule(),
            new ModuleTestHostOptions
            {
                Services = services,
                MachineReadable = true,
                Settings = settingNames,
            });
        return fixture;
    }

    public string WriteInstall(
        string? root = null,
        string? version = null,
        long executableBytes = 128 * 1024,
        string? appInfo = null)
    {
        var installRoot = root ?? GameRoot;
        var actualVersion = version ?? _profile.DefaultVersion;
        Directory.CreateDirectory(installRoot);
        Directory.CreateDirectory(Path.Combine(installRoot, _profile.DataDirectoryName));
        if (executableBytes >= 0)
        {
            using var stream = File.Create(
                Path.Combine(installRoot, _profile.ExecutableName));
            stream.SetLength(executableBytes);
        }

        File.WriteAllText(
            Path.Combine(installRoot, _profile.ConfigFileName),
            _profile.FixtureConfigTemplate.Replace(
                "{version}", actualVersion, StringComparison.Ordinal));
        if (_profile.AppInfoFileName is not null)
        {
            File.WriteAllText(
                Path.Combine(installRoot, _profile.DataDirectoryName, _profile.AppInfoFileName),
                appInfo ?? _profile.AppInfoContent);
        }
        return installRoot;
    }

    public string WriteLauncher()
    {
        var directory = Path.Combine(_root, "HoYoPlay");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "HYP.exe");
        File.WriteAllText(path, "launcher");
        return path;
    }

    public Task<ModuleRun> RunAsync(params string[] args) => Host.RunAsync(args);

    public async Task<ModuleRun> Ok(params string[] args)
    {
        var run = await Host.RunAsync(args);
        run.Succeeded.Should().BeTrue(
            $"command '{string.Join(' ', args)}' failed: {run.StandardOutput}{run.StandardError}");
        return run;
    }

    public async Task<ModuleRun> Fails(params string[] args)
    {
        var run = await Host.RunAsync(args);
        run.Succeeded.Should().BeFalse(
            $"command '{string.Join(' ', args)}' unexpectedly succeeded: {run.StandardOutput}");
        return run;
    }

    public static JsonElement Data(ModuleRun run)
    {
        using var document = JsonDocument.Parse(run.StandardOutput.Trim());
        return document.RootElement.GetProperty("data").Clone();
    }

    public static JsonElement Payload(ModuleRun run) => Data(run);

    /// <summary>The primary error diagnostic from the envelope.</summary>
    public static JsonElement Error(ModuleRun run)
    {
        using var document = JsonDocument.Parse(run.StandardOutput.Trim());
        return document.RootElement.GetProperty("diagnostics").EnumerateArray()
            .FirstOrDefault(diagnostic =>
                diagnostic.TryGetProperty("severity", out var severity)
                && string.Equals(severity.GetString(), "Error", StringComparison.Ordinal))
            .Clone();
    }

    public static string? ErrorCode(ModuleRun run) =>
        Error(run).GetProperty("code").GetString();

    public static string? ErrorMessage(ModuleRun run) =>
        Error(run).GetProperty("message").GetString();

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover temp directory is not a test failure.
        }
    }
}
