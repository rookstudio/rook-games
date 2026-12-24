using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Re.Eco.Drg;
using Re.GameKit;
using Re.Games.Tests.Support;
using Re.Platform;
using Re.Product;
using Re.Sandbox.Guest;
using FakeGuestHostTransportBase = Re.Games.Tests.Support.FakeGuestHostTransport;

namespace Re.Module.Drg.Tests;

/// <summary>The built DRG module must register and serve its core surface through the real guest
/// worker boundary. Only the host transport is faked: process status, external handoff, external
/// play sessions and extension-point resolution stay behind the host seam; profile state, library
/// and build scratch work inside the granted state root.</summary>
public sealed class DrgGuestRuntimeTests
{
    private static readonly string[] ExpectedRoutes =
    [
        "re.product/drg.status",
        "re.product/drg.doctor",
        "re.product/drg.mods.lint",
        "re.product/drg.mods.verify",
        "re.product/drg.mods.gc",
        "re.product/drg.mods.backups",
        "re.product/drg.mods.rollback",
        "re.product/drg.install",
        "re.product/drg.play",
        "re.product/drg.mods.add",
        "re.product/drg.mods.install",
        "re.product/drg.mods.list",
        "re.product/drg.mods.enable",
        "re.product/drg.mods.disable",
        "re.product/drg.mods.remove",
        "re.product/drg.mods.order",
        "re.product/drg.mods.update",
        "re.product/drg.mods.outdated",
        "re.product/drg.mods.apply",
        "re.product/drg.mods.uninstall",
        "re.product/drg.profiles.list",
        "re.product/drg.profiles.create",
        "re.product/drg.profiles.clone",
        "re.product/drg.profiles.use",
        "re.product/drg.profiles.delete",
    ];

    [Fact]
    public async Task GuestRuntime_RegistersCommandsGameStorageBoundaryAndContractPoints()
    {
        using var temp = new TempRoot();
        var transport = new FakeGuestHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        runtime.ModuleId.Should().Be("drg");
        runtime.Groups.Should().Contain(group => group.Name == "drg" && group.Rank == 27);

        var snapshot = runtime.GetRegistrationSnapshot();
        snapshot.ModuleId.Should().Be("drg");
        var game = snapshot.Games.Should().ContainSingle(item => item.Id == "eco:drg").Subject;
        game.DisplayName.Should().Be("Deep Rock Galactic");
        game.OwnerPluginId.Should().Be("re.product.drg");
        game.Capabilities.Should().Contain([
            GuestCapabilityNames.Content,
            GuestCapabilityNames.ContentApply,
            GuestCapabilityNames.ContentEdit,
            GuestCapabilityNames.ContentConflict,
            GuestCapabilityNames.ContentUpdate,
            GuestCapabilityNames.ContentDeployment,
            GuestCapabilityNames.ContentDeploymentIngest,
            GuestCapabilityNames.Backup,
        ]);
        game.ContentEdit.Should().Be(new ContentEditView(Enabled: true, Order: true, Sort: false));

        var product = snapshot.Plugins.Should().ContainSingle(plugin =>
            plugin.Id == "re.product.drg").Subject;
        product.State.Should().Be(Re.Abi.PluginState.Active);
        product.Commands.Select(command => command.Id.Value)
            .Should().BeEquivalentTo(ExpectedRoutes);
        product.ContractPoints.Should().HaveCount(2);
        var integration = product.ContractPoints.Should().ContainSingle(point =>
            point.Point == DrgIntegrationPoint.Id.Value).Subject;
        integration.ContractId.Should().Be("drg/integration-contract@1");
        integration.Operations.Should().Equal("describe", "export", "apply-edit");
        var codec = product.ContractPoints.Should().ContainSingle(point =>
            point.Point == DrgPakCodecContract.Id.Value).Subject;
        codec.ContractId.Should().Be("drg/pak-codec-contract@1");
        codec.Operations.Should().Equal("inspect", "extract", "pack");

        var ecosystem = snapshot.Plugins.Should().ContainSingle(plugin =>
            plugin.Id == "eco.drg").Subject;
        ecosystem.State.Should().Be(Re.Abi.PluginState.Active);
        ecosystem.Exports.Should().Contain(GuestPluginExportNames.StorageBoundary);
        ecosystem.SubjectKinds.Should().ContainSingle(kind =>
            kind.Kind == DrgPlugin.Kind);
        var share = snapshot.ShareGames.Should().ContainSingle().Subject;
        share.GameId.Should().Be("eco:drg");
        share.DisplayName.Should().Be("Deep Rock Galactic");
        share.PayloadContract.Should().NotBeNull();
        share.PayloadContract!.NormalizedReferences.Should().BeTrue();
        snapshot.UnsupportedContributions.Should().BeEmpty();

        using var document = JsonDocument.Parse(runtime.GetRegistrationSnapshotJson());
        var plugins = document.RootElement.GetProperty("plugins").EnumerateArray().ToArray();
        var productJson = plugins.Single(item =>
            item.GetProperty("id").GetString() == "re.product.drg");
        productJson.GetProperty("contractPoints").EnumerateArray()
            .Select(point => point.GetProperty("point").GetString())
            .Should().BeEquivalentTo([DrgIntegrationPoint.Id.Value, DrgPakCodecContract.Id.Value]);
    }

    [Fact]
    public async Task GuestRuntime_ShareAdapterListsAndCapturesNamedProfiles()
    {
        using var temp = new TempRoot();
        var transport = new FakeGuestHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        var created = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/drg.profiles.create","input":{"name":"shared"}}"""));
        created.GetProperty("succeeded").GetBoolean().Should().BeTrue();

        var targets = SuccessValue(await runtime.InvokeShareListTargetsJsonAsync(
            """{"index":0,"gameId":"eco:drg"}"""));
        var target = targets.EnumerateArray().Should().ContainSingle(item =>
            item.GetProperty("id").GetString() == "shared").Subject;
        var captureRequest = $$"""
            {
              "index":0,
              "gameId":"eco:drg",
              "request":{
                "target":{{target.GetRawText()}},
                "name":"Shared",
                "description":null,
                "author":null,
                "includeUserFiles":false
              }
            }
            """;
        var capture = SuccessValue(await runtime.InvokeShareCaptureJsonAsync(captureRequest));
        capture.GetProperty("payload").GetProperty("kind").GetString()
            .Should().Be(DrgShareGame.PayloadKind);
    }

    [Fact]
    public async Task GuestRuntime_ContentEditCapabilityTogglesNamedProfile()
    {
        using var temp = new TempRoot();
        var transport = new FakeGuestHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);
        var created = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/drg.profiles.create","input":{"name":"guest-profile"}}"""));
        created.GetProperty("succeeded").GetBoolean().Should().BeTrue();

        var layout = DrgLayout.Create(temp.StateRoot, temp.Game);
        var profiles = new DrgProfiles(layout);
        var sha = new string('e', 64);
        profiles.Save(profiles.Read("guest-profile") with
        {
            Mods =
            [
                new DrgProfileMod(
                    "Guest Local",
                    true,
                    sha,
                    64,
                    "/tmp/Guest Local.pak",
                    null,
                    "V11",
                    "../../../",
                    [],
                    [],
                    DateTimeOffset.UtcNow),
            ],
        });

        var listed = SuccessValue(await runtime.InvokeGameCapabilityJsonAsync(
            """{"gameId":"eco:drg","capability":"content","method":"listProfiles","arguments":[]}"""));
        listed.ValueKind.Should().Be(JsonValueKind.Array);
        listed.GetArrayLength().Should().Be(1);
        listed[0].GetProperty("instanceId").GetString().Should().Be("guest-profile");

        var entryId = "local:" + sha;
        var refused = GuestHostReplyCodec.Parse(await runtime.InvokeGameCapabilityJsonAsync(
            $$"""
            {
              "gameId":"eco:drg",
              "capability":"contentEdit",
              "method":"setEnabled",
              "arguments":[{"instanceId":"guest-profile","entryIds":["{{entryId}}"],"enabled":false}]
            }
            """));
        refused.Ok.Should().BeFalse();
        refused.ErrorCode.Should().Be(ContentErrorCodes.ConsentRequired);
        profiles.Read("guest-profile").Mods.Should().ContainSingle(mod => mod.Enabled);

        var edited = SuccessValue(await runtime.InvokeGameCapabilityJsonAsync(
            $$"""
            {
              "gameId":"eco:drg",
              "capability":"contentEdit",
              "method":"setEnabled",
              "arguments":[{"instanceId":"guest-profile","entryIds":["{{entryId}}"],"enabled":false,"confirmed":true}]
            }
            """));
        edited.GetProperty("instanceId").GetString().Should().Be("guest-profile");
        profiles.Read("guest-profile").Mods.Should().ContainSingle(mod => !mod.Enabled);
        File.Exists(Path.Combine(temp.Game, "FSD", "Content", "Paks", "mods_P.pak"))
            .Should().BeFalse("profile edits never deploy the pak");
    }

    [Fact]
    public async Task GuestRuntime_StatusUsesExplicitRootWithoutSteamOrMainPak()
    {
        using var temp = new TempRoot();
        Directory.CreateDirectory(temp.Game);
        var transport = new FakeGuestHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp, steamFound: false).ToJson(), transport);

        var status = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/drg.status","input":{}}"""));

        status.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        var payload = status.GetProperty("payload");
        var app = payload.GetProperty("status").GetProperty("app");
        app.GetProperty("installed").GetBoolean().Should().BeFalse();
        app.GetProperty("mainPakPresent").GetBoolean().Should().BeFalse();
        app.GetProperty("installDirectory").GetString().Should().Be(temp.Game);
        payload.GetProperty("status").GetProperty("steamFound").GetBoolean().Should().BeFalse();
        payload.GetProperty("status").GetProperty("integration").GetProperty("installed")
            .GetBoolean().Should().BeFalse();
        transport.Calls.Should().Contain(call => call.Operation == "process.query");
        transport.Calls.Should().NotContain(call => call.Operation == "external.handoff");
    }

    [Fact]
    public async Task GuestRuntime_PlayPreviewAndHandoffUseDeclaredUrisAndStoreApp()
    {
        using var temp = new TempRoot();
        SeedSteamGame(temp, installed: true, mainPak: true);
        var transport = new FakeGuestHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp, steamFound: true).ToJson(), transport);

        var preview = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/drg.play","input":{"allowLaunch":false}}"""));
        var previewPayload = preview.GetProperty("payload");
        previewPayload.GetProperty("preview").GetBoolean().Should().BeTrue();
        previewPayload.GetProperty("accepted").GetBoolean().Should().BeFalse();
        previewPayload.GetProperty("command").GetString().Should().Be("steam://run/548430");
        transport.Calls.Should().NotContain(call => call.Operation == "external.handoff");

        var played = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/drg.play","input":{"allowLaunch":true}}"""));
        var playedPayload = played.GetProperty("payload");
        playedPayload.GetProperty("accepted").GetBoolean().Should().BeTrue();
        playedPayload.GetProperty("action").GetString().Should().Be("external-handoff");
        var handoff = transport.Decode<ExternalHandoffRequest>("external.handoff")
            .Should().ContainSingle().Subject;
        handoff.Target.Should().Be("steam://run/548430");
        handoff.Scheme.Should().Be("steam");
        handoff.Name.Should().Be(DrgSteamHandoff.UriLaunchable);
        handoff.Arguments.Should().BeNull();
        transport.Calls.Should().Contain(call => call.Operation == "external-play.begin");

        var withArgs = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/drg.play","input":{"args":"-log -windowed","allowLaunch":true}}"""));
        withArgs.GetProperty("payload").GetProperty("accepted").GetBoolean().Should().BeTrue();
        withArgs.GetProperty("payload").GetProperty("command").GetString().Should()
            .Contain("-applaunch 548430")
            .And.Contain("-log");
        var argumentHandoff = transport.Decode<ExternalHandoffRequest>("external.handoff")
            .Should().HaveCount(2).And.Subject.Last();
        argumentHandoff.Target.Should().Be(Path.Combine(
            temp.SteamRoot, OperatingSystem.IsWindows() ? "steam.exe" : "steam.sh"));
        argumentHandoff.Scheme.Should().BeNull();
        argumentHandoff.Name.Should().Be(DrgSteamHandoff.StoreAppLaunchable);
        argumentHandoff.Arguments.Should().Equal("-applaunch", "548430", "-log", "-windowed");
    }

    [Fact]
    public async Task GuestRuntime_InstallPreviewAndHandoffUseSteamInstallUri()
    {
        using var temp = new TempRoot();
        SeedSteamGame(temp, installed: false, mainPak: false);
        var transport = new FakeGuestHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp, steamFound: true).ToJson(), transport);

        var preview = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/drg.install","input":{"allowLaunch":false}}"""));
        var previewPayload = preview.GetProperty("payload");
        previewPayload.GetProperty("action").GetString().Should().Be("preview");
        previewPayload.GetProperty("command").GetString().Should().Contain("steam://install/548430");
        transport.Calls.Should().NotContain(call => call.Operation == "external.handoff");

        var installed = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/drg.install","input":{"allowLaunch":true}}"""));
        installed.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        var installedPayload = installed.GetProperty("payload");
        installedPayload.GetProperty("action").GetString().Should().Be("external-handoff");
        var handoff = transport.Decode<ExternalHandoffRequest>("external.handoff")
            .Should().ContainSingle().Subject;
        handoff.Target.Should().Be("steam://install/548430");
        handoff.Scheme.Should().Be("steam");
        handoff.Name.Should().Be(DrgSteamHandoff.UriLaunchable);
        handoff.Arguments.Should().BeNull();
    }

    [Fact]
    public async Task GuestRuntime_PakCodecRefusalRoutesThroughExtensionResolveAndStaysTyped()
    {
        using var temp = new TempRoot();
        Directory.CreateDirectory(temp.StateRoot);
        var localPak = Path.Combine(temp.StateRoot, "Local.pak");
        await File.WriteAllBytesAsync(localPak, [1, 2, 3, 4]);
        var transport = new FakeGuestHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp, steamFound: false).ToJson(), transport);

        var added = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/drg.mods.add",
                input = new Dictionary<string, object?>
                {
                    ["sources"] = localPak,
                    ["allowWrite"] = true,
                },
            }, Json)));

        added.GetProperty("succeeded").GetBoolean().Should().BeFalse(added.GetRawText());
        added.GetProperty("error").GetProperty("code").GetString()
            .Should().Be(DrgPakCodecContract.UnavailableCode);
        var codecResolve = transport.Calls.Where(call => call.Operation == "extension.resolve")
            .Select(call => JsonSerializer.Deserialize<Dictionary<string, string>>(
                call.Arguments, Json)!)
            .Where(request => request.TryGetValue("point", out var point)
                && point == DrgPakCodecContract.Id.Value)
            .ToArray();
        codecResolve.Should().ContainSingle(
            "the pak operation must resolve the declared codec point through the host broker");
    }

    [Fact]
    public async Task GuestRuntime_AddsLocalFileOutsideStateRootThroughSelectedFileStaging()
    {
        using var temp = new TempRoot();
        var selected = Path.Combine(temp.Root, "selected");
        Directory.CreateDirectory(selected);
        var pak = DrgTestHost.CreatePak(selected, "GuestMod.pak");
        var stages = new List<SelectedFileStageRequest>();
        var stagedPaths = new List<string>();
        var transport = new FakeGuestHostTransport();
        transport.On("selected-file.stage-input", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            var request = document.RootElement;
            var source = request.GetProperty("sourcePath").GetString()!;
            var destinationRoot = request.GetProperty("destinationRoot").GetString()!;
            stages.Add(new SelectedFileStageRequest(source, destinationRoot));
            Directory.CreateDirectory(destinationRoot);
            var bytes = File.ReadAllBytes(source);
            var path = Path.Combine(
                Path.GetFullPath(destinationRoot),
                ".selected-file-stage-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(path, bytes);
            stagedPaths.Add(path);
            return Reply(new
            {
                Path = path,
                Bytes = bytes.LongLength,
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            });
        });
        StubCodec(transport);
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp, steamFound: false, selectedFile: true).ToJson(), transport);

        var added = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/drg.mods.add",
                input = new Dictionary<string, object?>
                {
                    ["file"] = pak,
                    ["allowWrite"] = true,
                },
            }, Json)));

        added.GetProperty("succeeded").GetBoolean().Should().BeTrue(added.GetRawText());
        var payload = added.GetProperty("payload");
        var mod = payload.GetProperty("mods")[0];
        mod.GetProperty("name").GetString().Should().Be("GuestMod");
        mod.GetProperty("source").GetString().Should().Be(Path.GetFullPath(pak));
        var stage = stages.Should().ContainSingle().Subject;
        Path.GetFullPath(stage.SourcePath).Should().Be(Path.GetFullPath(pak));
        Path.GetFullPath(stage.DestinationRoot).Should().StartWith(
            Path.GetFullPath(temp.StateRoot));
        Directory.Exists(stage.DestinationRoot).Should().BeFalse(
            "the staged scratch directory is removed after the add");
        stagedPaths.Should().OnlyContain(path => !File.Exists(path));
        transport.Calls.Should().Contain(call => call.Operation == "selected-file.stage-input");
    }

    private static void StubCodec(FakeGuestHostTransport transport)
    {
        transport.On("extension.resolve", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            if (document.RootElement.GetProperty("point").GetString()
                != DrgPakCodecContract.Id.Value)
            {
                return Failure("extension.point-unknown", "missing point");
            }
            return Reply(new
            {
                Id = DrgPakCodecContract.Id.Value,
                Contract = new
                {
                    Point = DrgPakCodecContract.Id.Value,
                    Id = "drg/pak-codec-contract@1",
                    Version = 1,
                    Digest = (string?)null,
                },
                Operations = new[] { "inspect", "extract", "pack" },
                Contributions = new[]
                {
                    new
                    {
                        ContributionId = "re.product.drg-codec/codec",
                        Source = "re.product.drg-codec",
                        Meta = new
                        {
                            Id = "codec",
                            Priority = 0,
                            Description = (string?)null,
                        },
                        Descriptor = "{}",
                    },
                },
                Status = "Ready",
                Verdicts = Array.Empty<object>(),
            });
        });
        transport.On("extension.invoke", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            var root = document.RootElement;
            if (root.GetProperty("operation").GetString()
                != DrgPakCodecContract.InspectOperation)
            {
                return Failure("extension.operation-unknown", "only inspect is stubbed");
            }
            var request = root.GetProperty("request");
            var pakPath = request.GetProperty("pakPath").GetString()!;
            var workDir = request.GetProperty("workDir").GetString()!;
            var listing = TestPakCodec.Instance
                .InspectAsync(pakPath, workDir, CancellationToken.None)
                .GetAwaiter().GetResult();
            Directory.CreateDirectory(workDir);
            var listingPath = Path.Combine(
                workDir, "listing-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllBytes(
                listingPath, DrgPakCodecContract.SerializeListing(listing.Files));
            return Reply(new
            {
                ListingPath = listingPath,
                Version = listing.PakVersion,
                MountPoint = listing.MountPoint,
                Sha256 = listing.Sha256,
                Size = listing.Size,
                Count = listing.Files.Count,
            });
        });
    }

    private static string Reply(object value) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(
            true,
            JsonSerializer.SerializeToElement(value, Json)));

    private static string Failure(string code, string message) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(false, null, code, message));

    private static JsonElement SuccessValue(string json)
    {
        var reply = GuestHostReplyCodec.Parse(json);
        reply.Ok.Should().BeTrue(reply.ErrorMessage);
        reply.Value.Should().NotBeNull();
        return reply.Value!.Value;
    }

    private static GuestBootstrapConfig Config(
        TempRoot temp,
        bool steamFound = false,
        bool selectedFile = false)
    {
        var moduleDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
        var steamRoot = steamFound ? temp.SteamRoot : temp.NoSteam;
        var services = new List<string>
        {
            "process-query",
            "external-handoff",
            "external-play-sessions",
        };
        if (selectedFile)
            services.Add("selected-file");
        return new GuestBootstrapConfig
        {
            ModuleId = "drg",
            ModulePath = moduleDir,
            Assembly = "Re.Module.Drg.dll",
            Entry = "Re.Module.Drg.DrgModule",
            StateRoot = temp.StateRoot,
            CacheRoot = temp.CacheRoot,
            ModuleOptions = new GuestModuleOptionsSnapshot
            {
                MachineReadable = true,
                PromptBridge = false,
                IsDaemon = false,
                Configuration = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["RL_DRG_DIR"] = temp.Game,
                    ["RELIB_STEAM_ROOT"] = steamRoot,
                    ["RL_STEAM_ROOT"] = steamRoot,
                },
                DeclaredSettings = ["RELIB_STEAM_ROOT", "RL_STEAM_ROOT", "RL_DRG_DIR"],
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
                UserName = "drg-tester",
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
            AvailableServices = services,
            Origin = new GuestOriginSnapshot
            {
                ManifestVersion = "0.1.0-pre",
                SchemaVersion = 5,
                GenerationId = "drg-guest-test",
                Verification = "Signed",
            },
        };
    }

    private static void SeedSteamGame(TempRoot temp, bool installed, bool mainPak)
    {
        Directory.CreateDirectory(temp.Game);
        var steamApps = Path.Combine(temp.SteamRoot, "steamapps");
        Directory.CreateDirectory(steamApps);
        var wrapper = Path.Combine(
            temp.SteamRoot, OperatingSystem.IsWindows() ? "steam.exe" : "steam.sh");
        File.WriteAllText(wrapper, OperatingSystem.IsWindows() ? string.Empty : "#!/bin/sh\nexit 0\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                wrapper,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        if (!installed)
            return;
        var game = Path.Combine(steamApps, "common", DrgSteam.InstallDirectoryName);
        Directory.CreateDirectory(game);
        if (mainPak)
        {
            var path = Path.Combine(game, DrgSteam.MainPak);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [1, 2, 3, 4]);
        }
        File.WriteAllText(
            Path.Combine(steamApps, $"appmanifest_{DrgSteam.AppId}.acf"),
            $$"""
            "AppState"
            {
              "appid" "{{DrgSteam.AppId}}"
              "name" "{{DrgSteam.DisplayName}}"
              "StateFlags" "4"
              "installdir" "{{DrgSteam.InstallDirectoryName}}"
              "buildid" "7654321"
              "LastUpdated" "1700000000"
            }
            """);
    }

    private static readonly JsonSerializerOptions Json = CreateJson();

    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            MaxDepth = 64,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private sealed class FakeGuestHostTransport : FakeGuestHostTransportBase
    {
        public FakeGuestHostTransport()
        {
            On("process.query", _ => Reply(new { running = false, processIds = Array.Empty<int>() }));
            On("extension.resolve", _ => Failure("extension.point-unknown", "missing point"));
            On("external.handoff", _ => Reply(new ExternalHandoffResult(true, ProcessId: 42)));
            On("external-play.begin", _ => Reply(new PlaySession(
                "session-1",
                DrgGameStatus.EcosystemId,
                DrgSteam.DisplayName,
                "install",
                DrgProfiles.DefaultName,
                null,
                "7654321",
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
    }

    private sealed class TempRoot : GuestRuntimeTempRoot
    {
        public TempRoot()
            : base("re-drg-guest-runtime-tests")
        {
            ProductData = Path.Combine(Root, "product-data");
            StateParent = Path.Combine(ProductData, "module-state");
            StateRoot = Path.Combine(StateParent, "drg");
            CacheParent = Path.Combine(Root, "product-cache", "module-cache");
            CacheRoot = Path.Combine(CacheParent, "drg");
            SteamRoot = Path.Combine(Root, "steam");
            NoSteam = Path.Combine(Root, "no-steam");
            Game = Path.Combine(SteamRoot, "steamapps", "common", DrgSteam.InstallDirectoryName);
            Home = Path.Combine(Root, "home");
            foreach (var directory in new[]
                     {
                         StateRoot, CacheRoot, Home, ProductData,
                     })
            {
                Directory.CreateDirectory(directory);
            }
        }

        public string ProductData { get; }

        public string StateParent { get; }

        public string StateRoot { get; }

        public string CacheParent { get; }

        public string CacheRoot { get; }

        public string SteamRoot { get; }

        public string NoSteam { get; }

        public string Game { get; }

        public string Home { get; }
    }
}
