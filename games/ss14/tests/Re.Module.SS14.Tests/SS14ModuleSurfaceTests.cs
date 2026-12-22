using System.IO.Compression;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Eco.SS14;
using Re.Product;

namespace Re.Module.SS14.Tests;

public sealed class SS14ModuleSurfaceTests
{
    [Fact]
    public async Task HubListingMergesFavoritesAndCarriesWarnings()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { NoDefaultHubs = true });
        await fixture.Ok("--json", "ss14", "hub", "add", "Hub", "https://hub.test/");
        fixture.Http.Map(
            "https://hub.test/api/servers",
            JsonSerializer.Serialize(new[]
            {
                new
                {
                    address = "ss14://play.example:1212",
                    statusData = new
                    {
                        name = "Play",
                        players = 7,
                        soft_max_players = 20,
                        tags = new[] { "lang:en", "region:eu_w" },
                    },
                },
            }),
            contentType: "application/json");

        var listed = await fixture.Ok("--json", "ss14", "servers");
        var payload = SS14ModuleFixture.Payload(listed.StandardOutput);
        payload.GetProperty("warnings").GetArrayLength().Should().Be(0);
        var server = payload.GetProperty("servers")[0];
        server.GetProperty("address").GetString().Should().Be("ss14://play.example");
        server.GetProperty("name").GetString().Should().Be("Play");
        server.GetProperty("players").GetInt32().Should().Be(7);
        server.GetProperty("source").GetString().Should().Be("hub:hub");

        await fixture.Ok("--json", "ss14", "favorite", "add", "ss14://play.example:1212");
        var favorites = await fixture.Ok(
            "--json", "ss14", "servers", "--favorites", "--offline");
        var favoritePayload = SS14ModuleFixture.Payload(favorites.StandardOutput);
        favoritePayload.GetProperty("servers").GetArrayLength().Should().Be(1);
        favoritePayload.GetProperty("servers")[0].GetProperty("favorite").GetBoolean()
            .Should().BeTrue();
        fixture.Http.Requests.Should().ContainSingle(
            "the offline favorite listing must not fetch the hub again");
    }

    [Fact]
    public async Task HubFailureIsAWarningBesideAnEmptyListNotAFailedCommand()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { NoDefaultHubs = true });
        await fixture.Ok("--json", "ss14", "hub", "add", "Hub", "https://hub.test/");
        fixture.Http.Map(
            "https://hub.test/api/servers",
            "offline",
            status: System.Net.HttpStatusCode.BadGateway);

        var listed = await fixture.Ok("--json", "ss14", "servers");
        var payload = SS14ModuleFixture.Payload(listed.StandardOutput);
        payload.GetProperty("servers").GetArrayLength().Should().Be(0);
        payload.GetProperty("warnings").GetArrayLength().Should().Be(1);
        payload.GetProperty("warnings")[0].GetString().Should().Contain("Hub");
    }

    [Fact]
    public async Task ServerShowReturnsTypedBuildAndLiveStatus()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { NoDefaultHubs = true });
        fixture.MapServer("ss14://play.example:1212");

        var run = await fixture.Ok(
            "--json", "ss14", "server", "ss14://play.example:1212");
        var payload = SS14ModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("address").GetString().Should().Be("ss14://play.example");
        payload.GetProperty("name").GetString().Should().Be("Play");
        payload.GetProperty("players").GetInt32().Should().Be(7);
        payload.GetProperty("softMaxPlayers").GetInt32().Should().Be(20);
        payload.GetProperty("authMode").GetString().Should().Be("Optional");
        payload.GetProperty("engineVersion").GetString().Should().Be("298.0.0");
        payload.GetProperty("forkId").GetString().Should().Be("test-fork");
        payload.GetProperty("map").GetString().Should().Be("TestMap");
        payload.GetProperty("runLevel").GetInt32().Should().Be(1);
        payload.GetProperty("source").GetString().Should().Be("direct");
        payload.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString())
            .Should().Contain("region:eu_w");
        payload.GetProperty("links")[0].GetProperty("name").GetString().Should().Be("Site");
        fixture.Http.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task ServerShowRefusesUnreachableAndBuildlessServers()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { NoDefaultHubs = true });

        var unreachable = await fixture.Host.RunAsync(
            "--json", "ss14", "server", "ss14://missing.example:1212");
        unreachable.Succeeded.Should().BeFalse();
        SS14ModuleFixture.Error(unreachable.StandardOutput).GetProperty("code").GetString()
            .Should().Be("ss14.server-unreachable");

        fixture.MapServer("ss14://empty.example:1212", includeBuild: false);
        var buildless = await fixture.Host.RunAsync(
            "--json", "ss14", "server", "ss14://empty.example:1212");
        buildless.Succeeded.Should().BeFalse();
        SS14ModuleFixture.Error(buildless.StandardOutput).GetProperty("code").GetString()
            .Should().Be("ss14.server-no-build");
    }

    [Fact]
    public async Task InvalidAddressesRefuseBeforeAnyRequest()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { NoDefaultHubs = true });

        var run = await fixture.Host.RunAsync(
            "--json", "ss14", "server", "https://not-an-ss14-address");
        run.Succeeded.Should().BeFalse();
        SS14ModuleFixture.Error(run.StandardOutput).GetProperty("code").GetString()
            .Should().Be("ss14.invalid-address");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task PlayRefusesARequiredAccountBeforePlanningOrWriting()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { NoDefaultHubs = true });
        fixture.MapServer("ss14://auth.example:1212", authMode: "Required");

        var run = await fixture.Host.RunAsync(
            "--json", "ss14", "play", "ss14://auth.example:1212");

        run.Succeeded.Should().BeFalse();
        SS14ModuleFixture.Error(run.StandardOutput).GetProperty("code").GetString()
            .Should().Be("ss14.auth-required");
        fixture.Http.Requests.Should().HaveCount(2);
        File.Exists(Path.Combine(fixture.Root, "content.db")).Should().BeFalse(
            "the refusal precedes content planning");
    }

    [Fact]
    public async Task PlayRefusesAChangedPolicyThenConsentsWithoutDownloading()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { NoDefaultHubs = true });
        fixture.MapPolicyServer("ss14://policy.example:1212", "privacy", "2.0");

        var refused = await fixture.Host.RunAsync(
            "--json", "ss14", "play", "ss14://policy.example:1212");
        refused.Succeeded.Should().BeFalse();
        var error = SS14ModuleFixture.Error(refused.StandardOutput);
        error.GetProperty("code").GetString().Should().Be("ss14.privacy-policy");
        error.GetProperty("details").GetProperty("version").GetString().Should().Be("2.0");
        error.GetProperty("message").GetString().Should().NotContain("rl ss14");
        SS14ModuleFixture.Payload(refused.StandardOutput).GetProperty("next").GetString()
            .Should().Contain("--accept-policy");

        var accepted = await fixture.Ok(
            "--json", "ss14", "play", "ss14://policy.example:1212", "--accept-policy");
        var payload = SS14ModuleFixture.Payload(accepted.StandardOutput);
        payload.GetProperty("preview").GetBoolean().Should().BeTrue();
        payload.GetProperty("next").GetString().Should().Contain("--allow-download");
        payload.GetProperty("environment").GetProperty("engineVersion").GetString()
            .Should().Be("298.0.0");

        var document = await fixture.Host.Store
            .GetAsync<SS14StateDocument>(new EntityRef("ss14.state", "root"));
        document!.AcceptedPolicies["privacy"].Should().Be("2.0");
        File.Exists(Path.Combine(fixture.Root, "content.db")).Should().BeFalse(
            "a preview without --allow-download must not create the content database");
        fixture.Http.Requests.Should().OnlyContain(request =>
            request.RequestUri!.AbsolutePath == "/info"
            || request.RequestUri.AbsolutePath == "/status");
    }

    [Fact]
    public async Task EngineInstallRefusesBeforeTheManifestWithoutConsent()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();

        var run = await fixture.Host.RunAsync(
            "--json", "ss14", "engine", "install", "298.0.0");

        run.Succeeded.Should().BeFalse(run.StandardOutput + run.StandardError);
        SS14ModuleFixture.Error(run.StandardOutput).GetProperty("code").GetString()
            .Should().Be("ss14.engine-download-consent");
        fixture.Http.Requests.Should().BeEmpty(
            "the refusal must precede the upstream manifest read");
        EngineFiles(fixture).Should().BeEmpty();
    }

    [Fact]
    public async Task EngineModuleInstallRefusesBeforeTheManifestWithoutConsent()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();
        SeedEngine(fixture, "298.0.0");

        var run = await fixture.Host.RunAsync(
            "--json", "ss14", "engine", "install", "298.0.0",
            "--module", "Robust.Client.WebView");

        run.Succeeded.Should().BeFalse();
        SS14ModuleFixture.Error(run.StandardOutput).GetProperty("code").GetString()
            .Should().Be("ss14.module-download-consent");
        fixture.Http.Requests.Should().BeEmpty(
            "the module manifest must not be read without --allow-download");
    }

    [Fact]
    public async Task EngineRemoveReachesItsCommandAndRefusesWithoutConfirmation()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();
        SeedEngine(fixture, "298.0.0");

        var run = await fixture.Host.RunAsync(
            "--json", "ss14", "engine", "remove", "298.0.0");

        run.Succeeded.Should().BeFalse(run.StandardOutput + run.StandardError);
        SS14ModuleFixture.Error(run.StandardOutput).GetProperty("code").GetString()
            .Should().Be("ss14.confirm-required");
        EngineFiles(fixture).Should().NotBeEmpty();
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ContentMaintenanceIsLocalAndTyped()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();

        var list = await fixture.Ok("--json", "ss14", "content", "list");
        SS14ModuleFixture.Payload(list.StandardOutput).GetProperty("versions").GetArrayLength()
            .Should().Be(0);

        var verify = await fixture.Ok("--json", "ss14", "content", "verify");
        var verifyPayload = SS14ModuleFixture.Payload(verify.StandardOutput);
        verifyPayload.GetProperty("healthy").GetBoolean().Should().BeTrue();
        verifyPayload.GetProperty("versions").GetInt32().Should().Be(0);

        var refused = await fixture.Host.RunAsync(
            "--json", "ss14", "content", "clean");
        refused.Succeeded.Should().BeFalse();
        SS14ModuleFixture.Error(refused.StandardOutput).GetProperty("code").GetString()
            .Should().Be("ss14.confirm-required");

        var cleaned = await fixture.Ok("--json", "ss14", "content", "clean", "--yes");
        var cleanPayload = SS14ModuleFixture.Payload(cleaned.StandardOutput);
        cleanPayload.GetProperty("versionsRemoved").GetInt32().Should().Be(0);
        cleanPayload.GetProperty("blobsRemoved").GetInt32().Should().Be(0);
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task BundlePreviewReadsOnlyTheArchive()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();
        var path = CreateBundle(fixture, "texture.png");

        var run = await fixture.Ok("--json", "ss14", "bundle", path);
        var payload = SS14ModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("path").GetString().Should().Be(Path.GetFullPath(path));
        payload.GetProperty("sha256").GetString().Should().HaveLength(64);
        payload.GetProperty("hasManifest").GetBoolean().Should().BeFalse();
        payload.GetProperty("engineVersion").GetString().Should().Be("298.0.0");
        payload.GetProperty("serverGc").GetBoolean().Should().BeTrue();
        payload.GetProperty("preview").GetBoolean().Should().BeTrue();
        payload.GetProperty("next").GetString().Should().Contain("--allow-download");
        File.Exists(Path.Combine(fixture.Root, "content.db")).Should().BeFalse();
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task BundleRefusesMissingAndMalformedArchives()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();
        var missing = Path.Combine(fixture.Root, "missing.zip");
        var missingRun = await fixture.Host.RunAsync("--json", "ss14", "bundle", missing);
        missingRun.Succeeded.Should().BeFalse();
        SS14ModuleFixture.Error(missingRun.StandardOutput).GetProperty("code").GetString()
            .Should().Be("ss14.bundle-missing");

        var malformed = Path.Combine(fixture.Root, "malformed.zip");
        using (var archive = ZipFile.Open(malformed, ZipArchiveMode.Create))
            archive.CreateEntry("content.txt");
        var malformedRun = await fixture.Host.RunAsync("--json", "ss14", "bundle", malformed);
        malformedRun.Succeeded.Should().BeFalse();
        SS14ModuleFixture.Error(malformedRun.StandardOutput).GetProperty("code").GetString()
            .Should().Be("ss14.bundle-invalid");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task BundleReplayRefusesBaseDownloadsBeforeAnyRequest()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();
        var path = CreateBundle(
            fixture,
            "texture.png",
            baseBuild: new
            {
                fork_id = "base-fork",
                version = "7.0.0",
                download_url = "https://content.test/client.zip",
                manifest_url = "https://content.test/manifest",
                manifest_download_url = "https://content.test/download",
            });

        var run = await fixture.Host.RunAsync(
            "--json", "ss14", "bundle", path, "--allow-launch");

        run.Succeeded.Should().BeFalse();
        SS14ModuleFixture.Error(run.StandardOutput).GetProperty("code").GetString()
            .Should().Be("ss14.content-download-consent");
        fixture.Http.Requests.Should().BeEmpty();
        File.Exists(Path.Combine(fixture.Root, "content.db")).Should().BeFalse();
    }

    [Fact]
    public async Task PlayRefusesWhenTheComposedLaunchGateBlocks()
    {
        var gate = new ScriptedLaunchGate(new LaunchGateDecision(
            false,
            "The interrupted content deployment could not be recovered.",
            "rl content status --instance default")
        {
            Warnings = ["The interrupted deployment was recovered."],
        });
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { NoDefaultHubs = true, LaunchGate = gate });
        fixture.MapServer("ss14://play.example:1212");

        var run = await fixture.Host.RunAsync(
            "--json", "ss14", "play", "ss14://play.example:1212", "--allow-launch");

        run.Succeeded.Should().BeFalse();
        var error = SS14ModuleFixture.Error(run.StandardOutput);
        error.GetProperty("code").GetString().Should().Be("ss14.launch-blocked");
        error.GetProperty("message").GetString().Should()
            .Contain("could not be recovered")
            .And.NotContain("rl content status");
        var payload = SS14ModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("next").GetString()
            .Should().Be("rl content status --instance default");
        payload.GetProperty("warnings").EnumerateArray()
            .Select(warning => warning.GetString())
            .Should().Contain(warning =>
                warning!.Contains("interrupted deployment was recovered"));
        gate.Calls.Should().Be(1);
        gate.GameIds.Should().Equal("eco:ss14");
        gate.InstanceIds.Should().Equal(new string?[] { null });
    }

    [Fact]
    public async Task PlayPreviewDoesNotCallTheLaunchGate()
    {
        var gate = new ScriptedLaunchGate(new LaunchGateDecision(
            false, "The launch must be blocked.", "rl ss14 status"));
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { NoDefaultHubs = true, LaunchGate = gate });
        fixture.MapServer("ss14://play.example:1212");

        var run = await fixture.Ok(
            "--json", "ss14", "play", "ss14://play.example:1212");

        SS14ModuleFixture.Payload(run.StandardOutput).GetProperty("preview").GetBoolean()
            .Should().BeTrue();
        gate.Calls.Should().Be(0);
    }

    [Fact]
    public async Task PlaySurfacesGateWarningsWhenTheComposedLaunchGateAllows()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var gate = new ScriptedLaunchGate(new LaunchGateDecision(true)
        {
            Warnings = ["The interrupted deployment was completed."],
        });
        var scratch = Path.Combine(
            Path.GetTempPath(), "re-ss14-play-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(scratch);
        var loader = Path.Combine(scratch, "loader.sh");
        File.WriteAllText(loader, "#!/bin/sh\nexit 0\n");
        File.SetUnixFileMode(
            loader,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            await using var fixture = await SS14ModuleFixture.StartAsync(
                options => options with
                {
                    NoDefaultHubs = true,
                    LaunchGate = gate,
                    LoaderPath = loader,
                });
            SeedEngine(fixture, "298.0.0");
            await SeedContentAsync(fixture);
            fixture.MapServer("ss14://play.example:1212");

            var run = await fixture.Ok(
                "--json", "ss14", "play", "ss14://play.example:1212", "--allow-launch");

            var payload = SS14ModuleFixture.Payload(run.StandardOutput);
            payload.GetProperty("started").GetBoolean().Should().BeTrue();
            payload.GetProperty("warnings").EnumerateArray()
                .Select(warning => warning.GetString())
                .Should().Contain(warning =>
                    warning!.Contains("interrupted deployment was completed"));
            gate.Calls.Should().Be(1);
            gate.GameIds.Should().Equal("eco:ss14");
            gate.InstanceIds.Should().Equal(new string?[] { null });
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    [Fact]
    public async Task BundleLaunchesAndSurfacesWarningsWhenTheComposedLaunchGateAllows()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var gate = new ScriptedLaunchGate(new LaunchGateDecision(true)
        {
            Warnings = ["The interrupted deployment was completed."],
        });
        var scratch = Path.Combine(
            Path.GetTempPath(), "re-ss14-loader-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(scratch);
        var marker = Path.Combine(scratch, "launched");
        var loader = Path.Combine(scratch, "loader.sh");
        File.WriteAllText(loader, $"#!/bin/sh\nprintf started > '{marker}'\nexit 0\n");
        File.SetUnixFileMode(
            loader,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            await using var fixture = await SS14ModuleFixture.StartAsync(
                options => options with { LaunchGate = gate, LoaderPath = loader });
            SeedEngine(fixture, "298.0.0");
            var path = CreateBundle(fixture, "texture.png");

            var run = await fixture.Ok(
                "--json", "ss14", "bundle", path, "--allow-launch");

            var payload = SS14ModuleFixture.Payload(run.StandardOutput);
            payload.GetProperty("started").GetBoolean().Should().BeTrue();
            payload.GetProperty("successful").GetBoolean().Should().BeTrue();
            payload.GetProperty("warnings").EnumerateArray()
                .Select(warning => warning.GetString())
                .Should().Contain(warning =>
                    warning!.Contains("interrupted deployment was completed"));
            File.Exists(marker).Should().BeTrue();
            gate.Calls.Should().Be(1);
            gate.GameIds.Should().Equal("eco:ss14");
            gate.InstanceIds.Should().Equal(new string?[] { null });
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    [Fact]
    public async Task RedialRefusesAnInvalidEngineCommandQueue()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();

        var run = await fixture.Host.RunAsync("--json", "ss14", "redial", "--");

        run.Succeeded.Should().BeFalse();
        SS14ModuleFixture.Error(run.StandardOutput).GetProperty("code").GetString()
            .Should().Be("ss14.redial-invalid");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task AccountCommandsRefuseWhenTheAccountsModuleIsAbsent()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();

        var list = await fixture.Host.RunAsync("--json", "ss14", "account", "list");
        list.Succeeded.Should().BeFalse();
        SS14ModuleFixture.Error(list.StandardOutput).GetProperty("code").GetString()
            .Should().Be("ss14.accounts-unavailable");

        var add = await fixture.Host.RunAsync(
            "--json", "ss14", "account", "add", "--username", "Player");
        add.Succeeded.Should().BeFalse();
        SS14ModuleFixture.Error(add.StandardOutput).GetProperty("code").GetString()
            .Should().Be("ss14.accounts-unavailable");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task AccountSignInRefusesANonInteractivePromptBeforeNetwork()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { Accounts = true });

        var add = await fixture.Host.RunAsync(
            "--json", "ss14", "account", "add", "--username", "Player");

        add.Succeeded.Should().BeFalse();
        SS14ModuleFixture.Error(add.StandardOutput).GetProperty("code").GetString()
            .Should().Be("ss14.interactive-required");
        fixture.Prompt.Calls.Should().BeEmpty();
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task AccountSignInStoresAndSelectsTheAccountWithoutLeakingTheToken()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { Accounts = true, Interactive = true });
        fixture.Prompt.AnswerSecret("hunter2");

        var added = await fixture.Ok(
            "--json", "ss14", "account", "add", "--username", "Player");
        var payload = SS14ModuleFixture.Payload(added.StandardOutput);
        payload.GetProperty("username").GetString().Should().Be("Player");
        payload.GetProperty("userId").GetString()
            .Should().Be(FakeSS14AccountProvider.FixedUserId.ToString());
        payload.GetProperty("selected").GetBoolean().Should().BeTrue();
        added.StandardOutput.Should().NotContain("secret-token");

        var list = await fixture.Ok("--json", "ss14", "account", "list");
        var listPayload = SS14ModuleFixture.Payload(list.StandardOutput);
        listPayload.GetProperty("accounts").GetArrayLength().Should().Be(1);
        listPayload.GetProperty("selectedAccountId").GetString()
            .Should().Be(payload.GetProperty("id").GetString());

        var status = await fixture.Ok("--json", "ss14", "status");
        var statusPayload = SS14ModuleFixture.Payload(status.StandardOutput);
        statusPayload.GetProperty("accountsAvailable").GetBoolean().Should().BeTrue();
        statusPayload.GetProperty("accountName").GetString().Should().Be("Player");
        fixture.Http.Requests.Should().BeEmpty(
            "the isolated module surface uses a provider double; provider HTTP is covered by the provider tests");
    }

    [Fact]
    public async Task OnlinePlayBindsTheSelectedAccountMaterialThroughTheHostWorkflow()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var scratch = Path.Combine(
            Path.GetTempPath(), "re-ss14-online-launch-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(scratch);
        var marker = Path.Combine(scratch, "launched");
        var loader = Path.Combine(scratch, "loader.sh");
        File.WriteAllText(loader, $"#!/bin/sh\nprintf started > '{marker}'\nexit 0\n");
        File.SetUnixFileMode(
            loader,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            await using var fixture = await SS14ModuleFixture.StartAsync(
                options => options with
                {
                    NoDefaultHubs = true,
                    Accounts = true,
                    LoaderPath = loader,
                });
            SeedEngine(fixture, "298.0.0");
            await SeedContentAsync(fixture);
            fixture.MapServer("ss14://play.example:1212");
            var account = await fixture.Accounts!.Service.AddAsync(
                SS14Accounts.ProviderId,
                FakeSS14AccountProvider.Result("Player", FakeSS14AccountProvider.FixedUserId.ToString()));
            await fixture.Accounts.Repository.SelectAsync(account.Id, SS14Accounts.Consumer);

            var run = await fixture.Ok(
                "--json", "ss14", "play", "ss14://play.example:1212", "--allow-launch");

            var payload = SS14ModuleFixture.Payload(run.StandardOutput);
            payload.GetProperty("started").GetBoolean().Should().BeTrue(run.StandardOutput);
            payload.GetProperty("successful").GetBoolean().Should().BeTrue();
            File.Exists(marker).Should().BeTrue(
                "the account-bound launch started the approved loader process");
            run.StandardOutput.Should().NotContain("secret-token");
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    [Fact]
    public async Task ServerBrowserJoinResolvesACachedHubRowWithoutNetworkOrProcess()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { NoDefaultHubs = true });
        await fixture.Ok("--json", "ss14", "hub", "add", "Hub", "https://hub.test/");
        fixture.Http.Map(
            "https://hub.test/api/servers",
            JsonSerializer.Serialize(new[]
            {
                new
                {
                    address = "ss14://play.example:1212",
                    statusData = new { name = "Play" },
                },
            }),
            contentType: "application/json");
        var registry = fixture.Host.Services.Find<ServerBrowserRegistry>();
        registry.Should().NotBeNull();
        var browser = registry!.Find("eco:ss14");
        browser.Should().NotBeNull();
        var joinBrowser = browser!.Should().BeAssignableTo<IServerBrowserJoin>().Subject;

        var listed = await browser!.ListAsync(new ServerBrowserQuery());
        listed.Servers.Should().ContainSingle().Which.CanJoin.Should().BeTrue();
        var requestsBefore = fixture.Http.Requests.Count;

        var join = await joinBrowser.ResolveJoinAsync(new ServerBrowserJoinRequest(
            "eco:ss14",
            "ss14://play.example",
            Address: "ss14://play.example:1212",
            Confirmed: true,
            AllowDownload: true,
            AcceptPolicy: true));

        fixture.Http.Requests.Should().HaveCount(requestsBefore);
        join.GameId.Should().Be("eco:ss14");
        join.ServerId.Should().Be("ss14://play.example");
        join.SubjectKind.Should().Be(SS14Kinds.Server);
        join.SubjectId.Should().Be("ss14://play.example");
        join.Command.Route.Should().Be("ss14 play");
        join.Command.Arguments.Should().Equal(
            "ss14://play.example", "--accept-policy", "--allow-download", "--allow-launch");
        join.Summary.Should().Contain("Play");
    }

    [Fact]
    public async Task ServerBrowserJoinUsesFavoritesAndHistoryWithoutAnyNetwork()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { NoDefaultHubs = true });
        await fixture.Host.Store.SetAsync(
            new EntityRef("ss14.state", "root"),
            new SS14StateDocument
            {
                Favorites =
                [
                    new SS14Favorite { Address = "ss14://fav.example", Name = "Favorite" },
                ],
                History =
                [
                    new SS14HistoryEntry
                    {
                        Address = "ss14://hist.example",
                        Name = "History",
                        LastConnectedAt = DateTimeOffset.UtcNow,
                        Connections = 2,
                    },
                ],
            });
        var registry = fixture.Host.Services.Find<ServerBrowserRegistry>();
        registry.Should().NotBeNull();
        var browser = registry!.Find("eco:ss14")!
            .Should().BeAssignableTo<IServerBrowserJoin>().Subject;

        var favorite = await browser.ResolveJoinAsync(new ServerBrowserJoinRequest(
            "eco:ss14", "ss14://fav.example", Confirmed: false));
        var history = await browser.ResolveJoinAsync(new ServerBrowserJoinRequest(
            "eco:ss14", "ss14://hist.example"));

        favorite.Command.Route.Should().Be("ss14 play");
        favorite.Command.Arguments.Should().Equal("ss14://fav.example");
        favorite.Summary.Should().Contain("Favorite");
        history.SubjectId.Should().Be("ss14://hist.example");
        history.Command.Arguments.Should().Equal("ss14://hist.example");
        history.Summary.Should().Contain("History");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ServerBrowserJoinRefusesUnknownAndMalformedRequestsWithTypedCodes()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { NoDefaultHubs = true });
        var registry = fixture.Host.Services.Find<ServerBrowserRegistry>();
        registry.Should().NotBeNull();
        var browser = registry!.Find("eco:ss14")!
            .Should().BeAssignableTo<IServerBrowserJoin>().Subject;

        var unknown = () => browser.ResolveJoinAsync(new ServerBrowserJoinRequest(
            "eco:ss14", "ss14://missing.example"));
        var wrongGame = () => browser.ResolveJoinAsync(new ServerBrowserJoinRequest(
            "eco:other", "ss14://missing.example"));
        var malformed = () => browser.ResolveJoinAsync(new ServerBrowserJoinRequest(
            "eco:ss14", "ss14://missing.example", Address: "https://not-ss14.example"));

        var unknownError = (await unknown.Should().ThrowAsync<ServerBrowserException>()).Which;
        unknownError.Code.Should().Be(ServerBrowserErrorCodes.JoinUnknown);
        unknownError.Message.Should().Contain("cached hub");
        (await wrongGame.Should().ThrowAsync<ServerBrowserException>())
            .Which.Code.Should().Be(ServerBrowserErrorCodes.JoinUnavailable);
        (await malformed.Should().ThrowAsync<ServerBrowserException>())
            .Which.Code.Should().Be(ServerBrowserErrorCodes.JoinRefused);
        fixture.Http.Requests.Should().BeEmpty();
    }

    private static async Task SeedContentAsync(SS14ModuleFixture fixture)
    {
        using var archiveStream = new MemoryStream();
        using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(archive.CreateEntry("texture.png").Open());
            writer.Write("content");
        }
        archiveStream.Position = 0;
        var store = new SS14ContentStore(
            fixture.Http.CreateClient(),
            new SS14ContentOptions { Root = fixture.Root });
        await store.InstallZipArchiveAsync(
            archiveStream,
            expectedSha256: null,
            forkId: "test-fork",
            forkVersion: "10.0.0",
            engineVersion: "298.0.0");
    }

    private static void SeedEngine(SS14ModuleFixture fixture, string version)
    {
        var engines = Path.Combine(fixture.Root, "engines");
        Directory.CreateDirectory(engines);
        var archive = Path.Combine(engines, version + ".zip");
        File.WriteAllBytes(archive, "cached engine"u8.ToArray());
        var install = new SS14EngineInstall(
            version,
            archive,
            new string('A', 64),
            new string('B', 128),
            DateTimeOffset.UtcNow)
        {
            Present = true,
            Bytes = new FileInfo(archive).Length,
        };
        File.WriteAllText(
            Path.Combine(engines, version + ".json"),
            JsonSerializer.Serialize(
                install, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    private static string[] EngineFiles(SS14ModuleFixture fixture)
    {
        var engines = Path.Combine(fixture.Root, "engines");
        return Directory.Exists(engines)
            ? Directory.GetFiles(engines)
            : [];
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

    private static string CreateBundle(
        SS14ModuleFixture fixture,
        string entry,
        object? baseBuild = null)
    {
        var path = Path.Combine(fixture.Root, Guid.NewGuid().ToString("n") + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(
            archive.CreateEntry(SS14Bundles.MetadataEntry).Open()))
        {
            writer.Write(JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["engine_version"] = "298.0.0",
                ["server_gc"] = true,
                ["base_build"] = baseBuild,
            }));
        }
        using (var stream = archive.CreateEntry(entry).Open())
            stream.Write("content"u8);
        return path;
    }
}
