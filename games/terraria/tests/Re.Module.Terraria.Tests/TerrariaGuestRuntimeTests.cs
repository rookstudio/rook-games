using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Re.Contracts.Commands;
using Re.Eco.Terraria;
using Re.GameKit;
using Re.Platform;
using Re.Product;
using Re.Sandbox.Guest;

namespace Re.Module.Terraria.Tests;

/// <summary>The built Terraria module must register and serve its commands and contributions through
/// the real guest runtime boundary. Only the host transport is faked: Steam launch/install and
/// Workshop downloads, process inspection, selected-file staging and the kernel reconciliation
/// request stay host-owned seams.</summary>
public sealed class TerrariaGuestRuntimeTests
{
    private static readonly string[] CommandRoutes =
    [
        "re.product/terraria.status",
        "re.product/terraria.install",
        "re.product/terraria.play",
        "re.product/terraria.mods.list",
        "re.product/terraria.mods.search",
        "re.product/terraria.mods.install",
        "re.product/terraria.worlds.list",
        "re.product/terraria.worlds.rename",
        "re.product/terraria.worlds.delete",
        "re.product/terraria.players.list",
        "re.product/terraria.players.rename",
        "re.product/terraria.players.delete",
        "re.product/terraria.server.config",
        "re.product/terraria.server.command",
        "re.product/terraria.logs",
        "re.product/terraria.mods.export",
        "re.product/terraria.mods.import",
        "re.product/terraria.mods.update",
        "re.product/terraria.mods.enable",
        "re.product/terraria.mods.disable",
    ];

    [Fact]
    public async Task GuestRuntime_RegistersCommandsGameShareAndNetplayContributions()
    {
        using var temp = new TempRoot();
        var transport = new FakeGuestHostTransport(temp);
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        runtime.ModuleId.Should().Be("terraria");
        runtime.Groups.Should().Contain(group =>
            group.Name == "terraria" && group.Rank == 22);

        var snapshot = runtime.GetRegistrationSnapshot();
        snapshot.ModuleId.Should().Be("terraria");
        var game = snapshot.Games.Should().ContainSingle(item =>
            item.Id == "eco:terraria").Subject;
        game.DisplayName.Should().Be("Terraria");
        game.OwnerPluginId.Should().Be("re.product.terraria");

        var product = snapshot.Plugins.Should().ContainSingle(plugin =>
            plugin.Id == "re.product.terraria").Subject;
        product.State.Should().Be(Re.Abi.PluginState.Active);
        product.Commands.Select(command => command.Id.Value)
            .Should().BeEquivalentTo(CommandRoutes);
        var export = product.Commands.Should().ContainSingle(command =>
            command.Id.Value == "re.product/terraria.mods.export").Subject;
        export.Params.Should().ContainSingle(parameter => parameter.Name == "file")
            .Which.Effect.Should().HaveFlag(ParamEffect.Write);
        export.Params.Should().ContainSingle(parameter => parameter.Name == "file")
            .Which.Control.Should().Be(ParamControl.File);

        var ecosystem = snapshot.Plugins.Should().ContainSingle(plugin =>
            plugin.Id == "eco.terraria").Subject;
        ecosystem.State.Should().Be(Re.Abi.PluginState.Active);
        ecosystem.Exports.Should().Contain(GuestPluginExportNames.StorageBoundary);

        var share = snapshot.ShareGames.Should().ContainSingle().Subject;
        share.Index.Should().Be(0);
        share.GameId.Should().Be(TerrariaShareGame.GameIdentifier);
        share.DisplayName.Should().Be("Terraria");
        share.PayloadContract.Should().NotBeNull();
        share.PayloadContract!.NormalizedReferences.Should().BeTrue();

        var netplay = snapshot.NetplayGames.Should().ContainSingle().Subject;
        netplay.Index.Should().Be(0);
        netplay.GameId.Should().Be("terraria");

        snapshot.Attachments.Should().ContainEquivalentOf(new GuestAttachmentSummary(
            snapshot.Attachments.Should().ContainSingle().Subject.Index,
            "re.product.terraria",
            GuestAttachmentKinds.NetplayGame,
            "terraria"));
        runtime.UnsupportedContributions.Should().NotContain(item =>
            item.Kind == "shareGame" || item.Kind == "attachment");

        using var document = JsonDocument.Parse(runtime.GetRegistrationSnapshotJson());
        document.RootElement.GetProperty("shareGames")[0].GetProperty("gameId").GetString()
            .Should().Be("eco:terraria");
        document.RootElement.GetProperty("netplayGames")[0].GetProperty("gameId").GetString()
            .Should().Be("terraria");

        var targets = SuccessValue(
            await runtime.InvokeShareListTargetsJsonAsync(
                """{"index":0,"gameId":"eco:terraria"}"""));
        targets.GetArrayLength().Should().Be(1);
        targets[0].GetProperty("id").GetString().Should().Be(TerrariaShareGame.TargetId);
    }

    [Fact]
    public async Task GuestRuntime_StatusReadsGrantedRootsAndHostProcessQuery()
    {
        using var temp = new TempRoot();
        WriteSteamApps(temp, bootstrapReady: true);
        WriteLocalMod(temp, "CalamityMod");
        var transport = new FakeGuestHostTransport(temp);
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        var status = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/terraria.status","input":{}}"""));

        status.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        var payload = status.GetProperty("payload");
        payload.GetProperty("steamFound").GetBoolean().Should().BeTrue();
        payload.GetProperty("steamRoot").GetString().Should().Be(temp.SteamRoot);
        payload.GetProperty("steamClient").GetProperty("running").GetBoolean().Should().BeFalse();
        payload.GetProperty("steamClient").GetProperty("detail").GetString()
            .Should().Contain("not running");
        payload.GetProperty("layout").GetProperty("dataRoot").GetString()
            .Should().Be(temp.TerrariaData);
        payload.GetProperty("tModLoader").GetProperty("installed").GetBoolean().Should().BeTrue();
        payload.GetProperty("mods").EnumerateArray().Should().ContainSingle()
            .Which.GetProperty("name").GetString().Should().Be("CalamityMod");
        transport.Calls.Should().Contain(call => call.Operation == "process.query");
    }

    [Fact]
    public async Task GuestRuntime_PlayPreviewThenAllowsHostHandoffAndPlayWatch()
    {
        using var temp = new TempRoot();
        WriteSteamApps(temp, bootstrapReady: true);
        var transport = new FakeGuestHostTransport(temp);
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        var preview = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/terraria.play","values":{"allow-launch":false}}"""));
        var previewPayload = preview.GetProperty("payload");
        previewPayload.GetProperty("preview").GetBoolean().Should().BeTrue();
        previewPayload.GetProperty("accepted").GetBoolean().Should().BeFalse();
        transport.Calls.Should().NotContain(call => call.Operation == "external.handoff");

        var played = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/terraria.play","values":{"allow-launch":true}}"""));
        var playedPayload = played.GetProperty("payload");
        playedPayload.GetProperty("accepted").GetBoolean().Should().BeTrue();
        playedPayload.GetProperty("launchOutcome").GetString()
            .Should().Be(TerrariaLaunchOutcome.ExternalHandoff);

        var handoff = transport.Decode<ExternalHandoffRequest>("external.handoff")
            .Should().ContainSingle().Subject;
        handoff.Target.Should().Be("steam://run/1281930");
        handoff.Scheme.Should().Be("steam");
        handoff.Name.Should().Be(TerrariaSteamHandoff.SteamUriName);
        handoff.Arguments.Should().BeNull();
        transport.Calls.Should().Contain(call => call.Operation == "external-play.begin");
    }

    [Fact]
    public async Task GuestRuntime_InstallPreviewThenAllowsBothInstallUris()
    {
        using var temp = new TempRoot();
        WriteSteamRoot(temp);
        var transport = new FakeGuestHostTransport(temp);
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        var preview = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/terraria.install","values":{"allow-launch":false}}"""));
        var previewPayload = preview.GetProperty("payload");
        previewPayload.GetProperty("preview").GetBoolean().Should().BeTrue();
        previewPayload.GetProperty("accepted").GetBoolean().Should().BeFalse();
        transport.Calls.Should().NotContain(call => call.Operation == "external.handoff");

        var installed = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/terraria.install","values":{"allow-launch":true}}"""));
        installed.GetProperty("payload").GetProperty("accepted").GetBoolean().Should().BeTrue();
        var handoffs = transport.Decode<ExternalHandoffRequest>("external.handoff");
        handoffs.Select(request => request.Target)
            .Should().Equal("steam://install/105600", "steam://install/1281930");
        handoffs.Should().OnlyContain(request =>
            request.Scheme == "steam" && request.Name == TerrariaSteamHandoff.SteamUriName);
    }

    [Fact]
    public async Task GuestRuntime_ModpackExportAndImportUseSelectedFileHandles()
    {
        using var temp = new TempRoot();
        WriteLocalMod(temp, "CalamityMod");
        Directory.CreateDirectory(Path.GetDirectoryName(TempRoot.EnabledFile(temp))!);
        await File.WriteAllBytesAsync(
            TempRoot.EnabledFile(temp), TerrariaEnabledFile.Render(["CalamityMod"]));
        var transport = new FakeGuestHostTransport(temp);
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        var exportedPath = Path.Combine(temp.UserSelected, "exported.tmodpack");
        var exported = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/terraria.mods.export",
                values = new Dictionary<string, object?>
                {
                    ["file"] = exportedPath,
                    ["allow-write"] = true,
                },
            }, Json)));
        exported.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        exported.GetProperty("payload").GetProperty("format").GetString()
            .Should().Be(TerrariaModpack.CurrentFormat);
        File.Exists(exportedPath).Should().BeTrue();
        using (var document = JsonDocument.Parse(await File.ReadAllTextAsync(exportedPath)))
        {
            document.RootElement.GetProperty("Format").GetString()
                .Should().Be(TerrariaModpack.CurrentFormat);
            document.RootElement.GetProperty("Mods").EnumerateArray()
                .Should().ContainSingle()
                .Which.GetProperty("Name").GetString().Should().Be("CalamityMod");
        }

        var exportRequest = transport.Decode<SelectedFileExportRequest>(
            "selected-file.export-output").Should().ContainSingle().Subject;
        Path.GetFullPath(exportRequest.DestinationPath).Should().Be(Path.GetFullPath(exportedPath));
        exportRequest.SourcePath.Should().StartWith(Path.GetFullPath(temp.ProductCache));
        exportRequest.Replace.Should().BeTrue();
        File.Exists(exportRequest.SourcePath).Should().BeFalse(
            "the staged export file is cleaned up after the host copies it");

        var importPath = Path.Combine(temp.UserSelected, "import.tmodpack");
        Directory.CreateDirectory(temp.UserSelected);
        await File.WriteAllTextAsync(importPath, """
            {
              "Format": "rook.tmodpack/1",
              "CreatedUtc": "2026-01-01T00:00:00+00:00",
              "Mods": [
                { "Name": "CalamityMod", "WorkshopId": null, "Version": "1.0.0" },
                { "Name": "MissingMod", "WorkshopId": 42, "Version": "1.0" }
              ]
            }
            """);
        var imported = SuccessValue(await runtime.InvokeCommandJsonAsync(
            JsonSerializer.Serialize(new
            {
                commandId = "re.product/terraria.mods.import",
                values = new Dictionary<string, object?>
                {
                    ["file"] = importPath,
                    ["allow-write"] = true,
                },
            }, Json)));

        imported.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        var importedPayload = imported.GetProperty("payload");
        importedPayload.GetProperty("enabled").EnumerateArray()
            .Select(item => item.GetString()).Should().Equal("CalamityMod");
        importedPayload.GetProperty("missing").EnumerateArray()
            .Select(item => item.GetString()).Should().Equal("MissingMod");
        var stageRequest = transport.Decode<SelectedFileStageRequest>(
            "selected-file.stage-input").Should().ContainSingle().Subject;
        Path.GetFullPath(stageRequest.SourcePath).Should().Be(Path.GetFullPath(importPath));
        stageRequest.DestinationRoot.Should().StartWith(Path.GetFullPath(temp.ProductCache));
        transport.Calls.Should().Contain(call => call.Operation == "reconciliation.install");
    }

    [Fact]
    public async Task GuestRuntime_NetplayJoinForwardsJoinArgumentsThroughHandoff()
    {
        using var temp = new TempRoot();
        WriteSteamApps(temp, bootstrapReady: true);
        var transport = new FakeGuestHostTransport(temp);
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(), transport);

        var joined = SuccessValue(await runtime.InvokeNetplayLaunchJoinJsonAsync(
            """{"index":0,"gameId":"terraria","instance":"tmodloader","host":"127.0.0.1","port":7777}"""));

        joined.GetProperty("started").GetBoolean().Should().BeTrue();
        transport.Calls.Should().Contain(call => call.Operation == "gate.launch");
        var handoff = transport.Decode<ExternalHandoffRequest>("external.handoff")
            .Should().ContainSingle().Subject;
        handoff.Target.Should().Be(Path.Combine(
            temp.SteamRoot, OperatingSystem.IsWindows() ? "steam.exe" : "steam.sh"));
        handoff.Arguments.Should().Equal(
            "-applaunch", "1281930", "-join", "127.0.0.1", "-port", "7777");
        handoff.Name.Should().Be(TerrariaSteamHandoff.TModLoaderStoreAppName);
        handoff.Scheme.Should().BeNull();
        transport.Calls.Should().Contain(call => call.Operation == "external-play.begin");
    }

    private static GuestBootstrapConfig Config(TempRoot temp)
    {
        var moduleDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
        return new GuestBootstrapConfig
        {
            ModuleId = "terraria",
            ModulePath = moduleDir,
            Assembly = "Re.Module.Terraria.dll",
            Entry = "Re.Module.Terraria.TerrariaModule",
            StateRoot = temp.State,
            CacheRoot = temp.Cache,
            ModuleOptions = new GuestModuleOptionsSnapshot
            {
                MachineReadable = true,
                PromptBridge = false,
                IsDaemon = false,
                Configuration = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["RL_TERRARIA_DATA"] = temp.TerrariaData,
                    ["RL_STEAM_ROOT"] = temp.SteamRoot,
                },
                DeclaredSettings = ["RELIB_STEAM_ROOT", "RL_STEAM_ROOT", "RL_TERRARIA_DATA"],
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
                UserName = "terraria-tester",
            },
            Paths = new GuestPathsSnapshot
            {
                Home = temp.Home,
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
                Config = temp.ProductConfig,
                Cache = temp.ProductCache,
                RuntimeRoot = temp.ProductRun,
            },
            AvailableServices =
            [
                "process-query",
                "external-handoff",
                "selected-file",
                "external-play-sessions",
                "game-launch-gate",
                "reconciliation-workflow",
            ],
            Origin = new GuestOriginSnapshot
            {
                ManifestVersion = "0.1.0-pre",
                SchemaVersion = 5,
                GenerationId = "terraria-guest-test",
                Verification = "Signed",
            },
        };
    }

    private static void WriteSteamRoot(TempRoot temp)
    {
        Directory.CreateDirectory(Path.Combine(temp.SteamRoot, "steamapps"));
        var wrapper = Path.Combine(
            temp.SteamRoot, OperatingSystem.IsWindows() ? "steam.exe" : "steam.sh");
        File.WriteAllText(wrapper, OperatingSystem.IsWindows() ? string.Empty : "#!/bin/sh\nexit 0\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                wrapper,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }

    private static void WriteSteamApps(TempRoot temp, bool bootstrapReady)
    {
        WriteSteamRoot(temp);
        var steamApps = Path.Combine(temp.SteamRoot, "steamapps");
        WriteApp(steamApps, 105600, "Terraria", "Terraria");
        var tmod = WriteApp(steamApps, 1281930, "tModLoader", "tModLoader");
        if (!bootstrapReady)
            return;
        Directory.CreateDirectory(Path.Combine(tmod, "dotnet"));
        var logs = Directory.CreateDirectory(Path.Combine(tmod, "tModLoader-Logs"));
        File.WriteAllText(Path.Combine(logs.FullName, "client.log"), "started");
    }

    private static string WriteApp(
        string steamApps,
        uint appId,
        string name,
        string installDir)
    {
        var install = Directory.CreateDirectory(
            Path.Combine(steamApps, "common", installDir)).FullName;
        File.WriteAllText(
            Path.Combine(steamApps, $"appmanifest_{appId}.acf"),
            $$"""
            "AppState"
            {
              "name" "{{name}}"
              "appid" "{{appId}}"
              "installdir" "{{installDir}}"
              "StateFlags" "4"
              "buildid" "999"
              "LastUpdated" "1700000000"
            }
            """);
        return install;
    }

    private static void WriteLocalMod(TempRoot temp, string name)
    {
        var mods = Path.Combine(temp.TerrariaData, "tModLoader", "Mods");
        Directory.CreateDirectory(mods);
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write("TMOD"u8);
            writer.Write("2026.6.3.4");
            writer.Write(new byte[20 + 256 + 4]);
            writer.Write(name);
            writer.Write("1.0.0");
        }
        File.WriteAllBytes(Path.Combine(mods, name + ".tmod"), stream.ToArray());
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

        public FakeGuestHostTransport(TempRoot temp)
        {
            On("process.query", _ => Reply(new ProcessQueryResult(false, [])));
            On("gate.launch", _ => Reply(new LaunchGateDecision(true)));
            On("external.handoff", _ => Reply(new ExternalHandoffResult(true, ProcessId: 777)));
            On("external-play.begin", _ => Reply(new PlaySession(
                "session-1",
                "eco:terraria",
                "Terraria",
                "install",
                "tModLoader",
                null,
                null,
                "tModLoader",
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
            On("reconciliation.install", _ => RawReply(
                """
                {"source":{"value":"eco.terraria"},"subject":{"kind":"eco:terraria/profile","id":"local"},"status":"Succeeded","code":"ok","outcome":"Complete","applied":1,"skipped":0,"failed":[],"declinedStages":[],"recovered":[],"unconsentedSources":[]}
                """));
            On("selected-file.stage-input", arguments =>
            {
                var request = JsonSerializer.Deserialize<SelectedFileStageRequest>(
                    arguments, Json)!;
                Directory.CreateDirectory(request.DestinationRoot);
                var bytes = File.ReadAllBytes(request.SourcePath);
                var path = Path.Combine(
                    Path.GetFullPath(request.DestinationRoot),
                    ".selected-file-stage-" + Guid.NewGuid().ToString("N"));
                File.WriteAllBytes(path, bytes);
                return Reply(new StagedSelectedFile(
                    path,
                    bytes.Length,
                    Convert.ToHexStringLower(SHA256.HashData(bytes))));
            });
            On("selected-file.export-output", arguments =>
            {
                var request = JsonSerializer.Deserialize<SelectedFileExportRequest>(
                    arguments, Json)!;
                var bytes = File.ReadAllBytes(Path.GetFullPath(request.SourcePath));
                var destination = Path.GetFullPath(request.DestinationPath);
                File.WriteAllBytes(destination, bytes);
                return Reply(new ExportedSelectedFile(destination, bytes.Length));
            });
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

        private static string Reply(object? value) =>
            GuestHostReplyCodec.Serialize(new GuestHostCallReply(
                true,
                value is null ? null : JsonSerializer.SerializeToElement(value, Json)));

        private static string RawReply(string json)
        {
            using var document = JsonDocument.Parse(json);
            return GuestHostReplyCodec.Serialize(new GuestHostCallReply(
                true, document.RootElement.Clone()));
        }
    }

    private sealed class TempRoot : IDisposable
    {
        public TempRoot()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "re-terraria-guest-runtime-tests",
                Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(Root);
            State = Path.Combine(Root, "state");
            Cache = Path.Combine(Root, "cache");
            TerrariaData = Path.Combine(Root, "terraria-data");
            SteamRoot = Path.Combine(Root, "steam");
            Home = Path.Combine(Root, "home");
            UserSelected = Path.Combine(Root, "selected");
            ProductData = Path.Combine(Root, "product-data");
            ProductConfig = Path.Combine(Root, "product-config");
            ProductCache = Path.Combine(Root, "product-cache");
            ProductRun = Path.Combine(Root, "product-run");
            foreach (var directory in new[]
                     {
                         State, Cache, TerrariaData, SteamRoot, Home, UserSelected,
                         ProductData, ProductConfig, ProductCache, ProductRun,
                     })
            {
                Directory.CreateDirectory(directory);
            }
        }

        public string Root { get; }

        public string State { get; }

        public string Cache { get; }

        public string TerrariaData { get; }

        public string SteamRoot { get; }

        public string Home { get; }

        public string UserSelected { get; }

        public string ProductData { get; }

        public string ProductConfig { get; }

        public string ProductCache { get; }

        public string ProductRun { get; }

        public static string EnabledFile(TempRoot temp) =>
            Path.Combine(temp.TerrariaData, "tModLoader", "Mods", "enabled.json");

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
