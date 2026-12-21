using System.Text.Json;
using FluentAssertions;
using Re.Sandbox.Guest;

namespace Re.Module.Sunrise.Tests;

/// <summary>The built Sunrise module must register and serve its core commands through the real
/// guest worker boundary, not an in-process module test host. Only the host transport is faked:
/// all host-owned account, play-stat and network effects stay behind that seam.</summary>
public sealed class SunriseGuestRuntimeTests
{
    private static readonly string[] CoreRoutes =
    [
        "re.product/sunrise.status",
        "re.product/sunrise.instances",
        "re.product/sunrise.show",
        "re.product/sunrise.create",
        "re.product/sunrise.select",
        "re.product/sunrise.remove",
        "re.product/sunrise.server.command",
        "re.product/sunrise.install",
        "re.product/sunrise.prepare",
        "re.product/sunrise.play",
        "re.product/sunrise.setup",
        "re.product/sunrise.import",
        "re.product/sunrise.versions",
        "re.product/sunrise.accounts",
        "re.product/sunrise.packs",
        "re.product/sunrise.mods",
    ];

    [Fact]
    public async Task GuestRuntime_RegistersSunriseSurfaceAndExports()
    {
        using var temp = new TempRoot();
        var transport = new FakeGuestHostTransport()
            .Null("account.selected")
            .Null("account.session.selected")
            .Null("play-stats.game");
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        runtime.ModuleId.Should().Be("sunrise");
        runtime.Groups.Should().Contain(group =>
            group.Name == "sunrise" && group.Rank == 25);

        var snapshot = runtime.GetRegistrationSnapshot();
        snapshot.ModuleId.Should().Be("sunrise");
        var game = snapshot.Games.Should().ContainSingle(item => item.Id == "eco:sunrise").Subject;
        game.DisplayName.Should().Be("Sunrise (unofficial)");
        game.OwnerPluginId.Should().Be("re.product.sunrise");
        game.Capabilities.Should().Contain(
            GuestCapabilityNames.Diagnostics,
            GuestCapabilityNames.Capture,
            GuestCapabilityNames.Backup,
            GuestCapabilityNames.Save,
            GuestCapabilityNames.Content,
            GuestCapabilityNames.ContentEdit,
            GuestCapabilityNames.ContentConflict,
            GuestCapabilityNames.TargetSwitch,
            GuestCapabilityNames.TargetLifecycle);

        var ecosystem = snapshot.Plugins.Should().ContainSingle(plugin =>
            plugin.Id == "eco.sunrise").Subject;
        ecosystem.State.Should().Be(Re.Abi.PluginState.Active);
        ecosystem.Trust.Should().Be(Re.Abi.TrustLevel.Signed);
        ecosystem.Exports.Should().Equal(
            GuestPluginExportNames.StorageBoundary,
            GuestPluginExportNames.Launchable,
            GuestPluginExportNames.Snapshotable,
            GuestPluginExportNames.Presentable);
        var subjectKind = ecosystem.SubjectKinds.Should().ContainSingle().Subject;
        subjectKind.Kind.Should().Be("eco:sunrise/instance");
        subjectKind.DisplayName.Should().Be("Sunrise instance");
        subjectKind.Aspects.Should().Equal(
            Re.Vocab.Core.Aspects.Presentable.Value,
            Re.Vocab.Core.Aspects.Launchable.Value,
            Re.Vocab.Core.Aspects.Snapshotable.Value);

        var product = snapshot.Plugins.Should().ContainSingle(plugin =>
            plugin.Id == "re.product.sunrise").Subject;
        product.State.Should().Be(Re.Abi.PluginState.Active);
        product.Trust.Should().Be(Re.Abi.TrustLevel.Signed);
        product.Commands.Select(declaration => declaration.Id.Value)
            .Should().BeEquivalentTo(CoreRoutes);
        var import = product.Commands.Should().ContainSingle(declaration =>
            declaration.Id.Value == "re.product/sunrise.import").Subject;
        import.Params.Should().Contain(parameter =>
            parameter.Name == "name" && parameter.Kind == Re.Contracts.Commands.ParamKind.Argument);
        import.Params.Should().Contain(parameter =>
            parameter.Name == "from" && parameter.Kind == Re.Contracts.Commands.ParamKind.Option);

        using var document = JsonDocument.Parse(runtime.GetRegistrationSnapshotJson());
        var plugins = document.RootElement.GetProperty("plugins").EnumerateArray().ToArray();
        var ecosystemJson = plugins.Single(plugin =>
            plugin.GetProperty("id").GetString() == "eco.sunrise");
        ecosystemJson.GetProperty("exports").EnumerateArray()
            .Select(item => item.GetString())
            .Should().Equal(
                GuestPluginExportNames.StorageBoundary,
                GuestPluginExportNames.Launchable,
                GuestPluginExportNames.Snapshotable,
                GuestPluginExportNames.Presentable);
        ecosystemJson.GetProperty("subjectKinds")[0].GetProperty("kind").GetString()
            .Should().Be("eco:sunrise/instance");
        var productJson = plugins.Single(plugin =>
            plugin.GetProperty("id").GetString() == "re.product.sunrise");
        productJson.GetProperty("commands").EnumerateArray()
            .Select(command => command.GetProperty("id").GetProperty("value").GetString())
            .Should().Contain("re.product/sunrise.import");
    }

    [Fact]
    public async Task GuestRuntime_RunsStatusAndInstancesAgainstANewDataRoot()
    {
        using var temp = new TempRoot();
        var transport = new FakeGuestHostTransport()
            .Null("account.selected")
            .Null("account.session.selected")
            .Null("play-stats.game");
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        var status = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/sunrise.status","input":{}}"""));
        status.GetProperty("commandId").GetString().Should().Be("re.product/sunrise.status");
        status.GetProperty("pluginId").GetString().Should().Be("re.product.sunrise");
        status.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        status.GetProperty("error").ValueKind.Should().Be(JsonValueKind.Null);
        var statusPayload = status.GetProperty("payload");
        statusPayload.GetProperty("installation").GetString()
            .Should().Be(Path.Combine(temp.ProductData, "sunrise"));
        statusPayload.GetProperty("launcherVersion").GetString().Should().Be("rl built-in");
        statusPayload.GetProperty("build").ValueKind.Should().Be(JsonValueKind.Null);
        statusPayload.GetProperty("prepared").GetBoolean().Should().BeFalse();
        statusPayload.GetProperty("selectedInstanceId").GetString().Should().Be("sunrise");
        statusPayload.GetProperty("playSession").GetString().Should().Contain("no account");
        statusPayload.GetProperty("next").GetString().Should()
            .Be("rl account login-capability minecraft:java-session");
        statusPayload.GetProperty("notice").GetString().Should().Contain("UNOFFICIAL");
        statusPayload.GetProperty("instances").GetArrayLength().Should().Be(1);
        statusPayload.GetProperty("instances")[0].GetProperty("id").GetString()
            .Should().Be("sunrise");
        status.GetProperty("fields").EnumerateArray().Should().Contain(field =>
            field.GetProperty("label").GetString() == "Build"
            && field.GetProperty("value").GetString() == "none");

        var instances = SuccessValue(await runtime.InvokeCommandAsync(
            new GuestCommandRequest("re.product/sunrise.instances")));
        instances.GetProperty("commandId").GetString().Should().Be("re.product/sunrise.instances");
        instances.GetProperty("pluginId").GetString().Should().Be("re.product.sunrise");
        instances.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        instances.GetProperty("error").ValueKind.Should().Be(JsonValueKind.Null);
        var listed = instances.GetProperty("payload").GetProperty("instances");
        listed.GetArrayLength().Should().Be(1);
        var instance = listed[0];
        instance.GetProperty("id").GetString().Should().Be("sunrise");
        instance.GetProperty("name").GetString().Should().Be("Sunrise");
        instance.GetProperty("kind").GetString().Should().Be("own");
        instance.GetProperty("selected").GetBoolean().Should().BeTrue();
        instance.GetProperty("version").GetString().Should().Be("latest");
        instance.GetProperty("home").GetString()
            .Should().Be(Path.Combine(temp.ProductData, "sunrise", "game"));

        transport.Calls.Should().NotContain(call => call.Operation == "http.request");
        var consumers = new List<string?>();
        foreach (var call in transport.Calls.Where(call =>
                     call.Operation == "account.selected"))
        {
            using var arguments = JsonDocument.Parse(call.Arguments);
            consumers.Add(arguments.RootElement.GetProperty("consumerId").GetString());
        }

        consumers.Should().Contain("sunrise").And.Contain("minecraft").And.Contain("default");
        transport.Calls.Should().ContainSingle(call =>
            call.Operation == "account.session.selected");
        transport.Calls.Should().Contain(call => call.Operation == "play-stats.game");
    }

    private static GuestBootstrapConfig Config(TempRoot temp)
    {
        var moduleDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
        var home = Path.Combine(temp.Root, "home");
        Directory.CreateDirectory(home);
        return new GuestBootstrapConfig
        {
            ModuleId = "sunrise",
            ModulePath = moduleDir,
            Assembly = "Re.Module.Sunrise.dll",
            Entry = "Re.Module.Sunrise.SunriseModule",
            StateRoot = temp.State,
            CacheRoot = temp.Cache,
            ModuleOptions = new GuestModuleOptionsSnapshot
            {
                MachineReadable = true,
                PromptBridge = false,
                IsDaemon = false,
            },
            Platform = new GuestPlatformSnapshot
            {
                IsWindows = OperatingSystem.IsWindows(),
                IsLinux = OperatingSystem.IsLinux(),
                SpecialFolders = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [nameof(Environment.SpecialFolder.UserProfile)] = home,
                },
                EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal),
                UserName = "sunrise-tester",
            },
            Paths = new GuestPathsSnapshot
            {
                Home = home,
                DataHome = Path.Combine(temp.Root, "user-data"),
                ConfigHome = Path.Combine(temp.Root, "config"),
                CacheHome = temp.Cache,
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
                Config = Path.Combine(temp.Root, "product-config"),
                Cache = Path.Combine(temp.Root, "product-cache"),
                RuntimeRoot = Path.Combine(temp.Root, "product-run"),
            },
            AvailableServices =
            [
                "account.directory",
                "account.session-broker",
                "account.session-file",
                "import-staging",
                "java-runtime-probe",
                "process-sessions",
                "launch-workflow",
                "game-launch-gate",
                "content-update-gate",
                "play-stats",
            ],
            Origin = new GuestOriginSnapshot
            {
                ManifestVersion = "1.0.0",
                SchemaVersion = 5,
                GenerationId = "sunrise-guest-test",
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

        public FakeGuestHostTransport Null(string operation) =>
            On(operation, _ => GuestHostReplyCodec.Serialize(
                new GuestHostCallReply(true, null)));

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
                "re-sunrise-guest-runtime-tests",
                Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(Root);
            State = Path.Combine(Root, "state");
            Cache = Path.Combine(Root, "cache");
            ProductData = Path.Combine(Root, "product-data");
            Directory.CreateDirectory(State);
            Directory.CreateDirectory(Cache);
            Directory.CreateDirectory(ProductData);
        }

        public string Root { get; }

        public string State { get; }

        public string Cache { get; }

        public string ProductData { get; }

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
