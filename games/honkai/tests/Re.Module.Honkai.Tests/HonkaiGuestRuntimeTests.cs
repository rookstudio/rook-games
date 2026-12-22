using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Re.Contracts.Commands;
using Re.Eco.HoYo;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Platform;
using Re.Product;
using Re.Sandbox.Guest;

namespace Re.Module.Honkai.Tests;

/// <summary>The built Honkai Impact 3rd module must register and serve its commands through the real
/// guest runtime boundary. Only the host transport is faked: process-session starts, external
/// handoffs, the launch gate and external play sessions stay behind host-owned seams, and the
/// module never starts a process or resolves a special folder itself.</summary>
public sealed class HonkaiGuestRuntimeTests
{
    private static readonly string[] Routes =
    [
        "re.product/honkai.status",
        "re.product/honkai.setup",
        "re.product/honkai.play",
        "re.product/honkai.update.open",
    ];

    [Fact]
    public async Task GuestRuntime_RegistersModuleGrantsAndCommands()
    {
        using var temp = new TempRoot();
        var directory = ModuleDirectory();
        var grantsPath = Path.Combine(directory, "sandbox.grants.json");
        File.Exists(grantsPath).Should().BeTrue("the module output must copy sandbox.grants.json");
        ModuleSandboxGrants.TryParse(File.ReadAllText(grantsPath), out var grants, out var error)
            .Should().BeTrue(error);
        var parsed = grants!;
        parsed.State.Should().ContainSingle().Which.Name.Should().Be("state");
        parsed.Cache.Should().ContainSingle().Which.Name.Should().Be("cache");
        parsed.Roots.Select(root => root.Name).Should().Contain(
            ["honkai-dir", "hoyoplay-dir", "local-app-data", "program-files",
             "program-files-x86", "user-profile"]);
        var launchable = parsed.Launchables.Should().ContainSingle().Subject;
        launchable.Name.Should().Be(HoYoExternalLaunchables.SteamUri);
        launchable.Target.Should().Be("external-uri");
        launchable.Schemes.Should().Equal("steam");
        parsed.Origins.Should().Contain(origin =>
            origin.Host == "sg-hyp-api.hoyoverse.com"
            && origin.PathPrefix == "/hyp/hyp-connect/api");

        using (var manifest = JsonDocument.Parse(
                   File.ReadAllText(Path.Combine(directory, "module.json"))))
        {
            var settings = manifest.RootElement.GetProperty("settings").EnumerateArray()
                .Select(setting => setting.GetString()!)
                .ToHashSet(StringComparer.Ordinal);
            settings.Should().Contain(["RL_HONKAI_DIR", "RL_HOYOPLAY_DIR"]);
            var capabilities = manifest.RootElement.GetProperty("capabilities").EnumerateArray()
                .Select(item => item.GetString()!)
                .ToHashSet(StringComparer.Ordinal);
            capabilities.Should().Contain(["honkai:install", "honkai:update", "honkai:verify", "honkai:play", "honkai:launcher"]);
        }

        var transport = new FakeGuestHostTransport(temp);
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp, isWindows: true).ToJson(), transport);

        runtime.ModuleId.Should().Be("honkai");
        runtime.Groups.Should().Contain(group => group.Name == "honkai" && group.Rank == 32);
        var snapshot = runtime.GetRegistrationSnapshot();
        snapshot.UnsupportedContributions.Should().BeEmpty();
        var game = snapshot.Games.Should().ContainSingle(item => item.Id == "eco:honkai").Subject;
        game.DisplayName.Should().Be("Honkai Impact 3rd");
        game.OwnerPluginId.Should().Be("re.product.honkai");
        game.Capabilities.Should().Contain(
            GuestCapabilityNames.Update,
            GuestCapabilityNames.Verify,
            GuestCapabilityNames.Diagnostics,
            GuestCapabilityNames.Capture,
            GuestCapabilityNames.ExternalStore);
        game.ExternalStores.Should().Equal("hoyoplay", "steam");
        game.RequiresCurrentVersion.Should().BeTrue();

        var plugin = snapshot.Plugins.Should().ContainSingle(item =>
            item.Id == "re.product.honkai").Subject;
        plugin.State.Should().Be(Re.Abi.PluginState.Active);
        plugin.Commands.Select(command => command.Id.Value).Should().BeEquivalentTo(Routes);
        var play = plugin.Commands.Should().ContainSingle(command =>
            command.Id.Value == "re.product/honkai.play").Subject;
        play.Params.Should().ContainSingle(parameter => parameter.Name == "allow-launch")
            .Which.Effect.Should().HaveFlag(ParamEffect.Process);
        play.Params.Should().ContainSingle(parameter => parameter.Name == "direct")
            .Which.Effect.Should().HaveFlag(ParamEffect.Process);
        var open = plugin.Commands.Should().ContainSingle(command =>
            command.Id.Value == "re.product/honkai.update.open").Subject;
        open.Params.Should().ContainSingle(parameter => parameter.Name == "allow-launch")
            .Which.Effect.Should().HaveFlag(ParamEffect.Process);
    }

    [Fact]
    public async Task GuestRuntime_StatusSetupAndLaunchUseHostOwnedSeams()
    {
        using var temp = new TempRoot();
        SeedInstall(temp.DefaultGameRoot, version: "9.0.0");
        SeedInstall(temp.GameRoot, version: "9.1.0");
        var launcher = SeedLauncher(temp.LauncherRoot);
        var transport = new FakeGuestHostTransport(temp);
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp, isWindows: true).ToJson(), transport);

        var status = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/honkai.status","input":{}}"""));
        status.GetProperty("succeeded").GetBoolean().Should().BeTrue(status.GetRawText());
        var statusPayload = status.GetProperty("payload");
        statusPayload.GetProperty("installation").GetString().Should().Be(temp.DefaultGameRoot);
        statusPayload.GetProperty("source").GetString().Should().Be("default");
        statusPayload.GetProperty("version").GetString().Should().Be("9.0.0");
        statusPayload.GetProperty("branch").GetString().Should().Be("5TIVvvcwtM");
        statusPayload.GetProperty("userData").GetString().Should().Be(
            Path.Combine(temp.LocalAppData, "Low", "miHoYo", "Honkai Impact 3rd"));

        var setup = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/honkai.setup",
                values = new Dictionary<string, object?> { ["game-dir"] = temp.GameRoot },
            }, Json)));
        setup.GetProperty("succeeded").GetBoolean().Should().BeTrue(setup.GetRawText());
        setup.GetProperty("payload").GetProperty("gameDirectory").GetString()
            .Should().Be(temp.GameRoot);
        setup.GetProperty("payload").GetProperty("version").GetString().Should().Be("9.1.0");

        var explicitStatus = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/honkai.status","input":{}}"""));
        explicitStatus.GetProperty("payload").GetProperty("installation").GetString()
            .Should().Be(temp.GameRoot);
        explicitStatus.GetProperty("payload").GetProperty("source").GetString()
            .Should().Be("explicit");

        var preview = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/honkai.play","values":{"allow-launch":false}}"""));
        preview.GetProperty("succeeded").GetBoolean().Should().BeTrue(preview.GetRawText());
        preview.GetProperty("payload").GetProperty("action").GetString().Should().Be("preview");
        preview.GetProperty("payload").GetProperty("started").GetBoolean().Should().BeFalse();
        transport.Calls.Should().NotContain(call => call.Operation == "process-session.start");
        transport.Calls.Should().NotContain(call => call.Operation == "external.handoff");

        var launcherLaunch = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/honkai.play","values":{"allow-launch":true}}"""));
        launcherLaunch.GetProperty("succeeded").GetBoolean()
            .Should().BeTrue(launcherLaunch.GetRawText());
        launcherLaunch.GetProperty("payload").GetProperty("action").GetString()
            .Should().Be("external-handoff");
        launcherLaunch.GetProperty("payload").GetProperty("started").GetBoolean()
            .Should().BeTrue();
        var launcherSpec = transport.Decode<ProcessSessionSpec>("process-session.start")
            .Should().ContainSingle().Subject;
        launcherSpec.Executable.Should().Be(launcher);
        launcherSpec.WorkingDirectory.Should().Be(temp.LauncherRoot);

        var direct = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/honkai.play","values":{"allow-launch":true,"direct":true}}"""));
        direct.GetProperty("succeeded").GetBoolean().Should().BeTrue(direct.GetRawText());
        var specs = transport.Decode<ProcessSessionSpec>("process-session.start");
        specs.Should().HaveCount(2);
        specs.Last().Executable.Should().Be(Path.Combine(temp.GameRoot, "BH3.exe"));
        specs.Last().WorkingDirectory.Should().Be(temp.GameRoot);

        var openPreview = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/honkai.update.open","values":{"allow-launch":false}}"""));
        openPreview.GetProperty("payload").GetProperty("action").GetString().Should().Be("preview");
        openPreview.GetProperty("payload").GetProperty("started").GetBoolean().Should().BeFalse();
        transport.Decode<ProcessSessionSpec>("process-session.start").Should().HaveCount(2);

        var open = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/honkai.update.open","values":{"allow-launch":true}}"""));
        open.GetProperty("succeeded").GetBoolean().Should().BeTrue(open.GetRawText());
        open.GetProperty("payload").GetProperty("action").GetString()
            .Should().Be("external-handoff");
        open.GetProperty("payload").GetProperty("started").GetBoolean().Should().BeTrue();
        var openSpecs = transport.Decode<ProcessSessionSpec>("process-session.start");
        openSpecs.Should().HaveCount(3);
        openSpecs.Last().Executable.Should().Be(launcher);
        transport.Calls.Should().NotContain(call => call.Operation == "external.handoff");
        transport.Calls.Count(call => call.Operation == "gate.launch").Should().Be(2);
        transport.Calls.Count(call => call.Operation == "external-play.begin").Should().Be(2);
    }

    [Fact]
    public async Task GuestRuntime_LinuxGuestRefusesWindowsClientsWithoutStartingAnything()
    {
        using var temp = new TempRoot();
        SeedInstall(temp.GameRoot, version: "9.1.0");
        var launcher = SeedLauncher(temp.LauncherRoot);
        var transport = new FakeGuestHostTransport(temp);
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp, isWindows: false).ToJson(), transport);

        SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/honkai.setup",
                values = new Dictionary<string, object?> { ["game-dir"] = temp.GameRoot },
            }, Json))).GetProperty("succeeded").GetBoolean().Should().BeTrue();

        var direct = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/honkai.play","values":{"allow-launch":true,"direct":true}}"""));
        direct.GetProperty("succeeded").GetBoolean().Should().BeFalse();
        direct.GetProperty("error").GetProperty("code").GetString()
            .Should().Be("honkai.platform-unsupported");
        direct.GetProperty("payload").GetProperty("action").GetString().Should().Be("refused");

        var launcherPlay = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/honkai.play","values":{"allow-launch":true}}"""));
        launcherPlay.GetProperty("succeeded").GetBoolean().Should().BeFalse();
        launcherPlay.GetProperty("error").GetProperty("code").GetString()
            .Should().Be("honkai.platform-unsupported");

        var open = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/honkai.update.open","values":{"allow-launch":true}}"""));
        open.GetProperty("succeeded").GetBoolean().Should().BeFalse();
        open.GetProperty("error").GetProperty("code").GetString()
            .Should().Be("honkai.platform-unsupported");
        File.Exists(launcher).Should().BeTrue();

        transport.Calls.Should().NotContain(call => call.Operation == "process-session.start");
        transport.Calls.Should().NotContain(call => call.Operation == "external.handoff");
    }

    [Fact]
    public async Task GuestRuntime_SteamHandoffFailsClosedWithoutWindowsRegistryDiscovery()
    {
        using var temp = new TempRoot();
        var transport = new FakeGuestHostTransport(temp);
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp, isWindows: true).ToJson(), transport);

        var status = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/honkai.status","input":{}}"""));
        status.GetProperty("payload").GetProperty("installation").ValueKind
            .Should().Be(JsonValueKind.Null);
        status.GetProperty("payload").GetProperty("steamInstall").GetBoolean().Should().BeFalse();

        var play = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/honkai.play","values":{"allow-launch":true}}"""));
        play.GetProperty("succeeded").GetBoolean().Should().BeFalse();
        play.GetProperty("error").GetProperty("code").GetString().Should().Be("honkai.not-installed");
        transport.Calls.Should().NotContain(call => call.Operation == "external.handoff");
        transport.Calls.Should().NotContain(call => call.Operation == "process-session.start");
    }

    private static void SeedInstall(string root, string version)
    {
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "BH3_Data"));
        using (var stream = File.Create(Path.Combine(root, "BH3.exe")))
            stream.SetLength(128 * 1024);
        File.WriteAllText(
            Path.Combine(root, "config.ini"),
            "[General]\r\n"
            + "game_version = " + version + "\r\n"
            + "channel = 1\r\n"
            + "sub_channel = 0\r\n"
            + "cps = hyp_hoyoverse\r\n");
        File.WriteAllText(
            Path.Combine(root, "BH3_Data", "app.info"), "miHoYo\nbh3_global");
    }

    private static string SeedLauncher(string root)
    {
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "HYP.exe");
        File.WriteAllText(path, "launcher");
        return path;
    }

    private static string ModuleDirectory() =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));

    private static GuestBootstrapConfig Config(TempRoot temp, bool isWindows)
    {
        var moduleDir = ModuleDirectory();
        return new GuestBootstrapConfig
        {
            ModuleId = "honkai",
            ModulePath = moduleDir,
            Assembly = "Re.Module.Honkai.dll",
            Entry = "Re.Module.Honkai.HonkaiModule",
            StateRoot = temp.State,
            CacheRoot = temp.Cache,
            ModuleOptions = new GuestModuleOptionsSnapshot
            {
                MachineReadable = true,
                PromptBridge = false,
                IsDaemon = false,
                Configuration = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["RL_HONKAI_DIR"] = temp.GameRoot,
                    ["RL_HOYOPLAY_DIR"] = temp.LauncherRoot,
                },
                DeclaredSettings = ["RL_HONKAI_DIR", "RL_HOYOPLAY_DIR"],
            },
            Platform = new GuestPlatformSnapshot
            {
                IsWindows = isWindows,
                IsLinux = !isWindows,
                SpecialFolders = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [nameof(Environment.SpecialFolder.ProgramFiles)] = temp.ProgramFiles,
                    [nameof(Environment.SpecialFolder.ProgramFilesX86)] = temp.ProgramFilesX86,
                    [nameof(Environment.SpecialFolder.LocalApplicationData)] = temp.LocalAppData,
                    [nameof(Environment.SpecialFolder.UserProfile)] = temp.Home,
                },
                EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal),
                UserName = "honkai-tester",
            },
            Paths = new GuestPathsSnapshot
            {
                Home = temp.Home,
                DataHome = Path.Combine(temp.Root, "user-data"),
                ConfigHome = Path.Combine(temp.Root, "config-home"),
                CacheHome = Path.Combine(temp.Root, "cache-home"),
            },
            HostInfo = new GuestHostInfoSnapshot
            {
                Executable = "rl",
                BaseDirectory = moduleDir,
                ProductData = temp.ProductData,
                ActiveRoot = null,
                DaemonSocket = Path.Combine(temp.Root, "run", "rook.sock"),
                IsDaemon = false,
            },
            ProductPaths = new GuestProductPathsSnapshot
            {
                Data = temp.StateParent,
                Config = temp.ProductConfig,
                Cache = temp.CacheParent,
                RuntimeRoot = temp.ProductRun,
            },
            AvailableServices =
            [
                "process-sessions",
                "external-handoff",
                "external-play-sessions",
                "game-launch-gate",
            ],
            Origin = new GuestOriginSnapshot
            {
                ManifestVersion = "0.1.0-pre",
                SchemaVersion = 5,
                GenerationId = "honkai-guest-test",
                Verification = "Signed",
            },
        };
    }

    private static JsonElement SuccessValue(string json)
    {
        var reply = GuestHostReplyCodec.Parse(json);
        reply.Ok.Should().BeTrue(reply.ErrorMessage);
        reply.Value.Should().NotBeNull();
        return reply.Value!.Value;
    }

    private static string Reply(object? value) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(
            true,
            value is null
                ? null
                : JsonSerializer.SerializeToElement(value, value.GetType(), JsonOptions)));

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly JsonSerializerOptions JsonOptions = Json;

    private sealed record HostCall(string Operation, string? ResourceId, string Arguments);

    private sealed class FakeGuestHostTransport : IGuestHostTransport
    {
        private readonly object _gate = new();
        private readonly List<HostCall> _calls = [];
        private readonly Dictionary<string, Func<string, string>> _handlers =
            new(StringComparer.Ordinal);

        public FakeGuestHostTransport(TempRoot temp)
        {
            On("gate.launch", _ => Reply(new LaunchGateDecision(true)));
            On("process-session.start", _ => Reply(new
            {
                id = "session-1",
                processId = 777,
                hasExited = false,
                exitCode = (int?)null,
            }));
            On("external.handoff", _ => Reply(new ExternalHandoffResult(true, ProcessId: 777)));
            On("external-play.begin", _ => Reply(new PlaySession(
                "session-1",
                "eco:honkai",
                "Honkai Impact 3rd",
                "install",
                "install",
                null,
                null,
                null,
                PlaySessionSources.External,
                PlayTrackingModes.External,
                PlaySessionStates.Running,
                DateTimeOffset.UnixEpoch,
                null,
                0,
                null,
                null,
                null,
                null,
                null)));
        }

        public IReadOnlyList<HostCall> Calls
        {
            get
            {
                lock (_gate)
                    return [.. _calls];
            }
        }

        public FakeGuestHostTransport On(string operation, Func<string, string> handler)
        {
            lock (_gate)
                _handlers[operation] = handler;
            return this;
        }

        public IReadOnlyList<T> Decode<T>(string operation)
        {
            var results = new List<T>();
            foreach (var call in Calls.Where(call => call.Operation == operation))
            {
                var value = JsonSerializer.Deserialize<T>(call.Arguments, Json);
                if (value is not null)
                    results.Add(value);
            }
            return results;
        }

        public ValueTask<string> CallAsync(
            string operation,
            string? resourceId,
            string arguments,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Func<string, string>? handler;
            lock (_gate)
            {
                _calls.Add(new HostCall(operation, resourceId, arguments));
                _handlers.TryGetValue(operation, out handler);
            }
            if (handler is null)
                throw new InvalidOperationException($"Unexpected host call '{operation}'.");
            return ValueTask.FromResult(handler(arguments));
        }
    }

    private sealed class TempRoot : IDisposable
    {
        public TempRoot()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "re-honkai-guest-runtime-tests",
                Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(Root);
            StateParent = Path.Combine(Root, "product-data", "module-state");
            State = Path.Combine(StateParent, "honkai");
            CacheParent = Path.Combine(Root, "product-cache", "module-cache");
            Cache = Path.Combine(CacheParent, "honkai");
            Home = Path.Combine(Root, "home");
            ProgramFiles = Path.Combine(Root, "program-files");
            ProgramFilesX86 = Path.Combine(Root, "program-files-x86");
            LocalAppData = Path.Combine(Root, "local-app-data");
            LauncherRoot = Path.Combine(Root, "hoyoplay");
            GameRoot = Path.Combine(Root, "games", "Honkai Impact 3rd game");
            DefaultGameRoot = Path.Combine(
                ProgramFiles, "HoYoPlay", "games", "Honkai Impact 3rd game");
            ProductData = Path.Combine(Root, "product-data");
            ProductConfig = Path.Combine(Root, "product-config");
            ProductCache = Path.Combine(Root, "product-cache");
            ProductRun = Path.Combine(Root, "product-run");
            foreach (var directory in new[]
                     {
                         State, Cache, Home, ProgramFiles, ProgramFilesX86, LocalAppData,
                         LauncherRoot, ProductData, ProductConfig, ProductCache, ProductRun,
                     })
            {
                Directory.CreateDirectory(directory);
            }
        }

        public string Root { get; }
        public string StateParent { get; }
        public string State { get; }
        public string CacheParent { get; }
        public string Cache { get; }
        public string Home { get; }
        public string ProgramFiles { get; }
        public string ProgramFilesX86 { get; }
        public string LocalAppData { get; }
        public string LauncherRoot { get; }
        public string GameRoot { get; }
        public string DefaultGameRoot { get; }
        public string ProductData { get; }
        public string ProductConfig { get; }
        public string ProductCache { get; }
        public string ProductRun { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
