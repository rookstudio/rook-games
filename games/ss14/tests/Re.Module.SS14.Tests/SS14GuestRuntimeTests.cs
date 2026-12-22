using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Re.Abi;
using Re.Accounts;
using Re.Application.Launching;
using Re.Contracts.Commands;
using Re.Eco.SS14;
using Re.Kernel.Contracts;
using Re.Module.Sdk;
using Re.Module.SS14;
using Re.Platform;
using Re.Product;
using Re.Sandbox.Guest;
using Re.Vocab.Core;

namespace Re.Module.SS14.Tests;

/// <summary>The built SS14 module registers and serves its real command and contribution surface
/// through the guest module runtime. Only the host transport is faked: account selection, health,
/// account material injection, process queries, launch previews and HTTP proxying stay behind that
/// seam while state, content and launch planning run inside the granted roots.</summary>
public sealed class SS14GuestRuntimeTests
{
    private const string AccountId = "ss14:11111111-1111-4111-8111-111111111111";
    private const string UserId = "11111111-1111-4111-8111-111111111111";
    private const string SecretSentinel = "host-only-ss14-token-sentinel";

    [Fact]
    public async Task GuestRuntime_RegistersModuleGameShareServerBrowserNetplayAndCommands()
    {
        using var temp = new TempRoot();
        var transport = new FakeGuestHostTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        runtime.ModuleId.Should().Be("ss14");
        runtime.Groups.Should().Contain(group => group.Name == "ss14" && group.Rank == 22);

        var snapshot = runtime.GetRegistrationSnapshot();
        snapshot.ModuleId.Should().Be("ss14");
        var game = snapshot.Games.Should().ContainSingle(item => item.Id == "eco:ss14").Subject;
        game.DisplayName.Should().Be("Space Station 14");
        game.OwnerPluginId.Should().Be("re.product.ss14");
        game.Capabilities.Should().Contain(
            GuestCapabilityNames.Diagnostics,
            GuestCapabilityNames.Verify,
            GuestCapabilityNames.Backup);

        var product = snapshot.Plugins.Should().ContainSingle(plugin =>
            plugin.Id == "re.product.ss14").Subject;
        product.State.Should().Be(PluginState.Active);
        var commands = snapshot.Plugins.SelectMany(plugin => plugin.Commands).ToArray();
        commands.Select(command => command.Id.Value).Should().Contain([
            "re.product/ss14.status",
            "re.product/ss14.servers",
            "re.product/ss14.server",
            "re.product/ss14.play",
            "re.product/ss14.redial",
            "re.product/ss14.account.list",
            "re.product/ss14.account.add",
            "re.product/ss14.account.use",
            "re.product/ss14.account.refresh",
            "re.product/ss14.account.remove",
            "re.product/ss14.favorite.add",
            "re.product/ss14.doctor",
            "re.product/ss14.sessions",
        ]);
        snapshot.UnsupportedContributions.Should().BeEmpty(
            "the SS14 module registers only supported guest contribution families");
        snapshot.RecordedContributions.Should().NotContain(item =>
            item.Kind == "accountProvider",
            "the official SS14 provider is a host-trusted package component, not a guest game contribution");

        var share = snapshot.ShareGames.Should().ContainSingle().Subject;
        share.GameId.Should().Be(SS14GameStatus.EcosystemId);
        share.DisplayName.Should().Be("Space Station 14");
        share.PayloadContract.Should().NotBeNull();
        var browser = snapshot.ServerBrowsers.Should().ContainSingle().Subject;
        browser.GameId.Should().Be(SS14GameStatus.EcosystemId);
        browser.SupportsJoin.Should().BeTrue();
        var netplay = snapshot.NetplayGames.Should().ContainSingle().Subject;
        netplay.GameId.Should().Be("ss14");
        snapshot.Attachments.Should().ContainEquivalentOf(
            new GuestAttachmentSummary(
                snapshot.Attachments.Should().ContainSingle(item =>
                    item.Kind == GuestAttachmentKinds.ServerBrowser).Subject.Index,
                "re.product.ss14",
                GuestAttachmentKinds.ServerBrowser,
                SS14GameStatus.EcosystemId));
        snapshot.Attachments.Should().ContainEquivalentOf(
            new GuestAttachmentSummary(
                snapshot.Attachments.Should().ContainSingle(item =>
                    item.Kind == GuestAttachmentKinds.NetplayGame).Subject.Index,
                "re.product.ss14",
                GuestAttachmentKinds.NetplayGame,
                "ss14"));

        using var document = JsonDocument.Parse(runtime.GetRegistrationSnapshotJson());
        document.RootElement.GetProperty("shareGames")[0].GetProperty("gameId").GetString()
            .Should().Be("eco:ss14");
        document.RootElement.GetProperty("serverBrowsers")[0].GetProperty("gameId").GetString()
            .Should().Be("eco:ss14");
        document.RootElement.GetProperty("netplayGames")[0].GetProperty("gameId").GetString()
            .Should().Be("ss14");
    }

    [Fact]
    public async Task GuestRuntime_StatusAccountsHealthProcessQueryAndSessionsUseHostProxies()
    {
        using var temp = new TempRoot();
        await SeedRunningClientAsync(temp, pid: 4242, mainModule: "/usr/bin/rl", versionId: 1);
        var transport = AccountTransport(arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            var names = document.RootElement.TryGetProperty("names", out var array)
                && array.ValueKind == JsonValueKind.Array
                ? array.EnumerateArray().Select(item => item.GetString()).ToArray()
                : [];
            return names.Contains("rl", StringComparer.Ordinal)
                ? new ProcessQueryResult(true, [4242])
                : new ProcessQueryResult(false, []);
        });
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        var status = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/ss14.status","input":{}}"""));
        status.GetProperty("succeeded").GetBoolean().Should().BeTrue(status.GetRawText());
        var statusPayload = status.GetProperty("payload");
        statusPayload.GetProperty("accountsAvailable").GetBoolean().Should().BeTrue();
        statusPayload.GetProperty("accountId").GetString().Should().Be(AccountId);
        statusPayload.GetProperty("accountName").GetString().Should().Be("Player");
        statusPayload.GetProperty("running").GetBoolean().Should().BeFalse();
        transport.Calls.Should().Contain(call => call.Operation == "process.query");
        transport.Calls.Should().Contain(call => call.Operation == "account.selected");
        transport.Calls.Should().Contain(call => call.Operation == "account.session.health");

        var listed = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/ss14.account.list","input":{}}"""));
        listed.GetProperty("succeeded").GetBoolean().Should().BeTrue(listed.GetRawText());
        var listPayload = listed.GetProperty("payload");
        listPayload.GetProperty("selectedAccountId").GetString().Should().Be(AccountId);
        var row = listPayload.GetProperty("accounts")[0];
        row.GetProperty("id").GetString().Should().Be(AccountId);
        row.GetProperty("username").GetString().Should().Be("Player");
        row.GetProperty("userId").GetString().Should().Be(UserId);
        row.GetProperty("selected").GetBoolean().Should().BeTrue();
        listed.GetRawText().Should().NotContain(SecretSentinel);

        var add = CommandOutput(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/ss14.account.add","input":{"username":"Player"}}"""));
        add.GetProperty("succeeded").GetBoolean().Should().BeFalse(add.GetRawText());
        add.GetProperty("error").GetProperty("code").GetString()
            .Should().Be("ss14.accounts-unavailable");
        transport.Calls.Should().NotContain(call => call.Operation == "prompt.secret");

        var refresh = CommandOutput(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/ss14.account.refresh",
                input = new { account = AccountId },
            }, Json)));
        refresh.GetProperty("succeeded").GetBoolean().Should().BeFalse(refresh.GetRawText());
        refresh.GetProperty("error").GetProperty("code").GetString()
            .Should().Be("ss14.accounts-unavailable");

        var sessions = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/ss14.sessions","input":{}}"""));
        sessions.GetProperty("succeeded").GetBoolean().Should().BeTrue(sessions.GetRawText());
        var sessionRows = sessions.GetProperty("payload").GetProperty("sessions");
        sessionRows.GetArrayLength().Should().Be(1);
        sessionRows[0].GetProperty("processId").GetInt32().Should().Be(4242);
        sessionRows[0].GetProperty("mainModule").GetString().Should().Be("/usr/bin/rl");
        transport.Calls.Count(call => call.Operation == "process.query")
            .Should().BeGreaterThan(1, "status and sessions both use the host process proxy");
    }

    [Fact]
    public async Task GuestRuntime_ShareServerBrowserAndNetplayUseHostedContributions()
    {
        using var temp = new TempRoot();
        var transport = AccountTransport();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        var targets = SuccessValue(await runtime.InvokeShareListTargetsJsonAsync(
            """{"index":0,"gameId":"eco:ss14"}"""));
        targets.GetArrayLength().Should().Be(1);
        targets[0].GetProperty("id").GetString().Should().Be(SS14ShareGame.TargetId);

        var servers = SuccessValue(await runtime.InvokeServerBrowserListJsonAsync(
            """
            {"index":0,"gameId":"eco:ss14",
             "query":{"search":null,"favoritesOnly":false,"limit":100}}
            """));
        servers.GetProperty("servers").GetArrayLength().Should().Be(0);

        var unknownJoin = GuestHostReplyCodec.Parse(
            await runtime.InvokeServerBrowserResolveJoinJsonAsync(
                """
                {"index":0,"gameId":"eco:ss14",
                 "request":{"gameId":"eco:ss14","serverId":"ss14://missing.example:1212"}}
                """));
        unknownJoin.Ok.Should().BeFalse();
        unknownJoin.ErrorCode.Should().Be(ServerBrowserErrorCodes.JoinUnknown);

        var added = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """
            {"commandId":"re.product/ss14.favorite.add",
             "input":{"address":"ss14://play.example:1212","name":"Play"}}
            """));
        added.GetProperty("succeeded").GetBoolean().Should().BeTrue(added.GetRawText());
        var join = GuestHostReplyCodec.Parse(
            await runtime.InvokeServerBrowserResolveJoinJsonAsync(
                """
                {"index":0,"gameId":"eco:ss14",
                 "request":{"gameId":"eco:ss14",
                            "serverId":"ss14://play.example:1212",
                            "confirmed":true,"allowDownload":true,"acceptPolicy":true}}
                """));
        join.Ok.Should().BeTrue(join.ErrorMessage);
        var joined = join.Value!.Value;
        joined.GetProperty("gameId").GetString().Should().Be("eco:ss14");
        joined.GetProperty("subjectId").GetString().Should().Be("ss14://play.example");
        joined.GetProperty("command").GetProperty("route").GetString().Should().Be("ss14 play");
        joined.GetProperty("command").GetProperty("arguments").EnumerateArray()
            .Select(item => item.GetString())
            .Should().Equal(
                "ss14://play.example",
                "--accept-policy",
                "--allow-download",
                "--allow-launch");

        var discovered = await runtime.InvokeNetplayDiscoverHostJsonAsync(
            """{"index":0,"gameId":"ss14"}""");
        using var discoveredDocument = JsonDocument.Parse(discovered);
        discoveredDocument.RootElement.GetProperty("ok").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task GuestRuntime_OnlineLaunchRequestsAccountMaterialThroughHostAndKeepsPlaceholder()
    {
        using var temp = new TempRoot();
        await SeedLaunchableServerAsync(temp);
        var transport = AccountTransport();
        transport.On("http.request", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            var url = document.RootElement.GetProperty("url").GetString()!;
            var body = url.EndsWith("/info", StringComparison.Ordinal)
                ? JsonSerializer.Serialize(new
                {
                    name = "Play",
                    desc = "A test server",
                    build = new
                    {
                        engine_version = "298.0.0",
                        version = "10.0.0",
                        fork_id = "test-fork",
                    },
                    auth = new { mode = "Optional", public_key = "server-public-key" },
                    privacy_policy = (object?)null,
                    links = Array.Empty<object>(),
                }, Json)
                : url.EndsWith("/status", StringComparison.Ordinal)
                    ? JsonSerializer.Serialize(new
                    {
                        name = "Play",
                        players = 7,
                        soft_max_players = 20,
                        run_level = 1,
                        tags = new[] { "lang:en" },
                        map = "TestMap",
                    }, Json)
                    : throw new InvalidOperationException($"Unexpected HTTP URL '{url}'.");
            return ReplyHttp(body);
        });
        transport.On("launch.workflow.account-launch", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            var materials = document.RootElement.GetProperty("materials");
            materials.GetProperty("accountId").GetString().Should().Be(AccountId);
            materials.GetProperty("capability").GetString().Should().Be("ss14:session");
            var placeholders = materials.GetProperty("placeholders");
            placeholders.GetProperty("access-token").GetString()
                .Should().Be(SS14Launch.AccessTokenPlaceholder);
            var request = document.RootElement.GetProperty("request");
            request.GetProperty("allowLaunch").GetBoolean().Should().BeTrue();
            request.GetProperty("identity").GetProperty("id").GetString().Should().Be(AccountId);
            request.GetProperty("target").GetProperty("subject").GetString()
                .Should().Be("ss14://play.example");
            request.GetProperty("target").GetProperty("kind").GetString()
                .Should().Be(SS14Kinds.Server);
            return Reply(new AccountLaunchResult(
                StartedResult("ss14://play.example"),
                new Dictionary<string, string>(StringComparer.Ordinal)));
        });
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        var preview = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """
            {"commandId":"re.product/ss14.play",
             "input":{"address":"ss14://play.example:1212"}}
            """));
        preview.GetProperty("succeeded").GetBoolean().Should().BeTrue(preview.GetRawText());
        var previewPayload = preview.GetProperty("payload");
        previewPayload.GetProperty("preview").GetBoolean().Should().BeTrue();
        previewPayload.GetProperty("started").GetBoolean().Should().BeFalse();
        transport.Calls.Should().NotContain(call =>
            call.Operation == "launch.workflow.account-launch",
            "a preview never acquires account material");

        var launched = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """
            {"commandId":"re.product/ss14.play",
             "input":{"address":"ss14://play.example:1212",
                      "allowLaunch":true,"allowDownload":true}}
            """));
        launched.GetProperty("succeeded").GetBoolean().Should().BeTrue(launched.GetRawText());
        var launchedPayload = launched.GetProperty("payload");
        launchedPayload.GetProperty("preview").GetBoolean().Should().BeFalse();
        launchedPayload.GetProperty("started").GetBoolean().Should().BeTrue();
        launchedPayload.GetProperty("successful").GetBoolean().Should().BeTrue();
        launched.GetRawText().Should().NotContain(SecretSentinel);
        var call = transport.Calls.Last(call =>
            call.Operation == "launch.workflow.account-launch");
        call.Arguments.Should().NotContain(SecretSentinel);
        transport.DecodeJson("gate.launch").Should().Contain(item =>
            item.GetProperty("gameId").GetString() == "eco:ss14");
        transport.Calls.Should().Contain(call => call.Operation == "http.request");
        transport.Calls.Should().NotContain(call =>
            call.Operation == "launch.workflow.launch",
            "an account-bound launch uses only the host account launch workflow");
    }

    private static FakeGuestHostTransport AccountTransport(
        Func<string, ProcessQueryResult>? processQuery = null)
    {
        var transport = new FakeGuestHostTransport();
        transport.On("process.query", arguments =>
            Reply(processQuery?.Invoke(arguments) ?? new ProcessQueryResult(false, [])));
        transport.On("account.selected", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            var consumer = document.RootElement.GetProperty("consumerId").GetString();
            return Reply(consumer is "ss14" or "default" ? Account() : null);
        });
        transport.On("account.list", _ => Reply(new[] { Account() }));
        transport.On("account.resolve", _ => Reply(Account()));
        transport.On("account.session.supports", arguments =>
        {
            using var document = JsonDocument.Parse(arguments);
            var capability = document.RootElement.GetProperty("capability").GetString();
            return Reply(string.Equals(capability, SS14Accounts.Capability, StringComparison.Ordinal));
        });
        transport.On("account.session.health", _ =>
            Reply(new AccountHealth(
                AccountHealthStates.Fresh,
                DateTimeOffset.UtcNow.AddMinutes(30),
                CanRefresh: true)));
        transport.On("gate.launch", _ => Reply(new LaunchGateDecision(true)));
        return transport;
    }

    private static Account Account() => new()
    {
        Id = AccountId,
        Provider = SS14Accounts.ProviderId,
        Username = "Player",
        ProfileId = UserId,
        Profiles = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ss14:user-id"] = UserId,
            ["ss14:name"] = "Player",
        },
    };

    private static ApplicationLaunchResult StartedResult(string subjectId)
    {
        var source = new PluginId("re.product.ss14");
        var subject = new EntityRef(SS14Kinds.Server, subjectId);
        var description = new LaunchDescription(
            "/bin/echo",
            Array.Empty<string>(),
            Path.GetTempPath(),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, SecretRef>(StringComparer.Ordinal),
            ProcessOwnership.Platform,
            SS14Launch.Caveat);
        var preview = new LaunchPreview(
            source,
            subject,
            description,
            Array.Empty<Effect>(),
            "Consent",
            SS14Launch.Caveat);
        return new ApplicationLaunchResult(
            source,
            subject,
            Approved: true,
            Started: true,
            Successful: true,
            ExitCode: 0,
            Error: null,
            Consent: "Approved",
            Caveat: SS14Launch.Caveat,
            Recovered: [])
        {
            Preview = preview,
        };
    }

    private static async Task SeedRunningClientAsync(
        TempRoot temp,
        int pid,
        string mainModule,
        long versionId)
    {
        using var http = new HttpClient();
        var store = new SS14ContentStore(
            http, new SS14ContentOptions { Root = temp.Ss14Root });
        await store.InitializeAsync();
        await using var connection = new SqliteConnection($"Data Source={store.DatabasePath}");
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR REPLACE INTO RunningClient (ProcessId, MainModule, UsedVersion)
            VALUES (@Pid, @Module, @Version)
            """;
        command.Parameters.AddWithValue("@Pid", pid);
        command.Parameters.AddWithValue("@Module", mainModule);
        command.Parameters.AddWithValue("@Version", versionId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task SeedLaunchableServerAsync(TempRoot temp)
    {
        var engines = Path.Combine(temp.Ss14Root, "engines");
        Directory.CreateDirectory(engines);
        var archive = Path.Combine(engines, "298.0.0.zip");
        await File.WriteAllBytesAsync(archive, "cached engine"u8.ToArray());
        var install = new SS14EngineInstall(
            "298.0.0",
            archive,
            new string('A', 64),
            new string('B', 128),
            DateTimeOffset.UtcNow)
        {
            Present = true,
            Bytes = new FileInfo(archive).Length,
        };
        await File.WriteAllTextAsync(
            Path.Combine(engines, "298.0.0.json"),
            JsonSerializer.Serialize(install, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        using var http = new HttpClient();
        var store = new SS14ContentStore(
            http, new SS14ContentOptions { Root = temp.Ss14Root });
        await using var stream = new MemoryStream();
        using (var archiveZip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(
                archiveZip.CreateEntry("Resources/Prototypes/test.yml").Open());
            writer.Write("content");
        }
        stream.Position = 0;
        await store.InstallZipArchiveAsync(
            stream,
            expectedSha256: null,
            forkId: "test-fork",
            forkVersion: "10.0.0",
            engineVersion: "298.0.0");
    }

    private static string ReplyHttp(string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        return Reply(new
        {
            status = 200,
            headers = Array.Empty<object>(),
            bodyBase64 = Convert.ToBase64String(bytes),
            continuationId = (string?)null,
        });
    }

    private static JsonElement SuccessValue(string json) => CommandOutput(json);

    private static JsonElement CommandOutput(string json)
    {
        var reply = GuestHostReplyCodec.Parse(json);
        reply.Ok.Should().BeTrue(reply.ErrorMessage);
        reply.Value.Should().NotBeNull();
        return reply.Value!.Value;
    }

    private static string Reply(object? value) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(
            true,
            JsonSerializer.SerializeToElement(
                value, value?.GetType() ?? typeof(object), Json)));

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static GuestBootstrapConfig Config(TempRoot temp)
    {
        var moduleDir = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(AppContext.BaseDirectory));
        return new GuestBootstrapConfig
        {
            ModuleId = "ss14",
            ModulePath = moduleDir,
            Assembly = "Re.Module.SS14.dll",
            Entry = "Re.Module.SS14.SS14Module",
            StateRoot = temp.StateRoot,
            CacheRoot = temp.CacheRoot,
            ModuleOptions = new GuestModuleOptionsSnapshot
            {
                MachineReadable = true,
                PromptBridge = false,
                IsDaemon = false,
                Configuration = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["RL_SS14_NO_DEFAULT_HUBS"] = "1",
                    ["RL_SS14_AUTH_URL"] = "https://auth.test/",
                },
                DeclaredSettings =
                [
                    "RL_SS14_ROOT",
                    "RL_SS14_HUB",
                    "RL_SS14_AUTH_URL",
                    "RL_SS14_AUTH_FALLBACK_URL",
                    "RL_SS14_BUILDS_URL",
                    "RL_SS14_MODULES_URL",
                    "RL_SS14_PUBLIC_KEY",
                    "RL_SS14_LOADER",
                    "RL_SS14_RID",
                    "RL_SS14_NO_DEFAULT_HUBS",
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
                UserName = "ss14-tester",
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
                "game-launch-gate",
                "launch-workflow",
                "account-launch-workflow",
                "account.directory",
                "account.session-broker",
            ],
            Origin = new GuestOriginSnapshot
            {
                ManifestVersion = "0.1.0-pre",
                SchemaVersion = 5,
                GenerationId = "ss14-guest-test",
                Verification = "Signed",
            },
        };
    }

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

        public FakeGuestHostTransport On(string operation, Func<string, string> handler)
        {
            lock (_gate)
                _handlers[operation] = handler;
            return this;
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
                "re-ss14-guest-runtime-tests",
                Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(Root);
            ProductData = Path.Combine(Root, "product-data");
            StateRoot = Path.Combine(ProductData, "ss14");
            Ss14Root = StateRoot;
            ProductConfig = Path.Combine(Root, "product-config");
            ProductCache = Path.Combine(Root, "product-cache");
            CacheRoot = Path.Combine(ProductCache, "module-cache", "ss14");
            ProductRun = Path.Combine(Root, "product-run");
            Workspace = Path.Combine(Root, "workspace");
            Store = Path.Combine(Workspace, "store");
            Home = Path.Combine(Root, "home");
            XdgData = Path.Combine(Root, "xdg-data");
            ConfigHome = Path.Combine(Root, "config-home");
            LocalAppData = Path.Combine(Root, "local-app-data");
            AppData = Path.Combine(Root, "app-data");
            Pictures = Path.Combine(Root, "pictures");
            foreach (var directory in new[]
                     {
                         ProductData, Ss14Root, StateRoot, ProductConfig, ProductCache,
                         CacheRoot, ProductRun, Workspace, Store, Home, XdgData,
                         ConfigHome, LocalAppData, AppData, Pictures,
                     })
            {
                Directory.CreateDirectory(directory);
            }
        }

        public string Root { get; }
        public string ProductData { get; }
        public string Ss14Root { get; }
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
