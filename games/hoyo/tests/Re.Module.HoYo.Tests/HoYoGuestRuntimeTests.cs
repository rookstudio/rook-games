using System.Text.Json;
using FluentAssertions;
using Re.Contracts.Commands;
using Re.Eco.HoYo;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Platform;
using Re.Product;
using Re.Sandbox.Guest;

namespace Re.Module.HoYo.Tests;

/// <summary>Shared guest-runtime boundary tests for one HoYo game module.</summary>
public abstract class HoYoGuestRuntimeTests
{
    private const string GuestConfigTemplate =
        "[General]\r\n"
        + "game_version = {version}\r\n"
        + "channel = 1\r\n"
        + "sub_channel = 0\r\n"
        + "cps = hyp_hoyoverse\r\n";

    protected abstract HoYoModuleTestProfile Profile { get; }

    private string[] Routes =>
    [
        $"re.product/{Profile.ModuleId}.status",
        $"re.product/{Profile.ModuleId}.setup",
        $"re.product/{Profile.ModuleId}.play",
        $"re.product/{Profile.ModuleId}.update.open",
    ];

    private string[] ExpectedExternalStores =>
        Profile.HasSteam ? ["hoyoplay", "steam"] : ["hoyoplay"];

    [Fact]
    public async Task GuestRuntime_RegistersModuleGrantsAndCommands()
    {
        using var temp = new TempRoot(Profile);
        var directory = ModuleDirectory();
        var grantsPath = Path.Combine(directory, "sandbox.grants.json");
        File.Exists(grantsPath).Should().BeTrue("the module output must copy sandbox.grants.json");
        ModuleSandboxGrants.TryParse(File.ReadAllText(grantsPath), out var grants, out var error)
            .Should().BeTrue(error);
        var parsed = grants!;
        parsed.State.Should().ContainSingle().Which.Name.Should().Be("state");
        parsed.Cache.Should().ContainSingle().Which.Name.Should().Be("cache");
        parsed.Roots.Select(root => root.Name).Should().BeEquivalentTo(
        [
            "genshin-dir", "honkai-dir", "hsr-dir", "zzz-dir",
            "hoyoplay-dir", "local-app-data", "program-files",
            "program-files-x86", "user-profile",
        ]);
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
            settings.Should().BeEquivalentTo(HoYoModuleTestProfile.ManifestSettings);
            settings.Should().Contain(Profile.GameDirectoryVariable);
            var capabilities = manifest.RootElement.GetProperty("capabilities").EnumerateArray()
                .Select(item => item.GetString()!)
                .ToHashSet(StringComparer.Ordinal);
            capabilities.Should().HaveCount(HoYoModuleTestProfile.AllRoots.Length * 5);
            capabilities.Should().Contain(
            [
                $"{Profile.ModuleId}:install", $"{Profile.ModuleId}:update",
                $"{Profile.ModuleId}:verify", $"{Profile.ModuleId}:play",
                $"{Profile.ModuleId}:launcher",
            ]);
            foreach (var root in HoYoModuleTestProfile.AllRoots)
            {
                capabilities.Should().Contain(
                [
                    $"{root}:install", $"{root}:update", $"{root}:verify",
                    $"{root}:play", $"{root}:launcher",
                ]);
            }
        }

        var transport = new FakeGuestHostTransport(Profile);
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp, isWindows: true).ToJson(), transport);

        runtime.ModuleId.Should().Be(Profile.ModulePackageId);
        runtime.Groups.Select(group => group.Name)
            .Should().BeEquivalentTo(HoYoModuleTestProfile.AllRoots);
        runtime.Groups.Should().Contain(
            group => group.Name == Profile.ModuleId && group.Rank == Profile.GroupRank);
        var snapshot = runtime.GetRegistrationSnapshot();
        snapshot.UnsupportedContributions.Should().BeEmpty();
        snapshot.Games.Should().HaveCount(HoYoModuleTestProfile.AllEcosystems.Length);
        snapshot.Games.Select(item => item.Id)
            .Should().BeEquivalentTo(HoYoModuleTestProfile.AllEcosystems);
        var game = snapshot.Games.Should().ContainSingle(item =>
            item.Id == Profile.EcosystemId).Subject;
        game.DisplayName.Should().Be(Profile.DisplayName);
        game.OwnerPluginId.Should().Be($"re.product.{Profile.ModuleId}");
        game.Capabilities.Should().Contain(
            GuestCapabilityNames.Update,
            GuestCapabilityNames.Verify,
            GuestCapabilityNames.Diagnostics,
            GuestCapabilityNames.Capture,
            GuestCapabilityNames.ExternalStore);
        game.ExternalStores.Should().Equal(ExpectedExternalStores);
        game.RequiresCurrentVersion.Should().BeTrue();

        snapshot.Plugins.Should().HaveCount(HoYoModuleTestProfile.AllRoots.Length);
        snapshot.Plugins.Select(item => item.Id).Should().BeEquivalentTo(
            HoYoModuleTestProfile.AllRoots.Select(root => $"re.product.{root}"));
        var plugin = snapshot.Plugins.Should().ContainSingle(item =>
            item.Id == $"re.product.{Profile.ModuleId}").Subject;
        plugin.State.Should().Be(Re.Abi.PluginState.Active);
        plugin.Commands.Select(command => command.Id.Value).Should().BeEquivalentTo(Routes);
        var play = plugin.Commands.Should().ContainSingle(command =>
            command.Id.Value == Route("play")).Subject;
        play.Params.Should().ContainSingle(parameter => parameter.Name == "allow-launch")
            .Which.Effect.Should().HaveFlag(ParamEffect.Process);
        play.Params.Should().ContainSingle(parameter => parameter.Name == "direct")
            .Which.Effect.Should().HaveFlag(ParamEffect.Process);
        var open = plugin.Commands.Should().ContainSingle(command =>
            command.Id.Value == Route("update.open")).Subject;
        open.Params.Should().ContainSingle(parameter => parameter.Name == "allow-launch")
            .Which.Effect.Should().HaveFlag(ParamEffect.Process);
    }

    [Fact]
    public async Task GuestRuntime_StatusSetupAndLaunchUseHostOwnedSeams()
    {
        using var temp = new TempRoot(Profile);
        SeedInstall(temp.DefaultGameRoot, Profile.DefaultVersion);
        SeedInstall(temp.GameRoot, Profile.GuestAlternateVersion);
        var launcher = SeedLauncher(temp.LauncherRoot);
        var transport = new FakeGuestHostTransport(Profile);
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp, isWindows: true).ToJson(), transport);

        var status = SuccessValue(
            await runtime.InvokeCommandJsonAsync(InputCommand(Route("status"))));
        status.GetProperty("succeeded").GetBoolean().Should().BeTrue(status.GetRawText());
        var statusPayload = status.GetProperty("payload");
        statusPayload.GetProperty("installation").GetString().Should().Be(temp.DefaultGameRoot);
        statusPayload.GetProperty("source").GetString().Should().Be("default");
        statusPayload.GetProperty("version").GetString().Should().Be(Profile.DefaultVersion);
        statusPayload.GetProperty("branch").GetString().Should().Be(Profile.BranchGameId);
        if (Profile.UserDataSegments is { Length: > 0 } userDataSegments)
        {
            statusPayload.GetProperty("userData").GetString().Should().Be(
                Path.Combine([temp.LocalAppData, .. userDataSegments]));
        }
        else
        {
            statusPayload.GetProperty("userData").ValueKind.Should().Be(JsonValueKind.Null);
        }

        var setup = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = Route("setup"),
                values = new Dictionary<string, object?> { ["game-dir"] = temp.GameRoot },
            }, GuestTestJson.Options)));
        setup.GetProperty("succeeded").GetBoolean().Should().BeTrue(setup.GetRawText());
        setup.GetProperty("payload").GetProperty("gameDirectory").GetString()
            .Should().Be(temp.GameRoot);
        setup.GetProperty("payload").GetProperty("version").GetString()
            .Should().Be(Profile.GuestAlternateVersion);

        var explicitStatus = SuccessValue(
            await runtime.InvokeCommandJsonAsync(InputCommand(Route("status"))));
        explicitStatus.GetProperty("payload").GetProperty("installation").GetString()
            .Should().Be(temp.GameRoot);
        explicitStatus.GetProperty("payload").GetProperty("source").GetString()
            .Should().Be("explicit");

        var preview = SuccessValue(await runtime.InvokeCommandJsonAsync(
            ValuesCommand(Route("play"), """{"allow-launch":false}""")));
        preview.GetProperty("succeeded").GetBoolean().Should().BeTrue(preview.GetRawText());
        preview.GetProperty("payload").GetProperty("action").GetString().Should().Be("preview");
        preview.GetProperty("payload").GetProperty("started").GetBoolean().Should().BeFalse();
        transport.Calls.Should().NotContain(call => call.Operation == "process-session.start");
        transport.Calls.Should().NotContain(call => call.Operation == "external.handoff");

        var launcherLaunch = SuccessValue(await runtime.InvokeCommandJsonAsync(
            ValuesCommand(Route("play"), """{"allow-launch":true}""")));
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
            ValuesCommand(Route("play"), """{"allow-launch":true,"direct":true}""")));
        direct.GetProperty("succeeded").GetBoolean().Should().BeTrue(direct.GetRawText());
        var specs = transport.Decode<ProcessSessionSpec>("process-session.start");
        specs.Should().HaveCount(2);
        specs.Last().Executable.Should().Be(
            Path.Combine(temp.GameRoot, Profile.ExecutableName));
        specs.Last().WorkingDirectory.Should().Be(temp.GameRoot);

        var openPreview = SuccessValue(await runtime.InvokeCommandJsonAsync(
            ValuesCommand(Route("update.open"), """{"allow-launch":false}""")));
        openPreview.GetProperty("payload").GetProperty("action").GetString().Should().Be("preview");
        openPreview.GetProperty("payload").GetProperty("started").GetBoolean().Should().BeFalse();
        transport.Decode<ProcessSessionSpec>("process-session.start").Should().HaveCount(2);

        var open = SuccessValue(await runtime.InvokeCommandJsonAsync(
            ValuesCommand(Route("update.open"), """{"allow-launch":true}""")));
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
        using var temp = new TempRoot(Profile);
        SeedInstall(temp.GameRoot, Profile.GuestAlternateVersion);
        var launcher = SeedLauncher(temp.LauncherRoot);
        var transport = new FakeGuestHostTransport(Profile);
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp, isWindows: false).ToJson(), transport);

        SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = Route("setup"),
                values = new Dictionary<string, object?> { ["game-dir"] = temp.GameRoot },
            }, GuestTestJson.Options))).GetProperty("succeeded").GetBoolean().Should().BeTrue();

        var direct = SuccessValue(await runtime.InvokeCommandJsonAsync(
            ValuesCommand(Route("play"), """{"allow-launch":true,"direct":true}""")));
        direct.GetProperty("succeeded").GetBoolean().Should().BeFalse();
        direct.GetProperty("error").GetProperty("code").GetString()
            .Should().Be($"{Profile.ModuleId}.platform-unsupported");
        direct.GetProperty("payload").GetProperty("action").GetString().Should().Be("refused");

        var launcherPlay = SuccessValue(await runtime.InvokeCommandJsonAsync(
            ValuesCommand(Route("play"), """{"allow-launch":true}""")));
        launcherPlay.GetProperty("succeeded").GetBoolean().Should().BeFalse();
        launcherPlay.GetProperty("error").GetProperty("code").GetString()
            .Should().Be($"{Profile.ModuleId}.platform-unsupported");

        var open = SuccessValue(await runtime.InvokeCommandJsonAsync(
            ValuesCommand(Route("update.open"), """{"allow-launch":true}""")));
        open.GetProperty("succeeded").GetBoolean().Should().BeFalse();
        open.GetProperty("error").GetProperty("code").GetString()
            .Should().Be($"{Profile.ModuleId}.platform-unsupported");
        File.Exists(launcher).Should().BeTrue();

        transport.Calls.Should().NotContain(call => call.Operation == "process-session.start");
        transport.Calls.Should().NotContain(call => call.Operation == "external.handoff");
    }

    protected string Route(string command) => $"re.product/{Profile.ModuleId}.{command}";

    protected static string InputCommand(string route) =>
        "{\"commandId\":\"" + route + "\",\"input\":{}}";

    protected static string ValuesCommand(string route, string values) =>
        "{\"commandId\":\"" + route + "\",\"values\":" + values + "}";

    protected void SeedInstall(string root, string version)
    {
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, Profile.DataDirectoryName));
        using (var stream = File.Create(Path.Combine(root, Profile.ExecutableName)))
            stream.SetLength(128 * 1024);
        File.WriteAllText(
            Path.Combine(root, Profile.ConfigFileName),
            GuestConfigTemplate.Replace("{version}", version, StringComparison.Ordinal));
        if (Profile.AppInfoFileName is not null)
        {
            File.WriteAllText(
                Path.Combine(root, Profile.DataDirectoryName, Profile.AppInfoFileName),
                Profile.AppInfoContent);
        }
    }

    protected static string SeedLauncher(string root)
    {
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "HYP.exe");
        File.WriteAllText(path, "launcher");
        return path;
    }

    protected static string ModuleDirectory() =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));

    protected GuestBootstrapConfig Config(TempRoot temp, bool isWindows)
    {
        var moduleDir = ModuleDirectory();
        return new GuestBootstrapConfig
        {
            ModuleId = Profile.ModulePackageId,
            ModulePath = moduleDir,
            Assembly = "Re.Module.HoYo.dll",
            Entry = "Re.Module.HoYo.HoYoModule",
            StateRoot = temp.State,
            CacheRoot = temp.Cache,
            ModuleOptions = new GuestModuleOptionsSnapshot
            {
                MachineReadable = true,
                PromptBridge = false,
                IsDaemon = false,
                Configuration = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [Profile.GameDirectoryVariable] = temp.GameRoot,
                    [HoYoComposition.LauncherDirectorySetting] = temp.LauncherRoot,
                },
                DeclaredSettings = [.. HoYoModuleTestProfile.ManifestSettings],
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
                UserName = $"{Profile.ModuleId}-tester",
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
                GenerationId = $"{Profile.ModuleId}-guest-test",
                Verification = "Signed",
            },
        };
    }

    protected static JsonElement SuccessValue(string json)
    {
        var reply = GuestHostReplyCodec.Parse(json);
        reply.Ok.Should().BeTrue(reply.ErrorMessage);
        reply.Value.Should().NotBeNull();
        return reply.Value!.Value;
    }
}
