using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Eco.Hytale;
using Re.Eco.Hytale.Tests.Catalog;
using Re.Module.Hytale;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Platform;
using Re.Platform.Local;
using Re.Product;
using Re.Testing;

namespace Re.Eco.Hytale.Tests;

public sealed partial class HytaleModuleTests
{
    [Fact]
    public void ConformancePassesAndEveryCommandIsDeclared()
    {
        var root = TestTree.NewRoot();
        try
        {
            var services = Services(root);
            var report = ModuleConformance.Inspect(new HytaleModule(), services, ModuleKind.Game);
            report.IsValid.Should().BeTrue(
                string.Join("; ", report.Issues.Select(issue => issue.Message)));
            var routes = report.Commands
                .Select(type => type.GetCustomAttributes(typeof(Re.Abi.CommandAttribute), false)
                    .Cast<Re.Abi.CommandAttribute>()
                    .Single().Id)
                .ToArray();
            var declared = typeof(HytaleModule).Assembly.GetTypes()
                .Select(type => type.GetCustomAttributes(
                    typeof(Re.Abi.CommandAttribute), inherit: false))
                .Where(attributes => attributes.Length != 0)
                .Select(attributes => ((Re.Abi.CommandAttribute)attributes[0]).Id)
                .ToArray();
            routes.Should().BeEquivalentTo(declared,
                "assembly scanning must register exactly the attributed commands");
            new HytaleModule().Groups.Should().ContainSingle()
                .Which.Name.Should().Be("hytale");
            new HytaleModule().Groups[0].Rank.Should().Be(31);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task StatusAndSetupLeadToAnOfflinePlayPreview()
    {
        var root = TestTree.NewRoot();
        try
        {
            var game = Path.Combine(root, "game");
            TestTree.Client(game);
            var javaHome = Path.Combine(root, "jre");
            TestTree.Java(javaHome);
            await using var host = await StartAsync(root, game);

            var before = await host.RunAsync("--json", "hytale", "status");
            before.Succeeded.Should().BeTrue(before.StandardOutput + before.StandardError);
            var payload = Payload(before.StandardOutput);
            payload.GetProperty("clientInstalled").GetBoolean().Should().BeTrue();
            payload.GetProperty("instances").GetArrayLength().Should().Be(0);
            payload.GetProperty("next").GetString().Should().Be("rl hytale setup --name NAME");

            var setup = await host.RunAsync(
                "--json", "hytale", "setup", "--name", "Player",
                "--java", HytaleLayout.JavaIn(javaHome));
            setup.Succeeded.Should().BeTrue(setup.StandardOutput + setup.StandardError);
            var setupPayload = Payload(setup.StandardOutput);
            setupPayload.GetProperty("instanceId").GetString().Should().Be("default");
            setupPayload.GetProperty("profileId").GetString().Should().Be("player");
            setupPayload.GetProperty("userDataDirectory").GetString().Should().StartWith(
                Path.Combine(root, "rook-data", "rook", "hytale", "instances", "default", "UserData"));

            var after = await host.RunAsync("--json", "hytale", "status");
            after.Succeeded.Should().BeTrue(after.StandardOutput + after.StandardError);
            var afterPayload = Payload(after.StandardOutput);
            afterPayload.GetProperty("instances").GetArrayLength().Should().Be(1);
            afterPayload.GetProperty("profiles").GetArrayLength().Should().Be(1);
            afterPayload.GetProperty("next").GetString().Should().Be(
                "rl hytale play --allow-launch");

            var preview = await host.RunAsync("hytale", "play");
            preview.Succeeded.Should().BeTrue(preview.StandardOutput + preview.StandardError);
            preview.StandardOutput.Should().Contain("--auth-mode");
            preview.StandardOutput.Should().Contain("offline");
            preview.StandardOutput.Should().Contain("Player");
            var previewText = string.Join(
                ' ',
                preview.StandardOutput.Split(
                    (char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            previewText.Should().Contain("Caveat");
            previewText.Should().Contain("require an offline token");
            preview.StandardOutput.Should().NotContain("--identity-token");
            preview.StandardOutput.Should().NotContain("--session-token");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task LogTailPayloadCarriesParsedLevels()
    {
        var root = TestTree.NewRoot();
        try
        {
            var game = Path.Combine(root, "game");
            TestTree.Client(game);
            var javaHome = Path.Combine(root, "jre");
            TestTree.Java(javaHome);
            await using var host = await StartAsync(root, game);
            var setup = await host.RunAsync(
                "hytale", "setup", "--name", "Player",
                "--java", HytaleLayout.JavaIn(javaHome));
            setup.Succeeded.Should().BeTrue(setup.StandardOutput + setup.StandardError);
            var userData = Path.Combine(
                root, "rook-data", "rook", "hytale", "instances", "default", "UserData");
            Directory.CreateDirectory(Path.Combine(userData, "Logs"));
            await File.WriteAllLinesAsync(
                Path.Combine(userData, "Logs", "latest.log"),
                [
                    "[12:00:00] [main/INFO] started",
                    "[12:00:01] [main/WARN] slow",
                    "[12:00:02] [main/ERROR] failed",
                ]);

            var run = await host.RunAsync(
                "--json", "hytale", "logs", "tail", "--level", "error");

            run.Succeeded.Should().BeTrue(run.StandardOutput + run.StandardError);
            var payload = Payload(run.StandardOutput);
            var entries = payload.GetProperty("entries");
            entries.GetArrayLength().Should().Be(1);
            entries[0].GetProperty("text").GetString().Should().Contain("failed");
            entries[0].GetProperty("level").GetString().Should().Be("error");
            payload.GetProperty("nextCursor").GetInt64().Should().BeGreaterThan(0);
            payload.GetProperty("levels")[0].GetProperty("level").GetString().Should().Be("error");
            payload.GetProperty("levels")[0].GetProperty("count").GetInt32().Should().Be(1);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task LogFollowBackgroundIsRefusedWithATypedCode()
    {
        var root = TestTree.NewRoot();
        try
        {
            await using var host = await StartAsync(root, gameDirectory: null);

            var run = await host.RunAsync("--json", "hytale", "logs", "follow", "--background");

            run.Succeeded.Should().BeFalse();
            var error = Error(run.StandardOutput);
            error.GetProperty("code").GetString().Should().Be("hytale.background-unavailable");
            error.GetProperty("message").GetString().Should().Contain("Background operations");
            run.StandardOutput.Should().NotContain("Run: rl");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CatalogCommandsReturnTypedPayloads()
    {
        var root = TestTree.NewRoot();
        try
        {
            var game = Path.Combine(root, "game");
            TestTree.Client(game);
            var javaHome = Path.Combine(root, "jre");
            TestTree.Java(javaHome);
            var bytes = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            var sha = CatalogFixtures.Sha256(bytes);
            var project = CatalogFixtures.Project(
                "alpha",
                "Alpha",
                CatalogFixtures.File(
                    "a1",
                    "1.0",
                    "alpha.jar",
                    bytes.Length,
                    sha256: sha,
                    downloadUrl: "https://cdn.modifold.com/alpha.jar"));
            var handler = new FakeHandler(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/projects")
                {
                    return CatalogFixtures.Json(
                        $$$"""{"projects":[{{{project}}}],"pagination":{"current_page":1,"total_pages":1}}""");
                }
                if (path == "/projects/alpha")
                    return CatalogFixtures.Json(project);
                if (request.RequestUri.Host == "cdn.modifold.com" && path == "/alpha.jar")
                    return CatalogFixtures.File(bytes);
                return CatalogFixtures.Missing();
            });
            await using var host = await StartAsync(root, game, httpHandler: handler);
            var setup = await host.RunAsync(
                "hytale", "setup", "--name", "Player",
                "--java", HytaleLayout.JavaIn(javaHome));
            setup.Succeeded.Should().BeTrue(setup.StandardOutput + setup.StandardError);

            var search = await host.RunAsync(
                "--json", "hytale", "mods", "search", "alpha");
            search.Succeeded.Should().BeTrue(search.StandardOutput + search.StandardError);
            var searchPayload = Payload(search.StandardOutput);
            searchPayload.GetProperty("page").GetInt32().Should().Be(1);
            var found = searchPayload.GetProperty("projects").EnumerateArray()
                .Should().ContainSingle().Subject;
            found.GetProperty("source").GetString().Should().Be("modifold");
            found.GetProperty("id").GetString().Should().Be("alpha");
            found.GetProperty("title").GetString().Should().Be("Alpha");

            var info = await host.RunAsync(
                "--json", "hytale", "mods", "info", "modifold:alpha");
            info.Succeeded.Should().BeTrue(info.StandardOutput + info.StandardError);
            var infoPayload = Payload(info.StandardOutput);
            infoPayload.GetProperty("id").GetString().Should().Be("alpha");
            infoPayload.GetProperty("files")[0].GetProperty("id").GetString().Should().Be("a1");

            var files = await host.RunAsync(
                "--json", "hytale", "mods", "files", "modifold:alpha");
            files.Succeeded.Should().BeTrue(files.StandardOutput + files.StandardError);
            var filesPayload = Payload(files.StandardOutput);
            filesPayload.GetProperty("project").GetString().Should().Be("modifold:alpha");
            filesPayload.GetProperty("files")[0].GetProperty("fileName").GetString()
                .Should().Be("alpha.jar");

            var plan = await host.RunAsync(
                "--json", "hytale", "mods", "plan", "--select", "modifold:alpha",
                "--instance", "default");
            plan.Succeeded.Should().BeTrue(plan.StandardOutput + plan.StandardError);
            var planPayload = Payload(plan.StandardOutput);
            planPayload.GetProperty("canApply").GetBoolean().Should().BeTrue();
            planPayload.GetProperty("packages").GetArrayLength().Should().Be(1);

            var install = await host.RunAsync(
                "--json", "hytale", "mods", "install", "--select", "modifold:alpha",
                "--instance", "default", "--allow-download", "--yes");
            install.Succeeded.Should().BeTrue(install.StandardOutput + install.StandardError);
            var installPayload = Payload(install.StandardOutput);
            installPayload.GetProperty("mods").GetArrayLength().Should().Be(1);
            installPayload.GetProperty("changes").GetArrayLength().Should().Be(1);

            var disable = await host.RunAsync(
                "--json", "hytale", "mods", "disable", "alpha.jar",
                "--instance", "default", "--yes");
            disable.Succeeded.Should().BeTrue(disable.StandardOutput + disable.StandardError);
            var disabledPayload = Payload(disable.StandardOutput);
            disabledPayload.GetProperty("instanceId").GetString().Should().Be("default");
            disabledPayload.GetProperty("enabled").GetBoolean().Should().BeFalse();

            var enable = await host.RunAsync(
                "--json", "hytale", "mods", "enable", "alpha.jar",
                "--instance", "default", "--yes");
            enable.Succeeded.Should().BeTrue(enable.StandardOutput + enable.StandardError);
            Payload(enable.StandardOutput).GetProperty("enabled").GetBoolean().Should().BeTrue();

            var update = await host.RunAsync(
                "--json", "hytale", "mods", "update", "--instance", "default",
                "--allow-download", "--yes");
            update.Succeeded.Should().BeTrue(update.StandardOutput + update.StandardError);
            Payload(update.StandardOutput).GetProperty("mods").GetArrayLength().Should().Be(1);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PlayRunsThroughTheSupervisedLaunchWorkflow()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = TestTree.NewRoot();
        try
        {
            var game = Path.Combine(root, "game");
            TestTree.Client(game);
            var client = HytaleLayout.ClientExecutable(game);
            File.WriteAllText(client, "#!/bin/sh\nexit 0\n");
            File.SetUnixFileMode(
                client,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var javaHome = Path.Combine(root, "jre");
            TestTree.Java(javaHome);
            await using var host = await StartAsync(root, game);
            await host.RunAsync(
                "hytale", "setup", "--name", "Player", "--java", HytaleLayout.JavaIn(javaHome));

            var run = await host.RunAsync("--json", "hytale", "play", "--allow-launch");
            run.Succeeded.Should().BeTrue(run.StandardOutput + run.StandardError);
            var payload = Payload(run.StandardOutput);
            payload.GetProperty("started").GetBoolean().Should().BeTrue();
            payload.GetProperty("exitCode").GetInt32().Should().Be(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PlayStopsWhenTheComposedLaunchGateBlocks()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = TestTree.NewRoot();
        try
        {
            var game = Path.Combine(root, "game");
            TestTree.Client(game);
            var client = HytaleLayout.ClientExecutable(game);
            var marker = Path.Combine(root, "launched");
            File.WriteAllText(client, $"#!/bin/sh\necho launched > '{marker}'\nexit 0\n");
            File.SetUnixFileMode(
                client,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var javaHome = Path.Combine(root, "jre");
            TestTree.Java(javaHome);
            var gate = new ScriptedLaunchGate(new LaunchGateDecision(
                false,
                "The interrupted content deployment could not be recovered.",
                "rl content status --instance default"));
            await using var host = await StartAsync(root, game, launchGate: gate);
            await host.RunAsync(
                "hytale", "setup", "--name", "Player", "--java", HytaleLayout.JavaIn(javaHome));

            var run = await host.RunAsync("--json", "hytale", "play", "--allow-launch");

            run.Succeeded.Should().BeFalse();
            using var document = JsonDocument.Parse(run.StandardOutput.Trim());
            var data = document.RootElement.GetProperty("data");
            data.GetProperty("launch").GetString().Should().Be("refused");
            data.GetProperty("next").GetString()
                .Should().Be("rl content status --instance default");
            var error = Error(run.StandardOutput);
            error.GetProperty("code").GetString().Should().Be("hytale.launch-blocked");
            error.GetProperty("message").GetString()
                .Should().Contain("could not be recovered")
                .And.NotContain("rl content status");
            gate.Calls.Should().Be(1);
            gate.GameIds.Should().Equal("eco:hytale");
            gate.InstanceIds.Should().Equal("default");
            File.Exists(marker).Should().BeFalse("the blocked gate must not start the client");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PlayLaunchesAndSurfacesWarningsWhenTheComposedLaunchGateAllows()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = TestTree.NewRoot();
        try
        {
            var game = Path.Combine(root, "game");
            TestTree.Client(game);
            var client = HytaleLayout.ClientExecutable(game);
            File.WriteAllText(client, "#!/bin/sh\nexit 0\n");
            File.SetUnixFileMode(
                client,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var javaHome = Path.Combine(root, "jre");
            TestTree.Java(javaHome);
            var gate = new ScriptedLaunchGate(new LaunchGateDecision(true)
            {
                Warnings = ["The interrupted deployment was completed."],
            });
            await using var host = await StartAsync(root, game, launchGate: gate);
            await host.RunAsync(
                "hytale", "setup", "--name", "Player", "--java", HytaleLayout.JavaIn(javaHome));

            var run = await host.RunAsync("--json", "hytale", "play", "--allow-launch");

            run.Succeeded.Should().BeTrue(run.StandardOutput + run.StandardError);
            using var document = JsonDocument.Parse(run.StandardOutput.Trim());
            var data = document.RootElement.GetProperty("data");
            data.GetProperty("started").GetBoolean().Should().BeTrue();
            data.GetProperty("warnings").EnumerateArray()
                .Select(warning => warning.GetString())
                .Should().Contain(warning =>
                    warning!.Contains("interrupted deployment was completed"));
            gate.Calls.Should().Be(1);
            gate.GameIds.Should().Equal("eco:hytale");
            gate.InstanceIds.Should().Equal("default");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AFakeClientOfflineTokenRefusalIsReportedAsAFailedPlay()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = TestTree.NewRoot();
        try
        {
            var game = Path.Combine(root, "game");
            TestTree.Client(game);
            var client = HytaleLayout.ClientExecutable(game);
            File.WriteAllText(
                client,
                "#!/bin/sh\necho 'Hytale client refused: an offline token is required.' 1>&2\nexit 3\n");
            File.SetUnixFileMode(
                client,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var javaHome = Path.Combine(root, "jre");
            TestTree.Java(javaHome);
            await using var host = await StartAsync(root, game);
            await host.RunAsync(
                "hytale", "setup", "--name", "Player", "--java", HytaleLayout.JavaIn(javaHome));

            var run = await host.RunAsync("--json", "hytale", "play", "--allow-launch");

            run.Succeeded.Should().BeFalse(
                "a client that refuses the offline identity must not read as a successful launch");
            run.ExitCode.Should().NotBe(0);
            run.StandardError.Should().StartWith("rl: error:")
                .And.Contain("process exited with code 3");
            using var document = JsonDocument.Parse(run.StandardOutput.Trim());
            document.RootElement.GetProperty("status").GetString().Should().Be("Failure");
            var error = Error(run.StandardOutput);
            error.GetProperty("code").GetString().Should().Be("hytale.launch-failed");
            error.GetProperty("message").GetString().Should().Contain("process exited with code 3");
            error.GetProperty("details").GetProperty("diagnostics").GetString()!
                .Contains("offline token", StringComparison.OrdinalIgnoreCase).Should().BeTrue();
            var payload = document.RootElement.GetProperty("data");
            payload.GetProperty("started").GetBoolean().Should().BeTrue();
            payload.GetProperty("exitCode").GetInt32().Should().Be(3);
            payload.GetProperty("online").GetBoolean().Should().BeFalse();
            payload.GetProperty("diagnostics").GetString()!
                .Contains("offline token", StringComparison.OrdinalIgnoreCase).Should().BeTrue();
            payload.GetProperty("error").GetString().Should().Contain("process exited with code 3");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task GameStatusAndDoctorReadTheSameLocalState()
    {
        var root = TestTree.NewRoot();
        try
        {
            var game = Path.Combine(root, "game");
            TestTree.Client(game);
            var javaHome = Path.Combine(root, "jre");
            TestTree.Java(javaHome);
            await using var host = await StartAsync(root, game);
            await host.RunAsync(
                "hytale", "setup", "--name", "Player", "--java", HytaleLayout.JavaIn(javaHome));

            var gameStatus = host.Games.Should().ContainSingle().Subject;
            gameStatus.Id.Should().Be("eco:hytale");
            gameStatus.DisplayName.Should().Be("Hytale");
            var status = await gameStatus.InspectAsync();
            status.Id.Should().Be("eco:hytale");
            status.Ready.Should().BeTrue(
                string.Join("; ", status.Steps.Select(step => step.Label)));
            status.Capabilities.HasMods.Should().BeTrue();
            status.Capabilities.UsesAccounts.Should().BeTrue();
            status.Capabilities.ManagesInstall.Should().BeTrue();
            status.Capabilities.CanLaunch.Should().BeTrue();
            status.Capabilities.SupervisesProcess.Should().BeTrue(
                "Hytale's native client is started and waited on by the launcher");
            status.Capabilities.ContributesInstances.Should().BeTrue();
            status.Capabilities.ExternalStores.Should().Equal("hytale");
            status.OwningStore.Should().Be("hytale");
            status.Source.Should().Be(GameCardSources.Module);
            status.Kind.Should().Be(ModuleKinds.Game);
            gameStatus.Should().BeAssignableTo<IExternalStoreGame>()
                .Which.ExternalStores.Should().Equal("hytale");
            status.InstallState.Should().Be(LauncherGameInstallState.Installed);
            status.InstallEvidence.Should().NotBeNull();
            status.InstallEvidence!.Source.Should().Be("hytale-client");
            status.SelectedInstanceId.Should().Be("default");
            status.SelectedAccountId.Should().BeNull();
            var target = status.Targets.Should().ContainSingle().Subject;
            target.Id.Should().Be("default");
            target.Kind.Should().Be(GameTargetKind.Instance);
            target.Rules.CanCreate.Should().BeTrue();
            target.Rules.CanDelete.Should().BeTrue();
            target.HasCapability(GameTargetCapabilities.Content).Should().BeTrue();
            target.Facts["launch.kind"].Should().Be(HytalePlugin.Kind);
            target.Facts.Should().NotContainKey("launch.subject");
            target.Rules.AllowsAutoApply.Should().BeFalse();
            status.SelectedIdentity.Should().NotBeNull();
            status.SelectedIdentity!.Kind.Should().Be(LauncherIdentityKinds.Profile);
            status.SelectedIdentity.Id.Should().Be("player");
            status.SelectedIdentity.DisplayName.Should().Be("Player");
            status.NextCommand.Should().NotBeNull();
            status.NextCommand!.Route.Should().Be("hytale play");
            status.NextCommand.Arguments.Should().Equal("--allow-launch");
            (gameStatus as IContentApply).Should().NotBeNull();

            var instance = status.Instances.Should().ContainSingle().Subject;
            instance.Id.Should().Be("default");
            instance.GameId.Should().Be("eco:hytale");
            instance.GameVersion.Should().Be("release");
            instance.Selected.Should().BeTrue();
            instance.Installed.Should().BeTrue();
            instance.PendingInstall.Should().BeFalse();
            instance.AccountId.Should().Be("player");
            instance.Facts.Should().ContainKeys(
                "branch", "build", "source", "kind", "mods", "worlds", "java", "account");
            instance.Facts["branch"].Should().Be("release");
            instance.Facts["build"].Should().Be("latest");
            instance.Activity.Should().NotBeNull();
            instance.Activity!.Running.Should().BeFalse();
            instance.Activity.PlayedSeconds.Should().Be(0);
            instance.Metadata.Should().NotBeNull();
            instance.Metadata!.Order.Should().Be(0);
            instance.Metadata.Description.Should().BeNull();

            var content = gameStatus as IContentGame;
            content.Should().NotBeNull();
            var profilesByInstance = await content!.ListProfilesAsync();
            profilesByInstance.Should().ContainSingle();
            profilesByInstance[0].GameId.Should().Be("eco:hytale");
            profilesByInstance[0].Sources.Should().Contain(source =>
                source.Prefix == "https://api.modifold.com");

            var saves = gameStatus as ISaveGame;
            saves.Should().NotBeNull();
            var saveSets = await saves!.ListAsync();
            saveSets.Should().ContainSingle();
            saveSets[0].Roots.Should().ContainSingle(root => root.Id == "saves");

            var diagnostics = gameStatus as IDiagnostics;
            diagnostics.Should().NotBeNull();
            (await diagnostics!.ListSourcesAsync("default")).Should().BeEmpty(
                "the test instance has no log yet");

            var probe = host.DoctorProbes.Should().ContainSingle().Subject;
            var findings = await probe.InspectAsync();
            findings.Should().NotContain(finding =>
                finding.Severity == Re.Application.Doctor.DoctorSeverity.Error);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task BackupDeclaresInstanceUserDataAndExcludesLogs()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var saves = Path.Combine(instance.UserDataDirectory, "Saves", "World");
            var mods = Path.Combine(instance.UserDataDirectory, "Mods");
            var logs = Path.Combine(instance.UserDataDirectory, "logs");
            Directory.CreateDirectory(saves);
            Directory.CreateDirectory(mods);
            Directory.CreateDirectory(logs);
            var crashReports = Path.Combine(instance.UserDataDirectory, "CrashReports");
            var skins = Path.Combine(instance.UserDataDirectory, "CachedPlayerSkins");
            Directory.CreateDirectory(crashReports);
            Directory.CreateDirectory(skins);
            File.WriteAllText(Path.Combine(saves, "level.dat"), "world");
            File.WriteAllText(Path.Combine(mods, "Mod.jar"), "mod");
            File.WriteAllText(Path.Combine(logs, "client.log"), "log");
            File.WriteAllText(Path.Combine(crashReports, "crash.log"), "crash");
            File.WriteAllText(Path.Combine(skins, "skin.png"), "skin");

            var backup = new HytaleGameStatus(game)
                .Should().BeAssignableTo<IBackupGame>().Subject;
            var set = (await backup.DescribeBackupAsync()).Should().ContainSingle().Subject;

            set.Id.Should().Be("play");
            set.Root.Should().Be(instance.UserDataDirectory);
            set.Items.Should().Contain(item =>
                item.SourcePath == Path.Combine(instance.UserDataDirectory, "Saves")
                && item.Class == BackupContentClass.LocalContent);
            set.Items.Should().Contain(item =>
                item.SourcePath == Path.Combine(instance.UserDataDirectory, "logs")
                && item.Class == BackupContentClass.Excluded);
            set.Items.Should().Contain(item =>
                item.SourcePath == crashReports
                && item.Class == BackupContentClass.Excluded);
            set.Items.Should().Contain(item =>
                item.SourcePath == skins
                && item.Class == BackupContentClass.Excluded);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ImportsHyPrismInstancesAndOfflineProfiles()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            var hyprism = TestTree.Hyprism(data, "2f3a9c11", "Hy World");
            await using var host = await StartAsync(root, gameDirectory: null, rootSetting: hyprism);

            var run = await host.RunAsync("--json", "hytale", "import-hyprism");
            run.Succeeded.Should().BeTrue(run.StandardOutput + run.StandardError);
            var payload = Payload(run.StandardOutput);
            payload.GetProperty("instancesAdded").GetInt32().Should().Be(1);
            payload.GetProperty("profilesAdded").GetInt32().Should().Be(1);

            var list = await host.RunAsync("--json", "hytale", "instance", "list");
            list.Succeeded.Should().BeTrue(list.StandardOutput + list.StandardError);
            Payload(list.StandardOutput).GetProperty("instances").GetArrayLength().Should().Be(1);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AddsListsAndRemovesAUserMirror()
    {
        var root = TestTree.NewRoot();
        try
        {
            var descriptor = Path.Combine(root, "community.mirror.json");
            File.WriteAllText(descriptor, """
                {
                  "SourceType": "pattern",
                  "Pattern": {
                    "BaseUrl": "https://mirror.test",
                    "FullBuildUrl": "{base}/builds/{version}.pwr",
                    "VersionDiscovery": { "Method": "static-list", "StaticVersions": [4] }
                  }
                }
                """);
            await using var host = await StartAsync(root, gameDirectory: null);
            var add = await host.RunAsync(
                "--json", "hytale", "mirror", "add", "Community", descriptor);
            add.Succeeded.Should().BeTrue(add.StandardOutput + add.StandardError);
            var added = Payload(add.StandardOutput);
            added.GetProperty("id").GetString().Should().Be("community");

            var list = await host.RunAsync("--json", "hytale", "mirror", "list");
            list.Succeeded.Should().BeTrue(list.StandardOutput + list.StandardError);
            Payload(list.StandardOutput).GetProperty("mirrors").GetArrayLength().Should().Be(1);

            var remove = await host.RunAsync(
                "--json", "hytale", "mirror", "remove", "community", "--yes");
            remove.Succeeded.Should().BeTrue(remove.StandardOutput + remove.StandardError);

            var empty = await host.RunAsync("--json", "hytale", "mirror", "list");
            Payload(empty.StandardOutput).GetProperty("mirrors").GetArrayLength().Should().Be(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InstallsAnArchiveAndFindsItThroughStatus()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "hytale.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                using (var client = new StreamWriter(
                    zip.CreateEntry("Client/HytaleClient").Open()))
                {
                    client.Write("client");
                }
                using var assets = new StreamWriter(zip.CreateEntry("Assets.zip").Open());
                assets.Write("assets");
            }

            var data = Path.Combine(root, "rook-data", "Hytale");
            await using var host = await StartAsync(root, gameDirectory: null, rootSetting: data);
            var install = await host.RunAsync(
                "--json", "hytale", "install", "--archive", archive);
            install.Succeeded.Should().BeTrue(install.StandardOutput + install.StandardError);
            var payload = Payload(install.StandardOutput);
            payload.GetProperty("clientExecutable").GetString().Should().Be(
                HytaleLayout.ClientExecutable(Path.Combine(
                    data, "install", "release", "package", "game", "latest")));
            payload.GetProperty("next").GetString().Should().Be("rl hytale setup --name <name>");

            var status = await host.Games.Single().InspectAsync();
            status.InstallState.Should().Be(LauncherGameInstallState.Installed);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InstallsFromAnAutomaticallySelectedMirror()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "mirror.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                using (var client = new StreamWriter(
                    zip.CreateEntry("Client/HytaleClient").Open()))
                {
                    client.Write("client");
                }
                using var assets = new StreamWriter(zip.CreateEntry("Assets.zip").Open());
                assets.Write("assets");
            }

            var bytes = await File.ReadAllBytesAsync(archive);
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            await using var server = new LoopbackArchiveServer(bytes);
            var descriptor = Path.Combine(root, "community.mirror.json");
            await File.WriteAllTextAsync(
                descriptor,
                $$"""
                {
                  "Priority": 10,
                  "Pattern": {
                    "BaseUrl": "{{server.BaseUrl}}",
                    "FullBuildUrl": "{{server.BaseUrl}}build.zip",
                    "Sha256": "{{hash}}",
                    "VersionDiscovery": { "Method": "static-list", "StaticVersions": [9] }
                  }
                }
                """);
            var data = Path.Combine(root, "Hytale");
            await using var host = await StartAsync(
                root, gameDirectory: null, rootSetting: data);
            var add = await host.RunAsync(
                "--json", "hytale", "mirror", "add", "Community", descriptor);
            add.Succeeded.Should().BeTrue(add.StandardOutput + add.StandardError);

            var install = await host.RunAsync(
                "--json", "hytale", "install", "--mirror", "auto", "--allow-download");

            install.Succeeded.Should().BeTrue(install.StandardOutput + install.StandardError);
            var payload = Payload(install.StandardOutput);
            payload.GetProperty("version").GetString().Should().Be("9");
            payload.GetProperty("mirror").GetString().Should().Contain("Community");
            var clientPath = payload.GetProperty("clientExecutable").GetString()!;
            File.Exists(clientPath).Should().BeTrue();
            clientPath.Should().StartWith(data);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class LoopbackArchiveServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly byte[] _archive;
        private readonly Task _serve;

        public LoopbackArchiveServer(byte[] archive)
        {
            _archive = archive;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = $"http://127.0.0.1:{port}/";
            _serve = ServeAsync();
        }

        public string BaseUrl { get; }

        private async Task ServeAsync()
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync();
                }
                catch (Exception exception) when (exception is SocketException
                    or ObjectDisposedException)
                {
                    return;
                }

                using (client)
                {
                    var stream = client.GetStream();
                    var request = new byte[8192];
                    _ = await stream.ReadAsync(request);
                    var header = System.Text.Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Length: {_archive.Length}\r\n"
                        + "Connection: close\r\n\r\n");
                    await stream.WriteAsync(header);
                    await stream.WriteAsync(_archive);
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            try
            {
                await _serve;
            }
            catch (Exception exception) when (exception is SocketException
                or ObjectDisposedException)
            {
            }
        }
    }

    private static ModuleServices Services(
        string root,
        bool provideOptions = true,
        IGameLaunchGate? launchGate = null,
        HttpMessageHandler? httpHandler = null,
        int javaMajor = 25,
        TestAccounts? accounts = null)
    {
        var services = new ModuleServices();
        services.Provide<IStore>(new InMemoryStore());
        services.Provide<IJavaRuntimeProbe>(TestTree.Probe(javaMajor));
        if (accounts is not null)
            accounts.ProvideTo(services);
        services.Provide(httpHandler is null ? new HttpClient() : new HttpClient(httpHandler));
        if (launchGate is not null)
            services.Provide<IGameLaunchGate>(launchGate);
        services.Provide(new ProductPaths(
            Path.Combine(root, "rook-data"),
            Path.Combine(root, "rook-config"),
            Path.Combine(root, "rook-cache")));
        if (provideOptions)
        {
            services.Provide(new ModuleOptions(
                false,
                null,
                new Dictionary<string, string>(StringComparer.Ordinal))
                .WithSettings(Settings));
        }
        return services;
    }

    private static async Task<ModuleTestHost> StartAsync(
        string root,
        string? gameDirectory,
        string? rootSetting = null,
        IGameLaunchGate? launchGate = null,
        HttpMessageHandler? httpHandler = null,
        int javaMajor = 25,
        TestAccounts? accounts = null)
    {
        var configuration = new Dictionary<string, string>(StringComparer.Ordinal);
        if (gameDirectory is not null)
            configuration["RL_HYTALE_GAME_DIR"] = gameDirectory;
        if (rootSetting is not null)
            configuration["RL_HYTALE_ROOT"] = rootSetting;
        return await ModuleTestHost.StartAsync(
            new HytaleModule(),
            new ModuleTestHostOptions
            {
                Services = Services(
                    root, provideOptions: false, launchGate: launchGate,
                    httpHandler: httpHandler, javaMajor: javaMajor, accounts: accounts),
                Configuration = configuration,
                Settings = Settings,
                TrustLevel = TrustLevel.Unsigned,
            });
    }

    private static readonly string[] Settings =
    [
        "RL_HYTALE_ROOT",
        "RL_HYTALE_GAME_DIR",
        "RL_HYTALE_USER_DATA",
        "RL_HYTALE_JAVA",
        "RL_HYTALE_CURSEFORGE_KEY",
    ];

    private static JsonElement Payload(string output)
    {
        using var document = JsonDocument.Parse(output.Trim());
        return document.RootElement.GetProperty("data").Clone();
    }

    private static JsonElement Error(string output)
    {
        using var document = JsonDocument.Parse(output.Trim());
        return document.RootElement.GetProperty("diagnostics").EnumerateArray()
            .FirstOrDefault(diagnostic =>
                diagnostic.TryGetProperty("severity", out var severity)
                && string.Equals(severity.GetString(), "Error", StringComparison.Ordinal))
            .Clone();
    }

    [Fact]
    public async Task TheGameContributionCarriesTheUpdateCapability()
    {
        var root = TestTree.NewRoot();
        try
        {
            var game = Path.Combine(root, "game");
            TestTree.Client(game);
            var javaHome = Path.Combine(root, "jre");
            TestTree.Java(javaHome);
            await using var host = await StartAsync(root, game);
            await host.RunAsync(
                "hytale", "setup", "--name", "Player", "--java", HytaleLayout.JavaIn(javaHome));

            var contribution = host.Games.Should().ContainSingle().Subject;
            var update = contribution.Should().BeAssignableTo<IContentUpdate>().Subject;

            var check = await update.CheckAsync(null);

            check.GameId.Should().Be("eco:hytale");
            check.Available.Should().BeFalse();
            // The fixture client carries no readable build, so the adapter refuses to guess a
            // compatible file instead of claiming the mods are current.
            check.Changes.Should().ContainSingle()
                .Which.Should().Contain("no detectable Hytale version");
            check.Summary.Should().Contain("No catalog mod can move");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TheContributionCarriesEditCaptureAndAShareAdapter()
    {
        var root = TestTree.NewRoot();
        try
        {
            var game = Path.Combine(root, "game");
            TestTree.Client(game);
            await using var host = await StartAsync(root, game);

            var contribution = host.Games.Should().ContainSingle().Subject;
            contribution.Should().BeAssignableTo<IContentEdit>();
            contribution.Should().BeAssignableTo<ICaptureSource>();
            host.ShareGames.Find(HytaleGameStatus.EcosystemId).Should()
                .NotBeNull()
                .And.BeOfType<HytaleShareGame>();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class ScriptedLaunchGate(LaunchGateDecision decision) : IGameLaunchGate
    {
        public int Calls { get; private set; }

        public List<string> GameIds { get; } = [];

        public List<string?> InstanceIds { get; } = [];

        public Task<LaunchGateDecision> PrepareLaunchAsync(
            string gameId,
            string? instanceId,
            CancellationToken ct = default)
        {
            Calls++;
            GameIds.Add(gameId);
            InstanceIds.Add(instanceId);
            return Task.FromResult(decision);
        }
    }
}
