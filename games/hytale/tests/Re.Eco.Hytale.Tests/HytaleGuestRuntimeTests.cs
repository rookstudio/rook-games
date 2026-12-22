using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Launching;
using Re.Contracts.Commands;
using Re.Eco.Hytale;
using Re.GameKit;
using Re.Kernel.Contracts;
using Re.Module.Hytale;
using Re.Module.Sdk;
using Re.Platform;
using Re.Product;
using Re.Sandbox.Guest;
using Re.Vocab.Core;

namespace Re.Eco.Hytale.Tests;

/// <summary>The built Hytale module registers and serves its real command and contribution surface
/// through the guest module runtime. Only the host transport is faked: host-owned account
/// selection, account launch material injection, selected-file staging/export, launch previews,
/// process/Java probes and HTTP proxying stay behind that seam.</summary>
public sealed class HytaleGuestRuntimeTests
{
    private const string AccountId = "hytale:11111111-1111-4111-8111-111111111111";
    private const string ProfileId = "11111111-1111-4111-8111-111111111111";
    private const string SecretSentinel = "host-only-hytale-token-sentinel";

    [Fact]
    public async Task GuestRuntime_RegistersModuleGameShareAndCommandEffects()
    {
        using var temp = new TempRoot();
        var transport = new FakeGuestHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        runtime.ModuleId.Should().Be("hytale");
        runtime.Groups.Should().Contain(group => group.Name == "hytale" && group.Rank == 31);

        var snapshot = runtime.GetRegistrationSnapshot();
        snapshot.ModuleId.Should().Be("hytale");
        var game = snapshot.Games.Should().ContainSingle(item => item.Id == "eco:hytale").Subject;
        game.DisplayName.Should().Be("Hytale");
        game.OwnerPluginId.Should().Be("re.product.hytale");

        var product = snapshot.Plugins.Should().ContainSingle(plugin =>
            plugin.Id == "re.product.hytale").Subject;
        product.State.Should().Be(PluginState.Active);
        var commands = snapshot.Plugins.SelectMany(plugin => plugin.Commands).ToArray();
        commands.Select(command => command.Id.Value).Should().Contain([
            "re.product/hytale.status",
            "re.product/hytale.setup",
            "re.product/hytale.play",
            "re.product/hytale.install",
            "re.product/hytale.mirror.add",
            "re.product/hytale.mods.add",
            "re.product/hytale.mods.search",
            "re.product/hytale.instance.export",
            "re.product/hytale.instance.import",
            "re.product/hytale.instance.icon.set",
        ]);
        var export = commands.Should().ContainSingle(command =>
            command.Id.Value == "re.product/hytale.instance.export").Subject;
        var to = export.Params.Should().ContainSingle(parameter =>
            parameter.Name == "to").Subject;
        to.Control.Should().Be(ParamControl.File);
        to.Effect.Should().HaveFlag(ParamEffect.Write,
            "instance export writes a host-selected destination");
        var import = commands.Should().ContainSingle(command =>
            command.Id.Value == "re.product/hytale.instance.import").Subject;
        import.Params.Should().ContainSingle(parameter => parameter.Name == "path")
            .Which.Control.Should().Be(ParamControl.File);
        var addMod = commands.Should().ContainSingle(command =>
            command.Id.Value == "re.product/hytale.mods.add").Subject;
        addMod.Params.Should().ContainSingle(parameter => parameter.Name == "path")
            .Which.Control.Should().Be(ParamControl.File);
        var addMirror = commands.Should().ContainSingle(command =>
            command.Id.Value == "re.product/hytale.mirror.add").Subject;
        addMirror.Params.Should().ContainSingle(parameter => parameter.Name == "source")
            .Which.Control.Should().Be(ParamControl.File);
        var play = commands.Should().ContainSingle(command =>
            command.Id.Value == "re.product/hytale.play").Subject;
        play.Params.Should().ContainSingle(parameter => parameter.Name == "allow-launch")
            .Which.Effect.Should().HaveFlag(ParamEffect.Process);
        play.Params.Should().ContainSingle(parameter => parameter.Name == "online")
            .Which.Effect.Should().HaveFlag(ParamEffect.Process);

        var share = snapshot.ShareGames.Should().ContainSingle().Subject;
        share.GameId.Should().Be(HytaleGameStatus.EcosystemId);
        share.DisplayName.Should().Be("Hytale");
        share.PayloadContract.Should().NotBeNull();
        snapshot.ServerBrowsers.Should().BeEmpty();
        snapshot.NetplayGames.Should().BeEmpty();
        snapshot.UnsupportedContributions.Should().BeEmpty(
            "Hytale registers only the supported share-game contribution family");

        using var document = JsonDocument.Parse(runtime.GetRegistrationSnapshotJson());
        document.RootElement.GetProperty("shareGames")[0].GetProperty("gameId").GetString()
            .Should().Be("eco:hytale");
    }

    [Fact]
    public async Task GuestRuntime_StatusSetupAndPlayUseHostOwnedSeams()
    {
        using var temp = new TempRoot();
        var transport = AccountTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        var setup = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/hytale.setup",
                input = new
                {
                    name = "Player",
                    gameDirectory = temp.GameDir,
                    java = temp.JavaExecutable,
                },
            }, Json)));
        setup.GetProperty("succeeded").GetBoolean().Should().BeTrue(setup.GetRawText());
        var setupPayload = setup.GetProperty("payload");
        setupPayload.GetProperty("instanceId").GetString().Should().Be("default");
        setupPayload.GetProperty("profileId").GetString().Should().Be("player");
        setupPayload.GetProperty("gameDirectory").GetString().Should().Be(temp.GameDir);
        setupPayload.GetProperty("userDataDirectory").GetString().Should().StartWith(
            Path.Combine(temp.ProductData, "hytale", "instances", "default", "UserData"));
        setupPayload.GetProperty("javaExecutable").GetString().Should().Be(temp.JavaExecutable);

        var status = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/hytale.status","input":{}}"""));
        status.GetProperty("succeeded").GetBoolean().Should().BeTrue(status.GetRawText());
        var statusPayload = status.GetProperty("payload");
        statusPayload.GetProperty("clientInstalled").GetBoolean().Should().BeTrue();
        statusPayload.GetProperty("javaFound").GetBoolean().Should().BeTrue();
        statusPayload.GetProperty("running").GetBoolean().Should().BeFalse();
        statusPayload.GetProperty("instances").GetArrayLength().Should().Be(1);
        statusPayload.GetProperty("profiles").GetArrayLength().Should().Be(1);
        transport.Calls.Should().Contain(call => call.Operation == "process.query");
        transport.Calls.Should().Contain(call => call.Operation == "play-stats.running");

        var doctor = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/hytale.doctor","input":{}}"""));
        doctor.GetProperty("succeeded").GetBoolean().Should().BeTrue(doctor.GetRawText());
        doctor.GetProperty("payload").GetProperty("javaFound").GetBoolean().Should().BeTrue();
        doctor.GetProperty("payload").GetProperty("javaCompatible").GetBoolean().Should().BeTrue();
        transport.Calls.Should().Contain(call => call.Operation == "java.inspect");

        var offline = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/hytale.play","input":{"instance":"default","args":"-windowed"}}"""));
        offline.GetProperty("succeeded").GetBoolean().Should().BeTrue(offline.GetRawText());
        var offlinePayload = offline.GetProperty("payload");
        offlinePayload.GetProperty("preview").GetBoolean().Should().BeTrue();
        offlinePayload.GetProperty("online").GetBoolean().Should().BeFalse();
        offlinePayload.GetProperty("started").GetBoolean().Should().BeFalse();
        offline.GetRawText().Should().NotContain(HytaleLaunch.IdentityTokenPlaceholder);
        transport.Calls.Should().NotContain(call =>
            call.Operation == "launch.workflow.account-launch");

        var onlinePreview = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/hytale.play",
                input = new
                {
                    instance = "default",
                    online = true,
                    java = temp.JavaExecutable,
                },
            }, Json)));
        onlinePreview.GetProperty("succeeded").GetBoolean()
            .Should().BeTrue(onlinePreview.GetRawText());
        var onlinePayload = onlinePreview.GetProperty("payload");
        onlinePayload.GetProperty("preview").GetBoolean().Should().BeTrue();
        onlinePayload.GetProperty("online").GetBoolean().Should().BeTrue();
        onlinePayload.GetProperty("accountId").GetString().Should().Be(AccountId);
        onlinePreview.GetRawText().Should().Contain(HytaleLaunch.IdentityTokenPlaceholder);
        onlinePreview.GetRawText().Should().NotContain(SecretSentinel);
        var onlineRequest = LastCall(transport, "launch.workflow.launch");
        using (var document = JsonDocument.Parse(onlineRequest.Arguments))
        {
            var request = document.RootElement.GetProperty("request");
            request.GetProperty("offline").GetBoolean().Should().BeFalse();
            request.GetProperty("executable").GetString().Should().Be(temp.JavaExecutable);
            request.GetProperty("identity").GetProperty("id").GetString().Should().Be(AccountId);
        }
        transport.Calls.Should().NotContain(call =>
            call.Operation == "launch.workflow.account-launch",
            "a preview does not need account material");

        var launched = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/hytale.play",
                input = new
                {
                    instance = "default",
                    online = true,
                    allowLaunch = true,
                    java = temp.JavaExecutable,
                },
            }, Json)));
        launched.GetProperty("succeeded").GetBoolean().Should().BeTrue(launched.GetRawText());
        var launchedPayload = launched.GetProperty("payload");
        launchedPayload.GetProperty("preview").GetBoolean().Should().BeFalse();
        launchedPayload.GetProperty("started").GetBoolean().Should().BeTrue();
        launchedPayload.GetProperty("online").GetBoolean().Should().BeTrue();
        launchedPayload.GetProperty("accountId").GetString().Should().Be(AccountId);
        launched.GetRawText().Should().NotContain(SecretSentinel);
        transport.Calls.Should().NotContain(call =>
            call.Arguments.Contains(SecretSentinel, StringComparison.Ordinal));
        var accountLaunch = LastCall(transport, "launch.workflow.account-launch");
        using (var document = JsonDocument.Parse(accountLaunch.Arguments))
        {
            var materials = document.RootElement.GetProperty("materials");
            materials.GetProperty("accountId").GetString().Should().Be(AccountId);
            materials.GetProperty("capability").GetString()
                .Should().Be(HytaleAccounts.Capability);
            var placeholders = materials.GetProperty("placeholders");
            placeholders.GetProperty("identity-token").GetString()
                .Should().Be(HytaleLaunch.IdentityTokenPlaceholder);
            placeholders.GetProperty("session-token").GetString()
                .Should().Be(HytaleLaunch.SessionTokenPlaceholder);
            var request = document.RootElement.GetProperty("request");
            request.GetProperty("allowLaunch").GetBoolean().Should().BeTrue();
            request.GetProperty("offline").GetBoolean().Should().BeFalse();
            request.GetProperty("executable").GetString().Should().Be(temp.JavaExecutable);
            request.GetProperty("identity").GetProperty("id").GetString().Should().Be(AccountId);
        }
        var selected = transport.DecodeJson("account.session.selected");
        selected.Should().HaveCount(2,
            "the online preview and the online launch each resolve the selected capable account");
        selected.Should().OnlyContain(selection =>
            selection.GetProperty("capability").GetString() == HytaleAccounts.Capability
            && selection.GetProperty("preferredConsumerId").GetString()
                == HytaleAccounts.ConsumerId);
        transport.DecodeJson("gate.launch").Should().Contain(call =>
            call.GetProperty("gameId").GetString() == HytaleGameStatus.EcosystemId
            && call.GetProperty("instanceId").GetString() == "default");
    }

    [Fact]
    public async Task GuestRuntime_ModAddPackageExportImportAndCurseForgeUseHostSelectedFilesAndHttp()
    {
        using var temp = new TempRoot();
        var transport = AccountTransport();
        string? curseForgeUrl = null;
        var curseForgeHeaders = new List<string>();
        transport.On("http.request", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            curseForgeUrl = document.RootElement.GetProperty("url").GetString();
            foreach (var header in document.RootElement.GetProperty("headers").EnumerateArray())
                curseForgeHeaders.Add(header.GetProperty("name").GetString()!);
            var body = Encoding.UTF8.GetBytes("""{"data":[],"pagination":{"index":0,"pageSize":20,"resultCount":0,"totalCount":0}}""");
            return Reply(new
            {
                status = 200,
                headers = Array.Empty<object>(),
                bodyBase64 = Convert.ToBase64String(body),
                continuationId = (string?)null,
            });
        });
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/hytale.setup",
                input = new
                {
                    name = "Player",
                    gameDirectory = temp.GameDir,
                    java = temp.JavaExecutable,
                },
            }, Json))).GetProperty("succeeded").GetBoolean().Should().BeTrue();

        var modPath = Path.Combine(temp.UserSelected, "ExampleMod.jar");
        await File.WriteAllTextAsync(modPath, "mod-bytes");
        var added = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/hytale.mods.add",
                input = new { instance = "default", path = modPath, allowWrite = true },
            }, Json)));
        added.GetProperty("succeeded").GetBoolean().Should().BeTrue(added.GetRawText());
        var installedMod = Path.Combine(
            temp.ProductData, "hytale", "instances", "default", "UserData", "Mods",
            "ExampleMod.jar");
        File.Exists(installedMod).Should().BeTrue(
            "staging must preserve the original mod file name and extension");
        (await File.ReadAllTextAsync(installedMod)).Should().Be("mod-bytes");
        var stageRequest = transport.Decode<SelectedFileStageRequest>(
            "selected-file.stage-input").Should().ContainSingle().Subject;
        Path.GetFullPath(stageRequest.SourcePath).Should().Be(Path.GetFullPath(modPath));
        stageRequest.DestinationRoot.Should().StartWith(Path.GetFullPath(temp.ProductCache));

        var exportPath = Path.Combine(temp.UserSelected, "exported-game.zip");
        var exported = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/hytale.instance.export",
                input = new
                {
                    instance = "default",
                    to = exportPath,
                    mode = "game",
                    format = "zip",
                    allowWrite = true,
                },
            }, Json)));
        exported.GetProperty("succeeded").GetBoolean().Should().BeTrue(exported.GetRawText());
        exported.GetProperty("payload").GetProperty("destination").GetString()
            .Should().Be(exportPath);
        File.Exists(exportPath).Should().BeTrue();
        var exportRequest = transport.Decode<SelectedFileExportRequest>(
            "selected-file.export-output").Should().ContainSingle().Subject;
        Path.GetFullPath(exportRequest.DestinationPath).Should().Be(Path.GetFullPath(exportPath));
        exportRequest.SourcePath.Should().StartWith(Path.GetFullPath(temp.ProductCache));
        exportRequest.Replace.Should().BeTrue();
        File.Exists(exportRequest.SourcePath).Should().BeFalse(
            "the staged export file is cleaned up after the host copies it");

        var imported = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/hytale.instance.import",
                input = new
                {
                    path = exportPath,
                    name = "Restored",
                    allowWrite = true,
                },
            }, Json)));
        imported.GetProperty("succeeded").GetBoolean().Should().BeTrue(imported.GetRawText());
        imported.GetProperty("payload").GetProperty("registered").GetBoolean().Should().BeTrue();
        imported.GetProperty("payload").GetProperty("kind").GetString().Should().Be("game");
        transport.Decode<SelectedFileStageRequest>("selected-file.stage-input")
            .Should().HaveCount(2);
        transport.Decode<SelectedFileStageRequest>("selected-file.stage-input")
            .Select(request => Path.GetFullPath(request.SourcePath))
            .Should().Contain(Path.GetFullPath(exportPath));
        transport.StageRequests.Should().OnlyContain(request =>
            request.DestinationRoot.StartsWith(Path.GetFullPath(temp.ProductCache)));

        var parsed = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/hytale.mods.search","input":{"query":"voice","source":"curseforge"}}"""));
        parsed.GetProperty("succeeded").GetBoolean().Should().BeTrue(parsed.GetRawText());
        curseForgeUrl.Should().StartWith("https://api.curseforge.com/v1/mods/search");
        curseForgeUrl.Should().Contain("gameId=70216");
        curseForgeHeaders.Should().NotContain(header =>
            string.Equals(header, "x-api-key", StringComparison.OrdinalIgnoreCase),
            "the guest module must never send the host credential header itself");
        transport.Calls.Should().Contain(call => call.Operation == "http.request");
    }

    private static FakeGuestHostTransport AccountTransport()
    {
        var transport = new FakeGuestHostTransport();
        transport.On("process.query", _ => Reply(new ProcessQueryResult(false, [])));
        transport.On("play-stats.running", _ => Reply(Array.Empty<PlaySession>()));
        transport.On("play-stats.game", _ => Reply(null));
        transport.On("account.session.health", _ =>
            Reply(new AccountHealth(AccountHealthStates.Fresh, null, CanRefresh: true)));
        transport.On("java.inspect", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            var executable = document.RootElement.GetProperty("executable").GetString()!;
            return Reply(new JavaRuntimeInfo(
                executable, true, true, 25, "Java 25"));
        });
        transport.On("account.session.selected", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            var capability = document.RootElement.GetProperty("capability").GetString();
            var consumer = document.RootElement.GetProperty("preferredConsumerId").GetString();
            return Reply(capability == HytaleAccounts.Capability
                && consumer == HytaleAccounts.ConsumerId
                ? Account()
                : null);
        });
        transport.On("account.session.supports", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            var capability = document.RootElement.GetProperty("capability").GetString();
            return Reply(capability == HytaleAccounts.Capability);
        });
        transport.On("account.binding", _ => Reply(null));
        transport.On("gate.launch", _ => Reply(new LaunchGateDecision(true)));
        transport.On("selected-file.stage-input", arguments =>
        {
            var request = JsonSerializer.Deserialize<SelectedFileStageRequest>(
                arguments, Json)!;
            Directory.CreateDirectory(request.DestinationRoot);
            var bytes = File.ReadAllBytes(request.SourcePath);
            var path = Path.Combine(
                Path.GetFullPath(request.DestinationRoot),
                ".selected-file-stage-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(path, bytes);
            return Reply(new
            {
                path,
                bytes = bytes.LongLength,
                sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            });
        });
        transport.On("selected-file.export-output", arguments =>
        {
            var request = JsonSerializer.Deserialize<SelectedFileExportRequest>(
                arguments, Json)!;
            var bytes = File.ReadAllBytes(Path.GetFullPath(request.SourcePath));
            var destination = Path.GetFullPath(request.DestinationPath);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllBytes(destination, bytes);
            return Reply(new { path = destination, bytes = bytes.LongLength });
        });
        transport.On("launch.workflow.launch", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            var request = document.RootElement.GetProperty("request");
            var offline = request.GetProperty("offline").GetBoolean();
            var subjectId = request.GetProperty("target").GetProperty("subject").GetString()!;
            var argumentsList = new List<string>
            {
                "--auth-mode",
                offline ? "offline" : "authenticated",
            };
            if (!offline)
            {
                argumentsList.AddRange([
                    "--identity-token", HytaleLaunch.IdentityTokenPlaceholder,
                    "--session-token", HytaleLaunch.SessionTokenPlaceholder,
                ]);
            }

            return Reply(PreviewResult(subjectId, argumentsList, offline));
        });
        transport.On("launch.workflow.account-launch", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            var request = document.RootElement.GetProperty("request");
            var subjectId = request.GetProperty("target").GetProperty("subject").GetString()!;
            var started = StartedResult(subjectId, online: true);
            return Reply(new AccountLaunchResult(
                started,
                new Dictionary<string, string>(StringComparer.Ordinal)));
        });
        return transport;
    }

    private static Account Account() => new()
    {
        Id = AccountId,
        Provider = HytaleAccounts.ProviderId,
        Username = "Steve",
        ProfileId = ProfileId,
        Profiles = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["hytale:uuid"] = ProfileId,
            ["hytale:name"] = "Steve",
        },
    };

    private static ApplicationLaunchResult PreviewResult(
        string subjectId,
        IReadOnlyList<string> arguments,
        bool offline)
    {
        var source = new PluginId("eco.hytale");
        var subject = new EntityRef(HytalePlugin.Kind, subjectId);
        var description = new LaunchDescription(
            HytaleLayout.ClientExecutable(Path.Combine(Path.GetTempPath(), "hytale")),
            arguments,
            Path.Combine(Path.GetTempPath(), "hytale"),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, SecretRef>(StringComparer.Ordinal),
            ProcessOwnership.Platform,
            offline ? HytaleLaunch.OfflineCaveat : HytaleLaunch.OnlineCaveat);
        return new ApplicationLaunchResult(
            source,
            subject,
            Approved: false,
            Started: false,
            Successful: false,
            ExitCode: null,
            Error: null,
            Consent: "Preview consent",
            Caveat: offline ? HytaleLaunch.OfflineCaveat : HytaleLaunch.OnlineCaveat,
            Recovered: [])
        {
            Preview = new LaunchPreview(
                source,
                subject,
                description,
                Array.Empty<Effect>(),
                "Preview consent",
                description.Caveat),
        };
    }

    private static ApplicationLaunchResult StartedResult(string subjectId, bool online)
    {
        var preview = PreviewResult(subjectId, [], !online);
        return preview with
        {
            Approved = true,
            Started = true,
            Successful = true,
            ExitCode = 0,
            Consent = "Approved",
        };
    }

    private static HostCall LastCall(
        FakeGuestHostTransport transport,
        string operation) =>
        transport.Calls.Last(call => call.Operation == operation);

    private static GuestBootstrapConfig Config(TempRoot temp)
    {
        var moduleDir = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(AppContext.BaseDirectory));
        return new GuestBootstrapConfig
        {
            ModuleId = "hytale",
            ModulePath = moduleDir,
            Assembly = "Re.Module.Hytale.dll",
            Entry = "Re.Module.Hytale.HytaleModule",
            StateRoot = temp.StateRoot,
            CacheRoot = temp.CacheRoot,
            ModuleOptions = new GuestModuleOptionsSnapshot
            {
                MachineReadable = true,
                PromptBridge = false,
                IsDaemon = false,
                Configuration = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["RL_HYTALE_ROOT"] = temp.OfficialRoot,
                    ["RL_HYTALE_GAME_DIR"] = temp.GameDir,
                    ["RL_HYTALE_JAVA"] = temp.JavaExecutable,
                },
                DeclaredSettings =
                [
                    "RL_HYTALE_ROOT",
                    "RL_HYTALE_GAME_DIR",
                    "RL_HYTALE_USER_DATA",
                    "RL_HYTALE_JAVA",
                    "RL_HYTALE_CURSEFORGE_KEY",
                ],
            },
            Platform = new GuestPlatformSnapshot
            {
                IsWindows = OperatingSystem.IsWindows(),
                IsLinux = OperatingSystem.IsLinux(),
                SpecialFolders = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [nameof(Environment.SpecialFolder.UserProfile)] = temp.Home,
                    [nameof(Environment.SpecialFolder.LocalApplicationData)] = temp.LocalAppData,
                    [nameof(Environment.SpecialFolder.ApplicationData)] = temp.AppData,
                    [nameof(Environment.SpecialFolder.MyPictures)] = temp.Pictures,
                },
                EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["HOME"] = temp.Home,
                    ["XDG_DATA_HOME"] = temp.XdgData,
                },
                UserName = "hytale-tester",
            },
            Paths = new GuestPathsSnapshot
            {
                Home = temp.Home,
                DataHome = temp.XdgData,
                ConfigHome = temp.ConfigHome,
                CacheHome = temp.CacheRoot,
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
                Data = temp.ProductData,
                Config = temp.ProductConfig,
                Cache = temp.ProductCache,
                RuntimeRoot = temp.ProductRun,
            },
            Workspace = new GuestWorkspaceSnapshot
            {
                Root = temp.Workspace,
                StoreRoot = temp.Store,
            },
            AvailableServices =
            [
                "process-query",
                "process-sessions",
                "play-stats",
                "game-launch-gate",
                "launch-workflow",
                "account-launch-workflow",
                "account.directory",
                "account.session-broker",
                "selected-file",
                "java-runtime-probe",
                "import-staging",
                "settings",
            ],
            Origin = new GuestOriginSnapshot
            {
                ManifestVersion = "0.1.0-pre",
                SchemaVersion = 5,
                GenerationId = "hytale-guest-test",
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
            JsonSerializer.SerializeToElement(value, value?.GetType() ?? typeof(object), Json)));

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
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

        public IReadOnlyList<SelectedFileStageRequest> StageRequests
        {
            get
            {
                var requests = new List<SelectedFileStageRequest>();
                foreach (var call in Calls.Where(call =>
                             call.Operation == "selected-file.stage-input"))
                {
                    var value = JsonSerializer.Deserialize<SelectedFileStageRequest>(
                        call.Arguments, Json);
                    if (value is not null)
                        requests.Add(value);
                }
                return requests;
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

        public IReadOnlyList<JsonElement> DecodeJson(string operation)
        {
            var results = new List<JsonElement>();
            foreach (var call in Calls.Where(call => call.Operation == operation))
            {
                using var document = JsonDocument.Parse(call.Arguments);
                results.Add(document.RootElement.Clone());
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
                "re-hytale-guest-runtime-tests",
                Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(Root);
            ProductData = Path.Combine(Root, "product-data");
            StateRoot = Path.Combine(ProductData, "module-state", "hytale");
            ProductConfig = Path.Combine(Root, "product-config");
            ProductCache = Path.Combine(Root, "product-cache");
            CacheRoot = Path.Combine(ProductCache, "module-cache", "hytale");
            ProductRun = Path.Combine(Root, "product-run");
            Workspace = Path.Combine(Root, "workspace");
            Store = Path.Combine(Workspace, "store");
            Home = Path.Combine(Root, "home");
            XdgData = Path.Combine(Root, "xdg-data");
            ConfigHome = Path.Combine(Root, "config-home");
            LocalAppData = Path.Combine(Root, "local-app-data");
            AppData = Path.Combine(Root, "app-data");
            Pictures = Path.Combine(Root, "pictures");
            UserSelected = Path.Combine(Root, "selected");
            GameDir = Path.Combine(Root, "game");
            JavaHome = Path.Combine(Root, "jre");
            JavaExecutable = HytaleLayout.JavaIn(JavaHome);
            OfficialRoot = Path.Combine(ProductData, "hytale", "official");
            foreach (var directory in new[]
                     {
                         ProductData, StateRoot, ProductConfig, ProductCache, CacheRoot,
                         ProductRun, Workspace, Store, Home, XdgData, ConfigHome,
                         LocalAppData, AppData, Pictures, UserSelected, GameDir,
                         JavaHome, OfficialRoot,
                     })
            {
                Directory.CreateDirectory(directory);
            }

            TestTree.Client(GameDir);
            TestTree.Java(JavaHome);
        }

        public string Root { get; }
        public string ProductData { get; }
        public string StateRoot { get; }
        public string ProductConfig { get; }
        public string ProductCache { get; }
        public string CacheRoot { get; }
        public string ProductRun { get; }
        public string Workspace { get; }
        public string Store { get; }
        public string Home { get; }
        public string XdgData { get; }
        public string ConfigHome { get; }
        public string LocalAppData { get; }
        public string AppData { get; }
        public string Pictures { get; }
        public string UserSelected { get; }
        public string GameDir { get; }
        public string JavaHome { get; }
        public string JavaExecutable { get; }
        public string OfficialRoot { get; }

        public void Dispose()
        {
            try
            {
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
