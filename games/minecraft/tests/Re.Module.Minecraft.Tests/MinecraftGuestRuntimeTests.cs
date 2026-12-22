using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Launching;
using Re.Contracts.Commands;
using Re.Eco.Minecraft;
using Re.GameKit;
using Re.Kernel.Contracts;
using Re.Module.Sdk;
using Re.Product;
using Re.Sandbox.Guest;
using Re.Vocab.Core;

namespace Re.Module.Minecraft.Tests;

/// <summary>The built Minecraft module registers and serves its real command and contribution
/// surface through the guest module runtime. Only the host transport is faked: account selection,
/// host-owned account launch material injection, selected-file staging/export, launch and HTTP
/// proxying stay behind that seam while all module/cache/state work runs inside the granted roots.</summary>
public sealed class MinecraftGuestRuntimeTests
{
    private const string AccountId = "alternate:alex";
    private const string ProfileId = "00112233-4455-6677-8899-aabbccddeeff";
    private const string Placeholder = "${re_minecraft_access_token}";
    private const string SecretSentinel = "host-only-token-sentinel";

    [Fact]
    public async Task GuestRuntime_RegistersModuleGameCommandsContributionsAndAttachments()
    {
        using var temp = new TempRoot();
        var transport = new FakeGuestHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        runtime.ModuleId.Should().Be("minecraft");
        runtime.Groups.Should().Contain(group => group.Name == "minecraft" && group.Rank == 20);

        var snapshot = runtime.GetRegistrationSnapshot();
        snapshot.ModuleId.Should().Be("minecraft");
        var game = snapshot.Games.Should().ContainSingle(item => item.Id == "eco:minecraft").Subject;
        game.DisplayName.Should().Be("Minecraft");
        game.OwnerPluginId.Should().Be("re.product.minecraft");

        var product = snapshot.Plugins.Should().ContainSingle(plugin =>
            plugin.Id == "re.product.minecraft").Subject;
        product.State.Should().Be(PluginState.Active);
        var commands = snapshot.Plugins.SelectMany(plugin => plugin.Commands).ToArray();
        commands.Select(command => command.Id.Value)
            .Should().Contain([
                "re.product/minecraft.status",
                "re.product/minecraft.instance.list",
                "re.product/minecraft.instance.launch",
                "re.product/minecraft.world.export",
                "re.product/minecraft.world.import",
                "re.product/minecraft.pack.inspect",
                "re.product/minecraft.pack.export",
                "re.product/minecraft.instance.export",
                "re.product/minecraft.component.add-local",
            ]);
        foreach (var route in new[]
                 {
                     "re.product/minecraft.world.export",
                     "re.product/minecraft.pack.export",
                     "re.product/minecraft.instance.export",
                 })
        {
            var command = commands.Should().ContainSingle(item =>
                item.Id.Value == route).Subject;
            var file = command.Params.Should().ContainSingle(parameter =>
                parameter.Name == "file").Subject;
            file.Control.Should().Be(ParamControl.File);
            file.Effect.Should().HaveFlag(ParamEffect.Write,
                $"{route} exports to a host-selected destination");
        }
        commands.Should().ContainSingle(command =>
                command.Id.Value == "re.product/minecraft.component.add-local")
            .Which.Params.Should().ContainSingle(parameter => parameter.Name == "path")
            .Which.Control.Should().Be(ParamControl.File);

        var share = snapshot.ShareGames.Should().ContainSingle().Subject;
        share.GameId.Should().Be(MinecraftShareGame.GameIdentifier);
        share.DisplayName.Should().Be("Minecraft");
        share.PayloadContract.Should().NotBeNull();
        var browser = snapshot.ServerBrowsers.Should().ContainSingle().Subject;
        browser.GameId.Should().Be(MinecraftPlugin.EcosystemId);
        browser.SupportsJoin.Should().BeTrue();
        var netplay = snapshot.NetplayGames.Should().ContainSingle().Subject;
        netplay.GameId.Should().Be(MinecraftNetplayGame.Id);

        snapshot.Attachments.Should().ContainEquivalentOf(
            new GuestAttachmentSummary(
                snapshot.Attachments.Should().ContainSingle(item =>
                    item.Kind == GuestAttachmentKinds.ServerBrowser).Subject.Index,
                "re.product.minecraft",
                GuestAttachmentKinds.ServerBrowser,
                MinecraftPlugin.EcosystemId));
        snapshot.Attachments.Should().ContainEquivalentOf(
            new GuestAttachmentSummary(
                snapshot.Attachments.Should().ContainSingle(item =>
                    item.Kind == GuestAttachmentKinds.NetplayGame).Subject.Index,
                "re.product.minecraft",
                GuestAttachmentKinds.NetplayGame,
                MinecraftNetplayGame.Id));
        snapshot.UnsupportedContributions.Should().BeEmpty(
            "Minecraft registers no unsupported guest contribution families");

        using var document = JsonDocument.Parse(runtime.GetRegistrationSnapshotJson());
        document.RootElement.GetProperty("shareGames")[0].GetProperty("gameId").GetString()
            .Should().Be("eco:minecraft");
        document.RootElement.GetProperty("serverBrowsers")[0].GetProperty("gameId").GetString()
            .Should().Be("eco:minecraft");
        document.RootElement.GetProperty("netplayGames")[0].GetProperty("gameId").GetString()
            .Should().Be("minecraft");
    }

    [Fact]
    public async Task GuestRuntime_StatusInstancesShareServerBrowserAndNetplayWork()
    {
        using var temp = new TempRoot();
        var transport = AccountTransport(temp);
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        await CreateInstanceAsync(runtime, "Demo");

        var status = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/minecraft.status","input":{}}"""));
        status.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        var statusPayload = status.GetProperty("payload");
        statusPayload.GetProperty("instanceCount").GetInt32().Should().Be(1);
        statusPayload.GetProperty("instance").GetProperty("name").GetString().Should().Be("Demo");
        statusPayload.GetProperty("dataDir").GetString()
            .Should().Be(Path.Combine(temp.StateParent, "minecraft"),
                "state lives under <ProductPaths.Data>/minecraft");
        transport.Calls.Should().Contain(call => call.Operation == "account.selected");

        var listed = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/minecraft.instance.list","input":{}}"""));
        listed.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        listed.GetProperty("payload").GetProperty("instances").GetArrayLength().Should().Be(1);

        var targets = SuccessValue(await runtime.InvokeShareListTargetsJsonAsync(
            """{"index":0,"gameId":"eco:minecraft"}"""));
        targets.GetArrayLength().Should().Be(1);
        targets[0].GetProperty("id").GetString().Should().Be("demo");

        var servers = SuccessValue(await runtime.InvokeServerBrowserListJsonAsync(
            """
            {"index":0,"gameId":"eco:minecraft",
             "query":{"search":null,"favoritesOnly":false,"limit":100}}
            """));
        servers.GetProperty("servers").GetArrayLength().Should().Be(0);

        var join = GuestHostReplyCodec.Parse(await runtime.InvokeServerBrowserResolveJoinJsonAsync(
            """
            {"index":0,"gameId":"eco:minecraft",
             "request":{"gameId":"eco:minecraft","serverId":"mc.example.test"}}
            """));
        join.Ok.Should().BeFalse();
        join.ErrorCode.Should().Be(ServerBrowserErrorCodes.JoinUnknown);

        var netplay = SuccessValue(await runtime.InvokeNetplayLaunchJoinJsonAsync(
            """
            {"index":0,"gameId":"minecraft","instance":"missing","host":"127.0.0.1","port":25565}
            """));
        netplay.GetProperty("started").GetBoolean().Should().BeFalse();
        netplay.GetProperty("error").GetString().Should().Contain("does not exist");
    }

    [Fact]
    public async Task GuestRuntime_OnlineLaunchAcquiresMaterialThroughHostAndKeepsPlaceholder()
    {
        using var temp = new TempRoot();
        var transport = AccountTransport(temp);
        var observedIdentities = new List<string>();
        var observedPlaceholders = new List<string>();
        transport.On("launch.workflow.account-launch", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            var materials = document.RootElement.GetProperty("materials");
            var placeholders = materials.GetProperty("placeholders");
            placeholders.GetProperty("access-token").GetString().Should().Be(Placeholder);
            observedPlaceholders.Add(placeholders.GetProperty("access-token").GetString()!);
            materials.GetProperty("accountId").GetString().Should().Be(AccountId);
            materials.GetProperty("capability").GetString().Should().Be("minecraft:game-session");
            var request = document.RootElement.GetProperty("request");
            var identity = request.GetProperty("identity").GetProperty("id").GetString()!;
            observedIdentities.Add(identity);
            request.TryGetProperty("allowLaunch", out var allow)
                .Should().BeTrue();
            allow.GetBoolean().Should().BeFalse();
            return Reply(AccountLaunchPreview());
        });
        transport.On("launch.workflow.launch", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            var request = document.RootElement.GetProperty("request");
            request.GetProperty("offline").GetBoolean().Should().BeTrue();
            var identity = request.GetProperty("identity").GetProperty("id").GetString()!;
            return identity.StartsWith("demo|", StringComparison.Ordinal)
                ? Reply(PreviewResult(
                    new PluginId("eco.minecraft"),
                    "eco:minecraft",
                    "demo",
                    ["--demo", "--username", "Player"]))
                : Reply(PreviewResult(
                    new PluginId("eco.minecraft"),
                    "eco:minecraft",
                    "demo",
                    ["--username", "Alex", "--accessToken", "0", "--userType", "legacy"]));
        });
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        await CreateInstanceAsync(runtime, "Demo");

        var online = await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/minecraft.instance.launch","input":{"instance":"Demo"}}""");
        online.Should().Contain(Placeholder);
        online.Should().NotContain(SecretSentinel);
        var onlineValue = SuccessValue(online);
        onlineValue.GetProperty("succeeded").GetBoolean().Should().BeTrue(onlineValue.GetRawText());
        onlineValue.GetProperty("fields").EnumerateArray()
            .Should().Contain(field =>
                field.GetProperty("label").GetString() == "Mode"
                && field.GetProperty("value").GetString() == "online session");
        observedIdentities.Should().Contain(identity => identity.EndsWith("|custom", StringComparison.Ordinal));
        observedPlaceholders.Should().OnlyContain(item => item == Placeholder,
            "the guest sends only the placeholder, never the token value");
        transport.Calls.Should().NotContain(call =>
            call.Arguments.Contains(SecretSentinel, StringComparison.Ordinal));

        var demo = await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/minecraft.instance.launch","input":{"instance":"Demo","demo":true}}""");
        var demoValue = SuccessValue(demo);
        demoValue.GetProperty("succeeded").GetBoolean().Should().BeTrue(demoValue.GetRawText());
        demoValue.GetProperty("fields").EnumerateArray()
            .Should().Contain(field =>
                field.GetProperty("label").GetString() == "Mode"
                && field.GetProperty("value").GetString() == "official demo");
        demo.Should().Contain("--demo");
        transport.Calls.Count(call => call.Operation == "launch.workflow.account-launch")
            .Should().Be(2, "the probe and the actual preview each use the host launch binding");

        var offline = await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/minecraft.instance.launch","input":{"instance":"Demo","offline":true}}""");
        var offlineValue = SuccessValue(offline);
        offlineValue.GetProperty("succeeded").GetBoolean().Should().BeTrue(offlineValue.GetRawText());
        offlineValue.GetProperty("fields").EnumerateArray()
            .Should().Contain(field =>
                field.GetProperty("label").GetString() == "Mode"
                && field.GetProperty("value").GetString() == "offline identity");
        offline.Should().NotContain(Placeholder);
        transport.Calls.Count(call => call.Operation == "launch.workflow.account-launch")
            .Should().Be(2, "an offline preview does not acquire online session material");
    }

    [Fact]
    public async Task GuestRuntime_SelectedFileStagingCoversImportsExportsAndLocalJars()
    {
        using var temp = new TempRoot();
        var transport = SelectedFileTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        await CreateInstanceAsync(runtime, "Demo");
        var storage = Path.Combine(temp.Workspace, "world", "eco.minecraft", "instance", "demo");
        Directory.CreateDirectory(Path.Combine(storage, "saves", "Alpha", "region"));
        await File.WriteAllTextAsync(Path.Combine(storage, "saves", "Alpha", "level.dat"), "level");
        await File.WriteAllTextAsync(
            Path.Combine(storage, "saves", "Alpha", "region", "r.0.0.mca"), "region");

        var exportZip = Path.Combine(temp.UserSelected, "Alpha.zip");
        var exported = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/minecraft.world.export",
                input = new { world = "Alpha", file = exportZip },
            })));
        exported.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        File.Exists(exportZip).Should().BeTrue();
        var exportCall = transport.Decode<SelectedFileExportRequest>(
            "selected-file.export-output").Should().ContainSingle().Subject;
        exportCall.SourcePath.Should().StartWith(Path.GetFullPath(temp.CacheRoot));
        Path.GetFullPath(exportCall.DestinationPath).Should().Be(Path.GetFullPath(exportZip));
        File.Exists(exportCall.SourcePath).Should().BeFalse(
            "the staged export file is cleaned up after the host copies it");

        var imported = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/minecraft.world.import",
                input = new { file = exportZip, name = "Imported" },
            })));
        imported.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        Directory.Exists(Path.Combine(storage, "saves", "Imported")).Should().BeTrue();
        var stageCall = transport.Decode<SelectedFileStageRequest>(
            "selected-file.stage-input").Should().ContainSingle().Subject;
        Path.GetFullPath(stageCall.SourcePath).Should().Be(Path.GetFullPath(exportZip));
        stageCall.DestinationRoot.Should().StartWith(Path.GetFullPath(temp.CacheRoot));

        var packPath = Path.Combine(temp.UserSelected, "demo.mrpack");
        using (var archive = ZipFile.Open(packPath, ZipArchiveMode.Create))
        {
            await using var writer = new StreamWriter(
                archive.CreateEntry("modrinth.index.json").Open());
            await writer.WriteAsync("""
                {
                  "formatVersion": 1,
                  "game": "minecraft",
                  "versionId": "1.0",
                  "name": "Guest Pack",
                  "files": [],
                  "dependencies": { "minecraft": "1.20.1" }
                }
                """);
        }
        var inspected = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/minecraft.pack.inspect",
                input = new { file = packPath },
            })));
        inspected.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        inspected.GetProperty("payload").GetProperty("format").GetString().Should().Be("mrpack");
        inspected.GetProperty("payload").GetProperty("name").GetString().Should().Be("Guest Pack");

        var jarPath = Path.Combine(temp.UserSelected, "LegacyPatch.jar");
        using (var archive = ZipFile.Open(jarPath, ZipArchiveMode.Create))
        {
            await using var entry = archive.CreateEntry("patch.txt").Open();
            entry.WriteByte(1);
        }
        var added = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/minecraft.component.add-local",
                input = new { path = jarPath, name = "LegacyPatch" },
            })));
        added.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        File.Exists(Path.Combine(storage, "patches", "local.patch.txt")).Should().BeFalse();
        Directory.EnumerateFiles(Path.Combine(storage, "patches"), "*.jar").Should().ContainSingle();

        var instanceZip = Path.Combine(temp.UserSelected, "Demo.zip");
        var instanceExported = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/minecraft.instance.export",
                input = new { instance = "Demo", file = instanceZip },
            })));
        instanceExported.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        File.Exists(instanceZip).Should().BeTrue();

        transport.Decode<SelectedFileStageRequest>("selected-file.stage-input")
            .Should().HaveCount(3);
        transport.Decode<SelectedFileExportRequest>("selected-file.export-output")
            .Should().HaveCount(2);
        transport.StageRequests.Should().Contain(request =>
            Path.GetFullPath(request.SourcePath) == Path.GetFullPath(jarPath));
    }

    [Fact]
    public async Task GuestRuntime_CurseForgeSearchUsesHostProxiedHttpWithoutGuestSecretHeader()
    {
        using var temp = new TempRoot();
        var transport = new FakeGuestHostTransport();
        string? searchedUrl = null;
        var requestHeaders = new List<string>();
        transport.On("http.request", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            searchedUrl = document.RootElement.GetProperty("url").GetString();
            foreach (var header in document.RootElement.GetProperty("headers").EnumerateArray())
                requestHeaders.Add(header.GetProperty("name").GetString()!);
            var body = Encoding.UTF8.GetBytes("""{"data":[]}""");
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

        var reply = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """
            {"commandId":"re.product/minecraft.pack.search",
             "values":{"query":"better","provider":"curseforge","allow-sources":"all"}}
            """));

        reply.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        searchedUrl.Should().NotBeNull();
        searchedUrl.Should().StartWith("https://api.curseforge.com/v1/mods/search");
        requestHeaders.Should().NotContain(header =>
            string.Equals(header, "x-api-key", StringComparison.OrdinalIgnoreCase),
            "the host credential grant injects the admitted header after the guest request");
        transport.Calls.Should().Contain(call => call.Operation == "http.request");
    }

    private static FakeGuestHostTransport AccountTransport(TempRoot temp)
    {
        var account = Account();
        var transport = new FakeGuestHostTransport();
        transport.On("account.selected", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            var consumer = document.RootElement.GetProperty("consumerId").GetString();
            return Reply(consumer is "minecraft" or "default" ? account : null);
        });
        transport.On("account.list", _ => Reply(new[] { account }));
        transport.On("account.resolve", _ => Reply(account));
        transport.On("account.get", _ => Reply(account));
        transport.On("account.session.supports", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            var capability = document.RootElement.GetProperty("capability").GetString();
            return Reply(capability is "minecraft:java-session" or "minecraft:game-session");
        });
        transport.On("account.session.health", _ =>
            Reply(new AccountHealth(AccountHealthStates.Fresh, null, CanRefresh: true)));
        return transport;
    }

    private static FakeGuestHostTransport SelectedFileTransport()
    {
        var transport = new FakeGuestHostTransport();
        transport.On("selected-file.stage-input", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            var request = document.RootElement;
            var source = request.GetProperty("sourcePath").GetString()!;
            var destinationRoot = request.GetProperty("destinationRoot").GetString()!;
            Directory.CreateDirectory(destinationRoot);
            var bytes = File.ReadAllBytes(source);
            var path = Path.Combine(
                Path.GetFullPath(destinationRoot),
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
            using var document = JsonDocument.Parse(arguments);
            var request = document.RootElement;
            var source = request.GetProperty("sourcePath").GetString()!;
            var destination = request.GetProperty("destinationPath").GetString()!;
            var replace = request.GetProperty("replace").GetBoolean();
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (File.Exists(destination) && !replace)
                throw new IOException("destination exists");
            var bytes = File.ReadAllBytes(source);
            File.WriteAllBytes(destination, bytes);
            return Reply(new { path = destination, bytes = bytes.LongLength });
        });
        return transport;
    }

    private static async Task CreateInstanceAsync(GuestModuleRuntime runtime, string name)
    {
        var created = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/minecraft.instance.create",
                input = new { name, version = "1.20.1" },
            })));
        created.GetProperty("succeeded").GetBoolean().Should().BeTrue(created.GetRawText());
    }

    private static Account Account() => new()
    {
        Id = AccountId,
        Provider = "alternate",
        Username = "Alex",
        ProfileId = ProfileId,
        Profiles = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["minecraft:java"] = ProfileId,
        },
    };

    private static AccountLaunchResult AccountLaunchPreview() =>
        new(
            PreviewResult(
                new PluginId("eco.minecraft"),
                MinecraftPlugin.Kind,
                "demo",
                [
                    "--username", "Alex",
                    "--uuid", ProfileId,
                    "--accessToken", Placeholder,
                    "--userType", "custom",
                    "--demo",
                ]),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["username"] = "Alex",
                ["uuid"] = ProfileId,
                ["user-type"] = "custom",
            });

    private static ApplicationLaunchResult PreviewResult(
        PluginId source,
        string subjectKind,
        string subjectId,
        IReadOnlyList<string> arguments)
    {
        var subject = new EntityRef(subjectKind, subjectId);
        var description = new LaunchDescription(
            "/usr/bin/java",
            arguments,
            "/tmp/demo",
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, SecretRef>(StringComparer.Ordinal),
            ProcessOwnership.Platform,
            "preview");
        return new ApplicationLaunchResult(
            source,
            subject,
            Approved: false,
            Started: false,
            Successful: false,
            ExitCode: null,
            Error: null,
            Consent: "Preview consent",
            Caveat: "preview",
            Recovered: [])
        {
            Preview = new LaunchPreview(
                source,
                subject,
                description,
                Array.Empty<Effect>(),
                "Preview consent",
                "preview"),
        };
    }

    private static GuestBootstrapConfig Config(TempRoot temp)
    {
        var moduleDir = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(AppContext.BaseDirectory));
        Directory.CreateDirectory(temp.StateRoot);
        Directory.CreateDirectory(temp.CacheRoot);
        Directory.CreateDirectory(temp.UserSelected);
        return new GuestBootstrapConfig
        {
            ModuleId = "minecraft",
            ModulePath = moduleDir,
            Assembly = "Re.Module.Minecraft.dll",
            Entry = "Re.Module.Minecraft.MinecraftModule",
            StateRoot = temp.StateRoot,
            CacheRoot = temp.CacheRoot,
            ModuleOptions = new GuestModuleOptionsSnapshot
            {
                MachineReadable = true,
                PromptBridge = false,
                IsDaemon = false,
                Configuration = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["RL_PRISM_INSTANCES"] = temp.PrismInstances,
                },
                DeclaredSettings = ["RELIB_CURSEFORGE_API_KEY", "RL_PRISM_INSTANCES"],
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
                UserName = "minecraft-tester",
            },
            Paths = new GuestPathsSnapshot
            {
                Home = temp.Home,
                DataHome = Path.Combine(temp.Root, "user-data"),
                ConfigHome = Path.Combine(temp.Root, "config-home"),
                CacheHome = temp.CacheParent,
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
            Workspace = new GuestWorkspaceSnapshot
            {
                Root = temp.Workspace,
                StoreRoot = temp.Store,
            },
            AvailableServices =
            [
                "account.directory",
                "account.session-broker",
                "account-launch-workflow",
                "launch-workflow",
                "reconciliation-workflow",
                "selected-file",
            ],
            Origin = new GuestOriginSnapshot
            {
                ManifestVersion = "0.1.0-pre",
                SchemaVersion = 5,
                GenerationId = "minecraft-guest-test",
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
            JsonSerializer.SerializeToElement(value, value?.GetType() ?? typeof(object), JsonOptions)));

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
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
                        call.Arguments, JsonOptions);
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
                var value = JsonSerializer.Deserialize<T>(call.Arguments, JsonOptions);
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
                "re-minecraft-guest-runtime-tests",
                Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(Root);
            ProductData = Path.Combine(Root, "product-data");
            StateParent = Path.Combine(ProductData, "module-state");
            StateRoot = Path.Combine(StateParent, "minecraft");
            CacheParent = Path.Combine(Root, "product-cache", "module-cache");
            CacheRoot = Path.Combine(CacheParent, "minecraft");
            Workspace = Path.Combine(Root, "workspace");
            Store = Path.Combine(Workspace, "store");
            Home = Path.Combine(Root, "home");
            UserSelected = Path.Combine(Root, "selected");
            PrismInstances = Path.Combine(Root, "prism");
            Directory.CreateDirectory(Home);
            Directory.CreateDirectory(Workspace);
            Directory.CreateDirectory(Store);
            Directory.CreateDirectory(UserSelected);
            Directory.CreateDirectory(PrismInstances);
        }

        public string Root { get; }
        public string ProductData { get; }
        public string StateParent { get; }
        public string StateRoot { get; }
        public string CacheParent { get; }
        public string CacheRoot { get; }
        public string Workspace { get; }
        public string Store { get; }
        public string Home { get; }
        public string UserSelected { get; }
        public string PrismInstances { get; }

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
