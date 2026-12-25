using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Eco.Drg;
using Re.GameKit;
using Re.Kernel;
using Re.Module.DrgCodec;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Platform;
using Re.Platform.Local;
using Re.Product;
using Re.Steam;

namespace Re.Module.Drg.Tests;

/// <summary>A real module host over a temp launcher root and a fake Steam library. Every command
/// runs through the shipping parser, dispatcher and module registration; only the external world
/// (Steam files, HTTP, process table, external handoff) is substituted.</summary>
internal sealed class DrgModuleFixture : IAsyncDisposable
{
    /// <summary>The fake appmanifest build id every seeded deployment must name.</summary>
    private const string BuildId = "1234567";

    private static readonly string[] SettingNames =
        ["RELIB_STEAM_ROOT", "RL_STEAM_ROOT", "RL_DRG_DIR"];

    private readonly string _root;
    private readonly string? _gameDirectory;

    private DrgModuleFixture(
        string root,
        ProductPaths paths,
        TestHttpHandler http,
        TestProcessQuery processes,
        FakeExternalPlaySessions plays,
        RecordingExternalHandoff handoff,
        string steamRoot,
        string? gameDirectory)
    {
        _root = root;
        Paths = paths;
        Http = http;
        Processes = processes;
        Plays = plays;
        Handoff = handoff;
        SteamRoot = steamRoot;
        _gameDirectory = gameDirectory;
    }

    public ProductPaths Paths { get; }

    public TestHttpHandler Http { get; }

    public TestProcessQuery Processes { get; }

    public FakeExternalPlaySessions Plays { get; }

    public RecordingExternalHandoff Handoff { get; }

    public string SteamRoot { get; }

    public ModuleTestHost Host { get; private set; } = null!;

    public string LayoutRoot => Path.Combine(Paths.Data, "drg");

    public string ProfilesRoot => Path.Combine(LayoutRoot, "profiles");

    public string LibraryRoot => Path.Combine(LayoutRoot, "library");

    public string ProfileFile(string name) => Path.Combine(ProfilesRoot, name, "profile.json");

    /// <summary>The fake Steam install directory, or null when the fixture has no game.</summary>
    public string? GameDirectory => _gameDirectory;

    public string? ModsPak => _gameDirectory is null
        ? null
        : Path.Combine(_gameDirectory, DrgSteam.ModsPak);

    /// <summary>The installed runtime file path in the fake install.</summary>
    public string? RuntimeFile => _gameDirectory is null
        ? null
        : Path.Combine(_gameDirectory, DrgSteam.RuntimeFileDll);

    public static async Task<DrgModuleFixture> StartAsync(
        bool steam = true,
        bool appInstalled = true,
        bool mainPak = true,
        IGameLaunchGate? launchGate = null,
        bool withProvider = true,
        bool secondProvider = false,
        ISelectedFileAccess? selectedFiles = null,
        bool discoverSteam = false)
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-drg-module-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        var paths = new ProductPaths(
            Path.Combine(root, "data"),
            Path.Combine(root, "config"),
            Path.Combine(root, "cache"),
            Path.Combine(root, "run"));
        var steamRoot = discoverSteam ? Path.Combine(root, "data", "Steam")
            : steam ? Path.Combine(root, "steam") : Path.Combine(root, "no-steam");
        var game = steam ? WriteSteam(steamRoot, appInstalled, mainPak) : null;

        var services = new ModuleServices();
        services.Provide(paths);
        services.Provide(new KernelWorkspace(Path.Combine(root, "kernel")));
        var http = new TestHttpHandler();
        services.Provide(http.CreateClient());
        var processes = new TestProcessQuery();
        services.Provide<IProcessQuery>(processes);
        var plays = new FakeExternalPlaySessions();
        services.Provide<IExternalPlaySessions>(plays);
        var handoff = new RecordingExternalHandoff();
        services.Provide<IExternalHandoff>(handoff);
        if (selectedFiles is not null)
            services.Provide<ISelectedFileAccess>(selectedFiles);
        var configuration = new Dictionary<string, string>(StringComparer.Ordinal);
        if (discoverSteam)
            services.Provide<IPlatformEnvironment>(new TestPlatformEnvironment()
                .SetVariable("HOME", root).SetVariable("XDG_DATA_HOME", Path.GetDirectoryName(steamRoot)));
        else
            configuration["RELIB_STEAM_ROOT"] = steamRoot;
        services.Provide(new ModuleOptions(false, null, configuration).WithSettings(SettingNames));
        if (launchGate is not null)
            services.Provide<IGameLaunchGate>(launchGate);

        var modules = new List<ILauncherModule> { new DrgModule(), new DrgCodecModule() };
        if (withProvider)
            modules.Add(new TestIntegrationProviderModule());
        if (secondProvider)
            modules.Add(new TestIntegrationProviderModule(
                "re.test.drg-provider-2", "test-drg-provider-2"));

        var fixture = new DrgModuleFixture(
            root, paths, http, processes, plays, handoff, steamRoot, game);
        fixture.Host = await ModuleTestHost.StartAsync(
            modules,
            new ModuleTestHostOptions
            {
                Services = services,
                MachineReadable = true,
                Settings = SettingNames,
            });
        return fixture;
    }

    public Task<ModuleRun> RunAsync(params string[] args) => Host.RunAsync(args);

    /// <summary>Runs one command line and requires it to succeed.</summary>
    public async Task<ModuleRun> Ok(params string[] args)
    {
        var run = await Host.RunAsync(args);
        run.Succeeded.Should().BeTrue(
            $"command '{string.Join(' ', args)}' failed: {run.StandardOutput}{run.StandardError}");
        return run;
    }

    public string CreatePak(string name = "Test.pak")
    {
        var directory = Path.Combine(_root, "paks");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        using var stream = File.Create(path);
        var writer = new UAssetAPI.PakBuilder()
            .Compression([UAssetAPI.PakCompression.Zlib])
            .Writer(stream, UAssetAPI.PakVersion.V11, "../../../");
        writer.WriteFile("FSD/Content/Test/Test.uasset", [1, 2, 3]);
        writer.WriteFile("FSD/Content/Test/Test.uexp", [4, 5]);
        writer.WriteIndex();
        return path;
    }

    public string CreateInvalidPak(string name = "Broken.pak")
    {
        var directory = Path.Combine(_root, "paks");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, "this is not an unreal pak");
        return path;
    }

    public void WriteStaleIntegrationPak()
    {
        var path = ModsPak ?? throw new InvalidOperationException("The fixture has no game install.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var marker = new DrgIntegrationMarker(
            1,
            "rook",
            DrgIntegrator.IntegrationVersion,
            DrgProfiles.DefaultName,
            new string('0', 64),
            DateTimeOffset.UtcNow,
            []);
        WriteIntegrationPak(path, marker);
    }

    /// <summary>Plants a deployment the launch path accepts as current: the build artifact the
    /// digest names, the same bytes as the installed pak, and the test runtime file. The real asset
    /// patcher needs a full game pak, so tests that are about deployment state use this instead.</summary>
    public void SeedCurrentIntegration()
    {
        var game = _gameDirectory
            ?? throw new InvalidOperationException("The fixture has no game install.");
        var layout = DrgLayout.Create(LayoutRoot, game);
        var profiles = new DrgProfiles(layout);
        var profile = profiles.ActiveName ?? DrgProfiles.DefaultName;
        var document = profiles.Read(profile);
        var enabled = document.Mods.Where(mod => mod.Enabled).ToArray();
        // Match the module's own integrator inputs so the cached artifact digest is the one the
        // shipping deployment asks for.
        var environment = SteamEnvironment.Discover(
            [DrgSteam.AppId], new SteamDiscoveryOptions(Root: SteamRoot));
        var buildId = environment?.FindApp(DrgSteam.AppId)?.BuildId;
        var integrator = new DrgIntegrator(
            layout,
            () => false,
            () => buildId,
            source: new TestIntegrationSource(), codec: TestPakCodec.Instance);
        var digest = integrator.Digest(profile, enabled, TestIntegrationProvider.CreateSnapshot());
        var artifact = layout.BuildFile(profile, digest);
        Directory.CreateDirectory(Path.GetDirectoryName(artifact)!);
        WriteIntegrationPak(
            artifact,
            new DrgIntegrationMarker(
                1,
                "rook",
                DrgIntegrator.IntegrationVersion,
                profile,
                digest,
                DateTimeOffset.UtcNow,
                enabled.Select(mod => new DrgMarkerMod(
                    mod.Name, mod.Sha256, mod.Enabled, mod.PakVersion)).ToArray()));
        var installed = ModsPak!;
        Directory.CreateDirectory(Path.GetDirectoryName(installed)!);
        File.Copy(artifact, installed, overwrite: true);
        var runtime = RuntimeFile!;
        Directory.CreateDirectory(Path.GetDirectoryName(runtime)!);
        File.WriteAllBytes(runtime, TestIntegrationProvider.Runtime);
    }

    private static void WriteIntegrationPak(string path, DrgIntegrationMarker marker)
    {
        using var stream = File.Create(path);
        var writer = new UAssetAPI.PakBuilder()
            .Compression([UAssetAPI.PakCompression.Zlib])
            .Writer(stream, UAssetAPI.PakVersion.V11, "../../../");
        writer.WriteFile(
            DrgLayout.MarkerPath,
            JsonSerializer.SerializeToUtf8Bytes(
                marker, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        writer.WriteIndex();
    }

    public void WriteMalformedActiveProfile(string name = "default")
    {
        var directory = Path.Combine(ProfilesRoot, name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "profile.json"), "{ this is not json");
        File.WriteAllText(Path.Combine(LayoutRoot, "active-profile"), name + "\n");
    }

    /// <summary>The machine envelope's data node, which is the command's typed payload.</summary>
    public static JsonElement Data(ModuleRun run)
    {
        using var document = JsonDocument.Parse(run.StandardOutput.Trim());
        return document.RootElement.GetProperty("data").Clone();
    }

    /// <summary>The typed payload carried by the command result.</summary>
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

    public static string ErrorCode(ModuleRun run) =>
        Error(run).GetProperty("code").GetString()!;

    public static string ErrorMessage(ModuleRun run) =>
        Error(run).GetProperty("message").GetString()!;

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

    private static string? WriteSteam(string root, bool appInstalled, bool mainPak)
    {
        var steamApps = Path.Combine(root, "steamapps");
        Directory.CreateDirectory(Path.Combine(steamApps, "common"));
        var steam = Path.Combine(root, "steam.sh");
        File.WriteAllText(steam, "#!/bin/sh\nexit 0\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                steam,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        if (!appInstalled)
            return null;

        var game = Path.Combine(steamApps, "common", "Deep Rock Galactic");
        Directory.CreateDirectory(Path.Combine(game, "FSD", "Content", "Paks"));
        Directory.CreateDirectory(Path.Combine(game, "FSD", "Binaries", "Win64"));
        if (mainPak)
        {
            var path = Path.Combine(game, DrgSteam.MainPak);
            using var stream = File.Create(path);
            var writer = new UAssetAPI.PakBuilder()
                .Compression([UAssetAPI.PakCompression.Zlib])
                .Writer(stream, UAssetAPI.PakVersion.V11, "../../../");
            writer.WriteFile("FSD/AssetRegistry.bin", MinimalRegistry());
            writer.WriteIndex();
        }
        File.WriteAllText(
            Path.Combine(steamApps, "appmanifest_548430.acf"),
            $$"""
            "AppState"
            {
                "appid" "548430"
                "name" "Deep Rock Galactic"
                "StateFlags" "4"
                "installdir" "Deep Rock Galactic"
                "buildid" "{{BuildId}}"
                "LastUpdated" "1700000000"
            }
            """);
        return game;
    }

    private static byte[] MinimalRegistry()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(new byte[16]);
        writer.Write(8u);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(0ul);
        writer.Write(0x12345679u);
        writer.Write(0u); // nbl names
        writer.Write(0u); // names
        writer.Write(0u); // nbl export paths
        writer.Write(0u); // export paths
        writer.Write(0u); // texts
        writer.Write(0u); // ansi
        writer.Write(0u); // wide
        writer.Write(0u); // ansi bytes
        writer.Write(0u); // wide bytes
        writer.Write(0u); // nbl pairs
        writer.Write(0u); // pairs
        writer.Write(0u); // text bytes
        writer.Write(0x87654321u);
        writer.Write(0u); // assets
        writer.Write(0ul); // dependency size
        writer.Write(0u); // dependency count
        writer.Write(0u); // dependency buffer
        writer.Flush();
        return stream.ToArray();
    }
}


internal sealed class RecordingExternalHandoff : IExternalHandoff
{
    public List<ExternalHandoffRequest> Requests { get; } = [];

    public Func<ExternalHandoffRequest, ExternalHandoffResult> OnHandoff { get; set; } =
        _ => new ExternalHandoffResult(true);

    public Task<ExternalHandoffResult> HandoffAsync(
        ExternalHandoffRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        Requests.Add(request);
        return Task.FromResult(OnHandoff(request));
    }
}

internal sealed class FakeExternalPlaySessions : IExternalPlaySessions
{
    public List<ExternalPlayWatch> Started { get; } = [];

    public bool ThrowOnBegin { get; set; }

    public Task<PlaySession> BeginAsync(
        ExternalPlayWatch watch,
        CancellationToken ct = default)
    {
        if (ThrowOnBegin)
            throw new InvalidOperationException("play stats store unavailable");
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
