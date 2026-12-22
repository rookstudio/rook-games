using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Re.GameKit;
using Re.Module.RimWorld;
using Re.Platform;
using Re.Product;
using Re.Sandbox.Guest;

namespace Re.Module.RimWorld.Tests;

/// <summary>The built RimWorld module must register and serve its core commands through the real
/// guest worker boundary, not an in-process module test host. Only the host transport is faked:
/// process status, external handoff and selected-file copies stay behind that seam, while the
/// module's own filesystem and kernel journal work inside the granted state root.</summary>
public sealed class RimWorldGuestRuntimeTests
{
    private static readonly string[] CoreRoutes =
    [
        "re.product/rimworld.status",
        "re.product/rimworld.setup",
        "re.product/rimworld.play",
        "re.product/rimworld.mods.list",
        "re.product/rimworld.mods.search",
        "re.product/rimworld.mods.enable",
        "re.product/rimworld.mods.disable",
        "re.product/rimworld.mods.sort",
        "re.product/rimworld.mods.validate",
        "re.product/rimworld.mods.deps",
        "re.product/rimworld.mods.import",
        "re.product/rimworld.mods.install",
        "re.product/rimworld.mods.update",
        "re.product/rimworld.mods.outdated",
        "re.product/rimworld.mods.verify",
        "re.product/rimworld.profiles.list",
        "re.product/rimworld.profiles.save",
        "re.product/rimworld.profiles.apply",
        "re.product/rimworld.profiles.delete",
        "re.product/rimworld.profiles.export",
        "re.product/rimworld.profiles.import",
        "re.product/rimworld.rules.list",
        "re.product/rimworld.rules.import",
    ];

    [Fact]
    public async Task GuestRuntime_RegistersRimWorldSurfaceAndExports()
    {
        using var temp = CreateTemp();
        var transport = new FakeGuestHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        runtime.ModuleId.Should().Be("rimworld");
        runtime.Groups.Should().Contain(group =>
            group.Name == "rimworld" && group.Rank == 24);

        var snapshot = runtime.GetRegistrationSnapshot();
        snapshot.ModuleId.Should().Be("rimworld");
        var game = snapshot.Games.Should().ContainSingle(item => item.Id == "eco:rimworld").Subject;
        game.DisplayName.Should().Be("RimWorld");
        game.OwnerPluginId.Should().Be("re.product.rimworld");
        game.Capabilities.Should().Contain(
            GuestCapabilityNames.Diagnostics,
            GuestCapabilityNames.Capture,
            GuestCapabilityNames.ExternalStore,
            GuestCapabilityNames.Backup,
            GuestCapabilityNames.Save,
            GuestCapabilityNames.Content,
            GuestCapabilityNames.ContentApply,
            GuestCapabilityNames.ContentEdit,
            GuestCapabilityNames.ContentConflict,
            GuestCapabilityNames.ContentUpdate,
            GuestCapabilityNames.TargetSwitch,
            GuestCapabilityNames.TargetLifecycle);
        game.ExternalStores.Should().Equal("steam");
        game.ContentEdit.Should().Be(new ContentEditView(Enabled: true, Order: true, Sort: true));

        var plugin = snapshot.Plugins.Should().ContainSingle().Subject;
        plugin.Id.Should().Be("re.product.rimworld");
        plugin.State.Should().Be(Re.Abi.PluginState.Active);
        plugin.Trust.Should().Be(Re.Abi.TrustLevel.Signed);
        plugin.Commands.Select(declaration => declaration.Id.Value)
            .Should().BeEquivalentTo(CoreRoutes);
        plugin.Exports.Should().Equal(
            GuestPluginExportNames.StorageBoundary,
            GuestPluginExportNames.Launchable);
        var subjectKind = plugin.SubjectKinds.Should().ContainSingle().Subject;
        subjectKind.Kind.Should().Be("eco:rimworld/install");
        subjectKind.DisplayName.Should().Be("RimWorld install");
        subjectKind.Aspects.Should().Equal(
            Re.Vocab.Core.Aspects.Reconcilable.Value,
            Re.Vocab.Core.Aspects.Launchable.Value);

        snapshot.ShareGames.Should().ContainSingle()
            .Which.GameId.Should().Be("eco:rimworld");
        snapshot.ShareGames[0].PayloadContract.Should().NotBeNull();
        snapshot.ShareGames[0].PayloadContract!.NormalizedReferences.Should().BeTrue();
        snapshot.ContentSortProviders.Should().ContainSingle()
            .Which.GameId.Should().Be("eco:rimworld");
        snapshot.DoctorProbes.Should().ContainSingle()
            .Which.Id.Should().Be("rimworld.local");
        snapshot.UnsupportedContributions.Should().BeEmpty();

        using var document = JsonDocument.Parse(runtime.GetRegistrationSnapshotJson());
        var plugins = document.RootElement.GetProperty("plugins").EnumerateArray().ToArray();
        var pluginJson = plugins.Single(item =>
            item.GetProperty("id").GetString() == "re.product.rimworld");
        pluginJson.GetProperty("commands").EnumerateArray()
            .Select(command => command.GetProperty("id").GetProperty("value").GetString())
            .Should().Contain("re.product/rimworld.play");
        pluginJson.GetProperty("exports").EnumerateArray()
            .Select(item => item.GetString())
            .Should().Equal(
                GuestPluginExportNames.StorageBoundary,
                GuestPluginExportNames.Launchable);
    }

    [Fact]
    public async Task GuestRuntime_StatusPlayPreviewProfilesShareAndLaunchArgsUseModuleState()
    {
        using var temp = CreateTemp();
        SeedGame(temp);
        var transport = new FakeGuestHostTransport().ProcessIdle();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        var status = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/rimworld.status","input":{}}"""));
        status.GetProperty("commandId").GetString().Should().Be("re.product/rimworld.status");
        status.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        var statusPayload = status.GetProperty("payload");
        statusPayload.GetProperty("found").GetBoolean().Should().BeTrue();
        statusPayload.GetProperty("gameDir").GetString()
            .Should().Be(Path.GetFullPath(temp.Game));
        statusPayload.GetProperty("configDir").GetString()
            .Should().Be(Path.GetFullPath(temp.Config));
        statusPayload.GetProperty("steamFound").GetBoolean().Should().BeFalse();
        transport.Calls.Should().Contain(call => call.Operation == "process.query");

        var save = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/rimworld.profiles.save","input":{"name":"guest"}}"""));
        save.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        var profilePath = Path.Combine(temp.StateRoot, "profiles", "guest.json");
        File.Exists(profilePath).Should().BeTrue(
            "state must resolve under <ProductPaths.Data>/rimworld, the granted state root");
        Directory.Exists(Path.Combine(temp.StateRoot, "kernel")).Should().BeTrue(
            "the module-owned kernel journal lives under its state root");

        var play = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """
            {"commandId":"re.product/rimworld.play","input":{"args":"-quicktest \"multi word\""}}
            """));
        play.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        var playPayload = play.GetProperty("payload");
        playPayload.GetProperty("preview").GetBoolean().Should().BeTrue();
        playPayload.GetProperty("launched").GetBoolean().Should().BeFalse();
        playPayload.GetProperty("program").GetString()
            .Should().Be(Path.Combine(temp.Game, "RimWorldLinux"));
        playPayload.GetProperty("arguments").EnumerateArray()
            .Select(item => item.GetString())
            .Should().Equal("-quicktest", "multi word");

        var described = SuccessValue(await runtime.InvokePluginExportJsonAsync(
            """
            {
              "pluginId":"re.product.rimworld",
              "capability":"launchable",
              "method":"describe",
              "subject":{"kind":"eco:rimworld/install","id":"install:local"},
              "request":{"arguments":["-quicktest","launch-arg"]}
            }
            """));
        described.GetProperty("executable").GetString()
            .Should().Be(Path.Combine(temp.Game, "RimWorldLinux"));
        described.GetProperty("arguments").EnumerateArray()
            .Select(item => item.GetString())
            .Should().Equal("-quicktest", "launch-arg");

        var targets = SuccessValue(await runtime.InvokeShareListTargetsJsonAsync(
            """{"index":0,"gameId":"eco:rimworld"}"""));
        var active = targets.EnumerateArray().Single(target =>
            target.GetProperty("id").GetString() == "active");
        var captureRequest =
            $$"""
            {
              "index":0,
              "gameId":"eco:rimworld",
              "request":{
                "target":{{active.GetRawText()}},
                "name":"Guest profile",
                "description":null,
                "author":null,
                "includeUserFiles":false
              }
            }
            """;
        var capture = SuccessValue(await runtime.InvokeShareCaptureJsonAsync(captureRequest));
        capture.GetProperty("payload").GetProperty("kind").GetString()
            .Should().Be("rimworld/loadorder-v2");
    }

    [Fact]
    public async Task GuestRuntime_HandsOffSteamLaunchThroughExternalHandoff()
    {
        using var temp = CreateTemp();
        SeedSteamGame(temp);
        var transport = new FakeGuestHostTransport()
            .ProcessIdle()
            .On("external.handoff", _ => Reply(new
            {
                started = true,
                errorCode = (string?)null,
                error = (string?)null,
                processId = (int?)42,
            }));
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp, steamInstall: true).ToJson(), transport);

        var play = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """
            {"commandId":"re.product/rimworld.play","input":{"steam":true,"allowLaunch":true}}
            """));

        play.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        var payload = play.GetProperty("payload");
        payload.GetProperty("launched").GetBoolean().Should().BeTrue();
        payload.GetProperty("steamFallback").GetString().Should().Contain("294100");
        var call = transport.Calls.Should().ContainSingle(item =>
            item.Operation == "external.handoff").Subject;
        using var arguments = JsonDocument.Parse(call.Arguments);
        arguments.RootElement.GetProperty("target").GetString()
            .Should().Be("steam://run/294100");
        arguments.RootElement.GetProperty("scheme").GetString().Should().Be("steam");
        arguments.RootElement.GetProperty("name").GetString().Should().Be("rimworld-steam-uri");
    }

    [Fact]
    public async Task GuestRuntime_StagesAndExportsSelectedFilesInsideTheModuleRoots()
    {
        using var temp = CreateTemp();
        SeedGame(temp);
        var zip = CreateModZip(temp);
        var exportPath = Path.Combine(temp.Root, "exported-profile.json");
        var transport = new FakeGuestHostTransport()
            .ProcessIdle()
            .On("selected-file.stage-input", arguments =>
            {
                using var request = JsonDocument.Parse(arguments);
                var source = request.RootElement.GetProperty("sourcePath").GetString()!;
                var destinationRoot = request.RootElement.GetProperty("destinationRoot").GetString()!;
                var bytes = File.ReadAllBytes(source);
                var path = Path.Combine(
                    destinationRoot,
                    ".selected-file-stage-" + Guid.NewGuid().ToString("N"));
                File.WriteAllBytes(path, bytes);
                return Reply(new
                {
                    path,
                    bytes = bytes.LongLength,
                    sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
                });
            })
            .On("selected-file.export-output", arguments =>
            {
                using var request = JsonDocument.Parse(arguments);
                var source = request.RootElement.GetProperty("sourcePath").GetString()!;
                var destination = request.RootElement.GetProperty("destinationPath").GetString()!;
                var bytes = File.ReadAllBytes(source);
                File.WriteAllBytes(destination, bytes);
                return Reply(new { path = destination, bytes = bytes.LongLength });
            });
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        var imported = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/rimworld.mods.import",
                input = new { path = zip, yes = true },
            })));
        imported.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        imported.GetProperty("payload").GetProperty("packageId").GetString()
            .Should().Be("author.zipped");
        Directory.Exists(Path.Combine(temp.Game, "Mods", "Zipped")).Should().BeTrue();
        var stageCall = transport.Calls.Should().ContainSingle(call =>
            call.Operation == "selected-file.stage-input").Subject;
        using (var stageArguments = JsonDocument.Parse(stageCall.Arguments))
        {
            stageArguments.RootElement.GetProperty("sourcePath").GetString().Should().Be(zip);
            stageArguments.RootElement.GetProperty("destinationRoot").GetString()
                .Should().StartWith(temp.CacheRoot);
        }

        var save = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/rimworld.profiles.save","input":{"name":"guest"}}"""));
        save.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        var exported = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/rimworld.profiles.export",
                input = new { name = "guest", path = exportPath, yes = true },
            })));
        exported.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        File.Exists(exportPath).Should().BeTrue();
        using (var document = JsonDocument.Parse(File.ReadAllText(exportPath)))
            document.RootElement.GetProperty("name").GetString().Should().Be("guest");
        var exportCall = transport.Calls.Should().ContainSingle(call =>
            call.Operation == "selected-file.export-output").Subject;
        using (var exportArguments = JsonDocument.Parse(exportCall.Arguments))
        {
            exportArguments.RootElement.GetProperty("sourcePath").GetString()
                .Should().StartWith(temp.CacheRoot);
            exportArguments.RootElement.GetProperty("destinationPath").GetString()
                .Should().Be(Path.GetFullPath(exportPath));
            exportArguments.RootElement.GetProperty("replace").GetBoolean().Should().BeTrue();
        }

        var reimported = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/rimworld.profiles.import",
                input = new { path = exportPath, name = "copy" },
            })));
        reimported.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        File.Exists(Path.Combine(temp.StateRoot, "profiles", "copy.json")).Should().BeTrue();
        transport.Calls.Count(call => call.Operation == "selected-file.stage-input")
            .Should().Be(2);
    }

    private static TempRoot CreateTemp()
    {
        var temp = new TempRoot();
        Directory.CreateDirectory(temp.Game);
        Directory.CreateDirectory(temp.Config);
        Directory.CreateDirectory(temp.StateRoot);
        Directory.CreateDirectory(temp.CacheRoot);
        Directory.CreateDirectory(temp.Home);
        WriteModsConfig(temp.Config, []);
        return temp;
    }

    private static void SeedGame(TempRoot temp)
    {
        Directory.CreateDirectory(Path.Combine(temp.Game, "Data", "Core", "About"));
        File.WriteAllText(
            Path.Combine(temp.Game, "Data", "Core", "About", "About.xml"),
            "<ModMetaData><name>Core</name><author>Ludeon Studios</author>"
            + "<packageId>ludeon.rimworld</packageId><modVersion>1.6</modVersion>"
            + "<supportedVersions><li>1.6</li></supportedVersions></ModMetaData>");
        File.WriteAllText(Path.Combine(temp.Game, "Version.txt"), "1.6.4633 rev1270");
        File.WriteAllText(Path.Combine(temp.Game, "RimWorldLinux"), string.Empty);
        Directory.CreateDirectory(Path.Combine(temp.Game, "Mods", "Alpha", "About"));
        File.WriteAllText(
            Path.Combine(temp.Game, "Mods", "Alpha", "About", "About.xml"),
            "<ModMetaData><name>Alpha</name><author>Test Author</author>"
            + "<packageId>author.alpha</packageId><modVersion>1.0</modVersion>"
            + "<supportedVersions><li>1.6</li></supportedVersions></ModMetaData>");
        WriteModsConfig(temp.Config, ["ludeon.rimworld", "author.alpha"]);
    }

    private static void SeedSteamGame(TempRoot temp)
    {
        var game = Path.Combine(temp.SteamRoot, "steamapps", "common", "RimWorld");
        Directory.CreateDirectory(Path.Combine(game, "Data", "Core", "About"));
        File.WriteAllText(
            Path.Combine(game, "Data", "Core", "About", "About.xml"),
            "<ModMetaData><name>Core</name><author>Ludeon Studios</author>"
            + "<packageId>ludeon.rimworld</packageId><modVersion>1.6</modVersion>"
            + "<supportedVersions><li>1.6</li></supportedVersions></ModMetaData>");
        File.WriteAllText(Path.Combine(game, "Version.txt"), "1.6.4633 rev1270");
        File.WriteAllText(Path.Combine(game, "RimWorldLinux"), string.Empty);
        Directory.CreateDirectory(Path.Combine(temp.SteamRoot, "steamapps"));
        File.WriteAllText(Path.Combine(temp.SteamRoot, "steam.sh"), "#!/bin/sh\n");
        File.WriteAllText(
            Path.Combine(temp.SteamRoot, "steamapps", "appmanifest_294100.acf"),
            """
            "AppState"
            {
                "appid" "294100"
                "name" "RimWorld"
                "StateFlags" "4"
                "installdir" "RimWorld"
                "buildid" "123"
            }
            """);
        Directory.CreateDirectory(temp.Config);
        WriteModsConfig(temp.Config, ["ludeon.rimworld"]);
    }

    private static void WriteModsConfig(string configDir, IReadOnlyList<string> active)
    {
        var path = Path.Combine(configDir, "Config", "ModsConfig.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(
            path,
            "<ModsConfigData><version>1.6.4633 rev1270</version><activeMods>"
            + string.Concat(active.Select(id => $"<li>{id}</li>"))
            + "</activeMods><knownExpansions /></ModsConfigData>");
    }

    private static string CreateModZip(TempRoot temp)
    {
        var zip = Path.Combine(temp.Root, "mod.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(archive.CreateEntry("Wrapper/About/About.xml").Open()))
        {
            writer.Write(
                "<ModMetaData><name>Zipped</name><author>Test Author</author>"
                + "<packageId>author.zipped</packageId><modVersion>1.0</modVersion>"
                + "<supportedVersions><li>1.6</li></supportedVersions></ModMetaData>");
        }
        using (var writer = new StreamWriter(archive.CreateEntry("Wrapper/Defs/Thing.xml").Open()))
            writer.Write("<Defs />");
        return zip;
    }

    private static GuestBootstrapConfig Config(TempRoot temp, bool steamInstall = false)
    {
        var moduleDir = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(AppContext.BaseDirectory));
        var configuration = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["RL_RIMWORLD_CONFIG"] = temp.Config,
            ["RELIB_STEAM_ROOT"] = steamInstall ? temp.SteamRoot : temp.NoSteam,
        };
        if (!steamInstall)
            configuration["RL_RIMWORLD_DIR"] = temp.Game;
        return new GuestBootstrapConfig
        {
            ModuleId = "rimworld",
            ModulePath = moduleDir,
            Assembly = "Re.Module.RimWorld.dll",
            Entry = "Re.Module.RimWorld.RimWorldModule",
            StateRoot = temp.StateRoot,
            CacheRoot = temp.CacheRoot,
            ModuleOptions = new GuestModuleOptionsSnapshot
            {
                MachineReadable = true,
                PromptBridge = false,
                IsDaemon = false,
                Configuration = configuration,
                DeclaredSettings =
                [
                    "RL_RIMWORLD_DIR",
                    "RL_RIMWORLD_CONFIG",
                    "RELIB_STEAM_ROOT",
                    "RL_STEAM_ROOT",
                ],
            },
            Platform = new GuestPlatformSnapshot
            {
                IsWindows = OperatingSystem.IsWindows(),
                IsLinux = OperatingSystem.IsLinux(),
                SpecialFolders = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [nameof(Environment.SpecialFolder.UserProfile)] = temp.Home,
                },
                EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal),
                UserName = "rimworld-tester",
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
                Config = Path.Combine(temp.Root, "product-config"),
                Cache = temp.CacheParent,
                RuntimeRoot = Path.Combine(temp.Root, "product-run"),
            },
            AvailableServices =
            [
                "external-handoff",
                "import-staging",
                "process-query",
                "selected-file",
            ],
            Origin = new GuestOriginSnapshot
            {
                ManifestVersion = "0.1.0-pre",
                SchemaVersion = 5,
                GenerationId = "rimworld-guest-test",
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

    private static string Reply(object value) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(
            true,
            JsonSerializer.SerializeToElement(value, JsonOptions)));

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private sealed record HostCall(string Operation, string? ResourceId, string Arguments);

    private sealed class FakeGuestHostTransport : IGuestHostTransport
    {
        private readonly object _gate = new();
        private readonly List<HostCall> _calls = [];
        private readonly Dictionary<string, Func<string, string>> _handlers =
            new(StringComparer.Ordinal);

        public IReadOnlyList<HostCall> Calls
        {
            get
            {
                lock (_gate)
                    return [.. _calls];
            }
        }

        public FakeGuestHostTransport ProcessIdle() =>
            On("process.query", _ => Reply(new
            {
                running = false,
                processIds = Array.Empty<int>(),
            }));

        public FakeGuestHostTransport On(string operation, Func<string, string> handler)
        {
            lock (_gate)
                _handlers[operation] = handler;
            return this;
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
                "re-rimworld-guest-runtime-tests",
                Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(Root);
            ProductData = Path.Combine(Root, "product-data");
            StateParent = Path.Combine(ProductData, "module-state");
            StateRoot = Path.Combine(StateParent, "rimworld");
            CacheParent = Path.Combine(Root, "product-cache", "module-cache");
            CacheRoot = Path.Combine(CacheParent, "rimworld");
            Game = Path.Combine(Root, "game");
            Config = Path.Combine(Root, "game-config");
            Home = Path.Combine(Root, "home");
            SteamRoot = Path.Combine(Root, "steam");
            NoSteam = Path.Combine(Root, "no-steam");
        }

        public string Root { get; }

        public string ProductData { get; }

        public string StateParent { get; }

        public string StateRoot { get; }

        public string CacheParent { get; }

        public string CacheRoot { get; }

        public string Game { get; }

        public string Config { get; }

        public string Home { get; }

        public string SteamRoot { get; }

        public string NoSteam { get; }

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
