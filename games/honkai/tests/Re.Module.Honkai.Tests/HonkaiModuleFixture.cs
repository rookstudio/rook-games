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

namespace Re.Module.Honkai.Tests;

internal sealed class ModulePlatform : IHoYoPlatform
{
    private readonly Dictionary<string, string> _environment =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _registry =
        new(StringComparer.Ordinal);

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

internal sealed class FakeUpdateGate : IGameUpdateGate, IGameLaunchGate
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

internal sealed class FakeExternalPlaySessions : IExternalPlaySessions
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

internal sealed class HonkaiModuleFixture : IAsyncDisposable
{
    private static readonly string[] SettingNames = ["RL_HONKAI_DIR", "RL_HOYOPLAY_DIR"];

    private readonly string _root;

    private HonkaiModuleFixture(
        string root,
        ProductPaths paths,
        TestHttpHandler http,
        ModulePlatform platform,
        FakeUpdateGate gate,
        FakeExternalPlaySessions plays)
    {
        _root = root;
        Paths = paths;
        Http = http;
        Platform = platform;
        Gate = gate;
        Plays = plays;
    }

    public ProductPaths Paths { get; }

    public TestHttpHandler Http { get; }

    public ModulePlatform Platform { get; }

    public FakeUpdateGate Gate { get; }

    public FakeExternalPlaySessions Plays { get; }

    public ModuleTestHost Host { get; private set; } = null!;

    public string Root => _root;

    public string GameRoot => Path.Combine(
        _root, "Honkai Impact 3rd glb", "Games");

    public static async Task<HonkaiModuleFixture> StartAsync(bool install = true)
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-honkai-module-tests", Guid.NewGuid().ToString("n"));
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
        var gate = new FakeUpdateGate();
        var plays = new FakeExternalPlaySessions();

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
            new Dictionary<string, string>(StringComparer.Ordinal))
            .WithSettings(SettingNames));

        var fixture = new HonkaiModuleFixture(root, paths, http, platform, gate, plays);
        if (install)
            fixture.WriteInstall();
        fixture.Host = await ModuleTestHost.StartAsync(
            new HonkaiModule(),
            new ModuleTestHostOptions
            {
                Services = services,
                MachineReadable = true,
                Settings = SettingNames,
            });
        return fixture;
    }

    public string WriteInstall(
        string? root = null,
        string version = "9.0.0",
        long executableBytes = 128 * 1024,
        string appInfo = "miHoYo\nbh3_global")
    {
        var installRoot = root ?? GameRoot;
        Directory.CreateDirectory(installRoot);
        Directory.CreateDirectory(Path.Combine(installRoot, "BH3_Data"));
        if (executableBytes >= 0)
        {
            using var stream = File.Create(Path.Combine(installRoot, "BH3.exe"));
            stream.SetLength(executableBytes);
        }

        File.WriteAllText(
            Path.Combine(installRoot, "config.ini"),
            "[General]\r\n"
            + "game_version = " + version + "\r\n"
            + "channel = 1\r\n");
        File.WriteAllText(
            Path.Combine(installRoot, "BH3_Data", "app.info"), appInfo);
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

    public static JsonElement Payload(ModuleRun run)
    {
        var data = Data(run);
        return data.TryGetProperty("payload", out var payload) ? payload.Clone() : data.Clone();
    }

    public static string? PayloadType(ModuleRun run)
    {
        var data = Data(run);
        return data.TryGetProperty("payloadType", out var type) ? type.GetString() : null;
    }

    public static string? ErrorCode(ModuleRun run) =>
        Data(run).GetProperty("error").GetProperty("code").GetString();

    public static string? ErrorMessage(ModuleRun run) =>
        Data(run).GetProperty("error").GetProperty("message").GetString();

    public static string? ErrorNext(ModuleRun run) =>
        Data(run).GetProperty("error").TryGetProperty("next", out var next)
            ? next.GetString()
            : null;

    public static string Field(ModuleRun run, string label) =>
        Data(run).GetProperty("fields").EnumerateArray()
            .Single(field => field.GetProperty("label").GetString() == label)
            .GetProperty("value")
            .GetString()!;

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
