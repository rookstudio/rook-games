using System.IO.Compression;
using System.Text.Json;
using FluentAssertions;
using Re.Eco.RimWorld;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Module.RimWorld.Tests;

/// <summary>Adversarial module-level cases: malformed game inputs, cycles, import containment,
/// profile consent, sharing consent and a running game. Every case runs through the real host,
/// parser and dispatcher against a temporary install.</summary>
public sealed class RimWorldModuleGapTests
{
    [Fact]
    public async Task MalformedAboutIsReportedAndTheRestOfTheCatalogStillLoads()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateRawMod("Broken", "<ModMetaData><name>Broken");
        fixture.CreateMod("Good", "author.good", name: "Good");
        fixture.WriteConfig(["ludeon.rimworld"]);
        await using var host = await fixture.StartAsync();

        var status = await host.RunAsync("--json", "rimworld", "status");
        status.Succeeded.Should().BeTrue(status.StandardError);
        var payload = Payload(status.StandardOutput);
        payload.GetProperty("modCount").GetInt32().Should().Be(2);
        payload.GetProperty("issues").EnumerateArray()
            .Select(issue => issue.GetProperty("code").GetString())
            .Should().Contain(RimWorldDiagnosticCodes.UnreadableAbout);

        var list = await host.RunAsync("--json", "rimworld", "mods", "list", "--all");
        list.Succeeded.Should().BeTrue(list.StandardError);
        var listPayload = Payload(list.StandardOutput);
        listPayload.GetProperty("mods").GetArrayLength().Should().Be(2);
        listPayload.GetProperty("issues").EnumerateArray()
            .Select(issue => issue.GetProperty("code").GetString())
            .Should().Contain(RimWorldDiagnosticCodes.UnreadableAbout);
    }

    [Fact]
    public async Task MalformedModsConfigBlocksRewritesAndProfileCaptureWithoutLosingTheFile()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha");
        fixture.WriteRawConfig(
            "<ModsConfigData><version>1.6.4633 rev1270</version>"
            + "<activeMods><li>ludeon.rimworld</li>");
        var before = File.ReadAllBytes(fixture.ModsConfigPath);
        await using var host = await fixture.StartAsync();

        var status = await host.RunAsync("--json", "rimworld", "status");
        status.Succeeded.Should().BeTrue(status.StandardError);
        var payload = Payload(status.StandardOutput);
        payload.GetProperty("loadOrderClean").GetBoolean().Should().BeFalse();
        payload.GetProperty("next").GetString().Should().Contain("mods validate");
        payload.GetProperty("issues").EnumerateArray()
            .Select(issue => issue.GetProperty("code").GetString())
            .Should().Contain(RimWorldDiagnosticCodes.UnreadableModsConfig);

        var validate = await host.RunAsync("--json", "rimworld", "mods", "validate");
        validate.Succeeded.Should().BeTrue(validate.StandardError);
        Payload(validate.StandardOutput).GetProperty("valid").GetBoolean().Should().BeFalse();

        var apply = await host.RunAsync("--json", "rimworld", "mods", "sort", "--apply");
        apply.Succeeded.Should().BeFalse();
        (apply.StandardOutput + apply.StandardError).Should().Contain("Cannot read");

        var save = await host.RunAsync("--json", "rimworld", "profiles", "save", "broken");
        save.Succeeded.Should().BeFalse();
        (save.StandardOutput + save.StandardError).Should().Contain("Cannot read");

        File.ReadAllBytes(fixture.ModsConfigPath).Should().Equal(before);
        Directory.Exists(Path.Combine(fixture.Paths.Data, "rimworld", "backups"))
            .Should().BeFalse();
    }

    [Fact]
    public async Task LoadBeforeEdgesProduceAndApplyThatOrder()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "a.alpha", loadBefore: ["b.beta"]);
        fixture.CreateMod("Beta", "b.beta");
        fixture.WriteConfig(["b.beta", "a.alpha"]);
        await using var host = await fixture.StartAsync();

        var preview = await host.RunAsync("--json", "rimworld", "mods", "sort");
        preview.Succeeded.Should().BeTrue(preview.StandardError);
        var payload = Payload(preview.StandardOutput);
        payload.GetProperty("order").EnumerateArray()
            .Select(item => item.GetString()).Should().Equal("a.alpha", "b.beta");
        payload.GetProperty("cycleMembers").GetArrayLength().Should().Be(0);

        var apply = await host.RunAsync("--json", "rimworld", "mods", "sort", "--apply");
        apply.Succeeded.Should().BeTrue(apply.StandardError);
        ReadActive(fixture.ModsConfigPath).Should().Equal("a.alpha", "b.beta");
    }

    [Fact]
    public async Task ALoadCycleRefusesApplyAndForceWritesDeterministically()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "a.alpha", loadBefore: ["b.beta"]);
        fixture.CreateMod("Beta", "b.beta", loadBefore: ["a.alpha"]);
        fixture.WriteConfig(["a.alpha", "b.beta"]);
        var before = File.ReadAllBytes(fixture.ModsConfigPath);
        await using var host = await fixture.StartAsync();

        var preview = await host.RunAsync("--json", "rimworld", "mods", "sort");
        preview.Succeeded.Should().BeTrue(preview.StandardError);
        Payload(preview.StandardOutput).GetProperty("cycleMembers").EnumerateArray()
            .Select(item => item.GetString())
            .Should().BeEquivalentTo("a.alpha", "b.beta");

        var refused = await host.RunAsync("--json", "rimworld", "mods", "sort", "--apply");
        refused.Succeeded.Should().BeFalse();
        (refused.StandardOutput + refused.StandardError).Should().Contain("--force");
        File.ReadAllBytes(fixture.ModsConfigPath).Should().Equal(before);

        var forced = await host.RunAsync(
            "--json", "rimworld", "mods", "sort", "--apply", "--force");
        forced.Succeeded.Should().BeTrue(forced.StandardError);
        ReadActive(fixture.ModsConfigPath).Should().BeEquivalentTo("a.alpha", "b.beta");
    }

    [Fact]
    public async Task EnableAutoEnablesInstalledDependenciesAndReportsThem()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Base", "base.mod", name: "Base");
        fixture.CreateMod(
            "Dependent", "dependent.mod", name: "Dependent", dependencies: ["base.mod"]);
        fixture.WriteConfig([]);
        await using var host = await fixture.StartAsync();

        var enable = await host.RunAsync(
            "--json", "rimworld", "mods", "enable", "dependent.mod");

        enable.Succeeded.Should().BeTrue(enable.StandardError);
        var payload = Payload(enable.StandardOutput);
        payload.GetProperty("autoEnabled").EnumerateArray()
            .Select(item => item.GetString()).Should().Equal("base.mod");
        ReadActive(fixture.ModsConfigPath).Should().BeEquivalentTo("base.mod", "dependent.mod");
    }

    [Fact]
    public async Task DepsReportsAMissingWorkshopDependencyWithAnInstallCommand()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateRawMod(
            "Needy",
            """
            <ModMetaData>
              <name>Needy</name><author>Test Author</author>
              <packageId>author.needy</packageId>
              <modDependencies>
                <li>
                  <packageId>missing.dep</packageId>
                  <displayName>Missing Dependency</displayName>
                  <steamWorkshopUrl>steam://url/CommunityFilePage/2557224146</steamWorkshopUrl>
                </li>
              </modDependencies>
            </ModMetaData>
            """);
        fixture.WriteConfig(["author.needy"]);
        await using var host = await fixture.StartAsync();

        var deps = await host.RunAsync("--json", "rimworld", "mods", "deps");

        deps.Succeeded.Should().BeTrue(deps.StandardError);
        var payload = Payload(deps.StandardOutput);
        var missing = payload.GetProperty("missing").EnumerateArray().Single();
        missing.GetProperty("packageId").GetString().Should().Be("missing.dep");
        missing.GetProperty("workshopId").GetUInt64().Should().Be(2557224146);
        missing.GetProperty("installCommand").GetString().Should().Contain("2557224146");
        payload.GetProperty("next").GetString().Should().Contain("mods install");
    }

    [Fact]
    public async Task PlaySteamRefusesAStorelessInstallWithoutStartingAnything()
    {
        using var fixture = new RimWorldFixture();
        fixture.WriteConfig(["ludeon.rimworld"]);
        await using var host = await fixture.StartAsync();

        var play = await host.RunAsync("--json", "rimworld", "play", "--steam", "--allow-launch");

        play.Succeeded.Should().BeFalse();
        (play.StandardOutput + play.StandardError).Should().Contain("did not come from Steam");
    }

    [Fact]
    public async Task PlaySortRefusesABlockedOrderBeforeStartingTheGame()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "a.alpha", loadBefore: ["b.beta"]);
        fixture.CreateMod("Beta", "b.beta", loadBefore: ["a.alpha"]);
        fixture.WriteConfig(["a.alpha", "b.beta"]);
        await using var host = await fixture.StartAsync();

        var play = await host.RunAsync("--json", "rimworld", "play", "--sort", "--allow-launch");

        play.Succeeded.Should().BeFalse();
        (play.StandardOutput + play.StandardError).Should().Contain("--force");
        ReadActive(fixture.ModsConfigPath).Should().Equal("a.alpha", "b.beta");
    }

    [Fact]
    public async Task PlayPreviewCarriesArgumentsThroughTheSharedLaunchWorkflow()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var fixture = new RimWorldFixture();
        fixture.WriteConfig(["ludeon.rimworld"]);
        await using var host = await fixture.StartAsync();

        var play = await host.RunAsync(
            "--json", "rimworld", "play", "--args", "-quicktest \"multi word\"");

        play.Succeeded.Should().BeTrue(play.StandardOutput + play.StandardError);
        var payload = Payload(play.StandardOutput);
        payload.GetProperty("preview").GetBoolean().Should().BeTrue();
        payload.GetProperty("launched").GetBoolean().Should().BeFalse();
        payload.GetProperty("program").GetString().Should().Be(Path.Combine(fixture.Game, "RimWorldLinux"));
        payload.GetProperty("arguments").EnumerateArray()
            .Select(item => item.GetString())
            .Should().Equal("-quicktest", "multi word");
    }

    [Fact]
    public async Task PlayStopsWhenTheComposedLaunchGateBlocks()
    {
        if (OperatingSystem.IsWindows())
            return;
        var gate = new ScriptedLaunchGate(new LaunchGateDecision(
            false,
            "The interrupted content deployment could not be recovered.",
            "rl content status --instance install"));
        using var fixture = new RimWorldFixture(gate);
        fixture.WriteConfig(["ludeon.rimworld"]);
        var marker = Path.Combine(fixture.Root, "launched");
        var executable = Path.Combine(fixture.Game, "RimWorldLinux");
        File.WriteAllText(executable, $"#!/bin/sh\necho launched > '{marker}'\nexit 0\n");
        File.SetUnixFileMode(
            executable,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await using var host = await fixture.StartAsync();

        var play = await host.RunAsync("--json", "rimworld", "play", "--allow-launch");

        play.Succeeded.Should().BeFalse();
        var error = Error(play.StandardOutput);
        error.GetProperty("code").GetString().Should().Be("rimworld.launch-blocked");
        error.GetProperty("message").GetString()
            .Should().Contain("could not be recovered")
            .And.NotContain("rl content status");
        var payload = Payload(play.StandardOutput);
        payload.GetProperty("next").GetString()
            .Should().Be("rl content status --instance install");
        gate.Calls.Should().Be(1);
        gate.GameIds.Should().Equal("eco:rimworld");
        gate.InstanceIds.Should().Equal(ContentInstanceIds.Single);
        File.Exists(marker).Should().BeFalse("the blocked gate must not start RimWorld");
    }

    [Fact]
    public async Task PlayLaunchesAndSurfacesWarningsWhenTheComposedLaunchGateAllows()
    {
        if (OperatingSystem.IsWindows())
            return;
        var gate = new ScriptedLaunchGate(new LaunchGateDecision(true)
        {
            Warnings = ["The interrupted deployment was completed."],
        });
        using var fixture = new RimWorldFixture(gate);
        fixture.WriteConfig(["ludeon.rimworld"]);
        var executable = Path.Combine(fixture.Game, "RimWorldLinux");
        File.WriteAllText(executable, "#!/bin/sh\nexit 0\n");
        File.SetUnixFileMode(
            executable,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await using var host = await fixture.StartAsync();

        var play = await host.RunAsync("--json", "rimworld", "play", "--allow-launch");

        play.Succeeded.Should().BeTrue(play.StandardOutput + play.StandardError);
        var payload = Payload(play.StandardOutput);
        payload.GetProperty("launched").GetBoolean().Should().BeTrue();
        payload.GetProperty("warnings").EnumerateArray()
            .Select(warning => warning.GetString())
            .Should().Contain(warning =>
                warning!.Contains("interrupted deployment was completed"));
        gate.Calls.Should().Be(1);
        gate.GameIds.Should().Equal("eco:rimworld");
        gate.InstanceIds.Should().Equal(ContentInstanceIds.Single);
    }

    [Fact]
    public async Task RulesImportListAndSortRunThroughTheCli()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("First", "a.first", name: "First");
        fixture.CreateMod("Second", "b.second", name: "Second");
        fixture.WriteConfig(["a.first", "b.second"]);
        var rules = Path.Combine(fixture.Root, "communityRules.json");
        File.WriteAllText(
            rules,
            """{ "rules": { "a.first": { "loadBottom": { "value": true } } } }""");
        await using var host = await fixture.StartAsync();

        var refused = await host.RunAsync("--json", "rimworld", "rules", "import", rules);
        refused.Succeeded.Should().BeFalse();
        (refused.StandardOutput + refused.StandardError).Should().Contain("--yes");

        var imported = await host.RunAsync(
            "--json", "rimworld", "rules", "import", rules, "--yes");
        imported.Succeeded.Should().BeTrue(imported.StandardError);
        Payload(imported.StandardOutput).GetProperty("count").GetInt32().Should().Be(1);

        var listed = await host.RunAsync("--json", "rimworld", "rules", "list", "--all");
        listed.Succeeded.Should().BeTrue(listed.StandardError);
        var listPayload = Payload(listed.StandardOutput);
        listPayload.GetProperty("count").GetInt32().Should().Be(1);
        listPayload.GetProperty("rules").EnumerateArray().Single()
            .GetProperty("packageId").GetString().Should().Be("a.first");

        var sort = await host.RunAsync("--json", "rimworld", "mods", "sort");
        sort.Succeeded.Should().BeTrue(sort.StandardError);
        var sortPayload = Payload(sort.StandardOutput);
        sortPayload.GetProperty("order").EnumerateArray()
            .Select(item => item.GetString()).Should().Equal("b.second", "a.first");
        sortPayload.GetProperty("rulesApplied").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task ModsImportExtractsAZipAndNeverOverwritesTheTarget()
    {
        using var fixture = new RimWorldFixture();
        fixture.WriteConfig(["ludeon.rimworld"]);
        var zip = Path.Combine(fixture.Root, "mod.zip");
        CreateZip(
            zip,
            ("Wrapper/About/About.xml", AboutXml("author.zipped", "Zipped")),
            ("Wrapper/Assemblies/Zipped.dll", "binary"));
        await using var host = await fixture.StartAsync();

        var import = await host.RunAsync(
            "--json", "rimworld", "mods", "import", zip, "--yes");
        import.Succeeded.Should().BeTrue(import.StandardError);
        var payload = Payload(import.StandardOutput);
        payload.GetProperty("extracted").GetBoolean().Should().BeTrue();
        payload.GetProperty("packageId").GetString().Should().Be("author.zipped");
        var target = payload.GetProperty("targetDir").GetString()!;
        Directory.Exists(target).Should().BeTrue();
        File.Exists(Path.Combine(target, "About", "About.xml")).Should().BeTrue();

        var again = await host.RunAsync(
            "--json", "rimworld", "mods", "import", zip, "--yes");
        again.Succeeded.Should().BeFalse();
        (again.StandardOutput + again.StandardError).Should().Contain("already exists");
    }

    [Fact]
    public async Task ModsImportRejectsAnEscapingZipAndWritesNothing()
    {
        using var fixture = new RimWorldFixture();
        fixture.WriteConfig(["ludeon.rimworld"]);
        var zip = Path.Combine(fixture.Root, "evil.zip");
        var escape = Path.Combine(fixture.Root, "escape.txt");
        CreateZip(
            zip,
            ("About/About.xml", AboutXml("author.evil", "Evil")),
            (escape, "escaped"));
        await using var host = await fixture.StartAsync();

        var import = await host.RunAsync(
            "--json", "rimworld", "mods", "import", zip, "--yes");

        import.Succeeded.Should().BeFalse();
        (import.StandardOutput + import.StandardError).Should().Contain("escapes");
        File.Exists(escape).Should().BeFalse();
        Directory.Exists(Path.Combine(fixture.Game, "Mods")).Should().BeFalse();
    }

    [Fact]
    public async Task ProfileSaveAndImportRequireOverwriteConsent()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha");
        fixture.WriteConfig(["ludeon.rimworld", "author.alpha"]);
        await using var host = await fixture.StartAsync();

        var first = await host.RunAsync("--json", "rimworld", "profiles", "save", "demo");
        first.Succeeded.Should().BeTrue(first.StandardError);

        var duplicate = await host.RunAsync("--json", "rimworld", "profiles", "save", "demo");
        duplicate.Succeeded.Should().BeFalse();
        (duplicate.StandardOutput + duplicate.StandardError).Should().Contain("--overwrite");

        var replaced = await host.RunAsync(
            "--json", "rimworld", "profiles", "save", "demo", "--overwrite");
        replaced.Succeeded.Should().BeTrue(replaced.StandardError);

        var exported = Path.Combine(fixture.Root, "demo.json");
        var export = await host.RunAsync(
            "--json", "rimworld", "profiles", "export", "demo", exported, "--yes");
        export.Succeeded.Should().BeTrue(export.StandardError);

        var importDuplicate = await host.RunAsync(
            "--json", "rimworld", "profiles", "import", exported);
        importDuplicate.Succeeded.Should().BeFalse();
        (importDuplicate.StandardOutput + importDuplicate.StandardError)
            .Should().Contain("--overwrite");

        var imported = await host.RunAsync(
            "--json", "rimworld", "profiles", "import", exported, "--name", "copy");
        imported.Succeeded.Should().BeTrue(imported.StandardError);

        var importedAgain = await host.RunAsync(
            "--json", "rimworld", "profiles", "import", exported, "--name", "copy", "--overwrite");
        importedAgain.Succeeded.Should().BeTrue(importedAgain.StandardError);
    }

    [Fact]
    public async Task ProfileImportRejectsMalformedJsonAndFutureSchema()
    {
        using var fixture = new RimWorldFixture();
        fixture.WriteConfig(["ludeon.rimworld"]);
        var malformed = Path.Combine(fixture.Root, "malformed.json");
        File.WriteAllText(malformed, "{ this is not a profile");
        var future = Path.Combine(fixture.Root, "future.json");
        File.WriteAllText(
            future,
            """
            {
              "schemaVersion": 99,
              "name": "future",
              "gameVersion": "1.6",
              "savedAt": "2026-01-01T00:00:00+00:00",
              "activeMods": ["ludeon.rimworld"]
            }
            """);
        await using var host = await fixture.StartAsync();

        var malformedRun = await host.RunAsync(
            "--json", "rimworld", "profiles", "import", malformed);
        malformedRun.Succeeded.Should().BeFalse();
        (malformedRun.StandardOutput + malformedRun.StandardError)
            .Should().Contain("Cannot read a RimWorld profile");

        var futureRun = await host.RunAsync(
            "--json", "rimworld", "profiles", "import", future);
        futureRun.Succeeded.Should().BeFalse();
        (futureRun.StandardOutput + futureRun.StandardError)
            .Should().Contain("newer than this launcher supports");

        Directory.Exists(Path.Combine(fixture.Paths.Data, "rimworld", "profiles"))
            .Should().BeFalse();
    }

    [Fact]
    public async Task UnsafeNamesAreRefusedBeforeAnythingIsWritten()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha");
        fixture.WriteConfig(["ludeon.rimworld"]);
        var profilePath = Path.Combine(fixture.Root, "valid.json");
        File.WriteAllText(
            profilePath,
            """
            {
              "schemaVersion": 1,
              "name": "valid",
              "gameVersion": "1.6",
              "savedAt": "2026-01-01T00:00:00+00:00",
              "activeMods": ["ludeon.rimworld"]
            }
            """);
        var source = fixture.CreateSourceMod("External", "author.external", name: "External");
        await using var host = await fixture.StartAsync();

        var save = await host.RunAsync(
            "--json", "rimworld", "profiles", "save", "../escape");
        save.Succeeded.Should().BeFalse();
        (save.StandardOutput + save.StandardError).Should().Contain("safe profile name");

        var importProfile = await host.RunAsync(
            "--json", "rimworld", "profiles", "import", profilePath, "--name", "../escape");
        importProfile.Succeeded.Should().BeFalse();
        (importProfile.StandardOutput + importProfile.StandardError)
            .Should().Contain("safe profile name");

        var importMod = await host.RunAsync(
            "--json", "rimworld", "mods", "import", source, "--name", "../escape", "--yes");
        importMod.Succeeded.Should().BeFalse();
        (importMod.StandardOutput + importMod.StandardError)
            .Should().Contain("mod directory name");

        File.Exists(Path.Combine(fixture.Root, "escape.json")).Should().BeFalse();
        Directory.Exists(Path.Combine(fixture.Game, "escape")).Should().BeFalse();
    }

    [Fact]
    public async Task StatusAndEveryMutationRefuseWhileTheGameRuns()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha");
        fixture.WriteConfig(["author.alpha"]);
        fixture.Processes.Set("RimWorldLinux", 4242);
        var before = File.ReadAllBytes(fixture.ModsConfigPath);
        await using var host = await fixture.StartAsync();

        var status = await host.RunAsync("--json", "rimworld", "status");
        status.Succeeded.Should().BeTrue(status.StandardError);
        var payload = Payload(status.StandardOutput);
        payload.GetProperty("gameRunning").GetBoolean().Should().BeTrue();
        payload.GetProperty("next").GetString().Should().Contain("Close RimWorld");

        var apply = await host.RunAsync("--json", "rimworld", "mods", "sort", "--apply");
        apply.Succeeded.Should().BeFalse();
        (apply.StandardOutput + apply.StandardError)
            .Should().ContainEquivalentOf("running");

        var disable = await host.RunAsync(
            "--json", "rimworld", "mods", "disable", "author.alpha");
        disable.Succeeded.Should().BeFalse();
        (disable.StandardOutput + disable.StandardError)
            .Should().ContainEquivalentOf("running");

        var play = await host.RunAsync("rimworld", "play", "--allow-launch");
        play.Succeeded.Should().BeFalse();
        (play.StandardOutput + play.StandardError)
            .Should().ContainEquivalentOf("already running");

        File.ReadAllBytes(fixture.ModsConfigPath).Should().Equal(before);
    }

    [Fact]
    public async Task GameStatusProbeIsRegisteredAndReportsARunningGame()
    {
        using var fixture = new RimWorldFixture();
        fixture.WriteConfig(["ludeon.rimworld"]);
        fixture.Processes.Set("RimWorldLinux", 77);
        await using var host = await fixture.StartAsync();

        var game = host.Games.Should().ContainSingle().Subject;
        game.Id.Should().Be("eco:rimworld");

        var status = await game.InspectAsync();

        // Ready describes the install, not the process; the launch step is what a running game
        // blocks, and it must say so.
        status.Ready.Should().BeTrue();
        status.Summary.Should().Contain("running");
        status.Steps.Single(step => step.Label == "Ready to play").Done.Should().BeFalse();
        status.Steps.Single(step => step.Label == "Ready to play").Command
            .Should().Be("Close RimWorld");
    }

    [Fact]
    public async Task ShareCaptureAndPreviewDescribeTheActiveLoadOrder()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha", name: "Alpha");
        fixture.WriteConfig(["author.alpha", "ghost.mod"]);
        await using var host = await fixture.StartAsync();
        var share = host.ShareGames.Find("eco:rimworld")
            ?? throw new InvalidOperationException("RimWorld share adapter is not registered.");

        var targets = await share.ListTargetsAsync();
        var target = targets.Should().ContainSingle(item => item.Id == "active").Subject;
        target.GameId.Should().Be("eco:rimworld");
        target.ContentCount.Should().Be(2);

        var capture = await share.CaptureAsync(
            new ShareCaptureRequest(target, "Active", null, null, IncludeUserFiles: false));
        share.Should().BeAssignableTo<IShareGamePayloadContract>()
            .Which.PayloadContract.Should().Be(SharePayloadContract.Normalized);
        capture.Payload.Kind.Should().Be("rimworld/loadorder-v2");
        capture.Attachments.Should().BeEmpty();
        capture.Sources.Should().BeEmpty();
        capture.Warning.Should().Contain("ghost.mod");

        using var document = JsonDocument.Parse(capture.Payload.Json);
        document.RootElement.GetProperty("profile").GetString().Should().Be("active");
        var mods = document.RootElement.GetProperty("mods").EnumerateArray().ToArray();
        mods.Select(mod => mod.GetProperty("packageId").GetString())
            .Should().Equal("author.alpha", "ghost.mod");
        mods[0].GetProperty("name").GetString().Should().Be("Alpha");
        mods[0].GetProperty("version").GetString().Should().Be("1.0");
        mods[0].GetProperty("source").GetString().Should().Be("local");
        mods[0].TryGetProperty("publishedFileId", out var localPublished).Should().BeTrue();
        localPublished.ValueKind.Should().Be(JsonValueKind.Null);
        mods[1].GetProperty("packageId").GetString().Should().Be("ghost.mod");

        capture.Payload.References.Should().NotBeNull();
        var references = capture.Payload.References!;
        references.Should().HaveCount(2);
        var local = references.Single(entry => entry.Id == "author.alpha");
        local.Name.Should().Be("Alpha");
        local.Kind.Should().Be(ShareContentKinds.Mod);
        local.Version.Should().Be("1.0");
        local.Provider.Should().Be("local");
        local.ProjectId.Should().Be("author.alpha");
        local.FileId.Should().BeNull();
        local.Required.Should().BeTrue();
        local.InstallHint.Should().BeNull();
        var ghost = references.Single(entry => entry.Id == "ghost.mod");
        ghost.Provider.Should().BeNull();
        ghost.InstallHint.Should().BeNull();
        ghost.Required.Should().BeTrue();

        var profile = ShareProfile(capture.Payload);
        var preview = await share.PreviewAsync(
            new SharePreviewRequest(profile, LocalTargetId: null, Replace: false));

        preview.CanApply.Should().BeTrue(string.Join("; ", preview.Conflicts));
        preview.Conflicts.Should().BeEmpty();
        preview.DownloadBytes.Should().Be(0);
        preview.Steps.Should().Contain(step => step.Contains("ModsConfig.xml"));
        preview.Warnings.Should().Contain(warning => warning.Contains("ghost.mod"));
        (await share.FingerprintAsync("active")).Should().BeNull();
    }

    [Fact]
    public async Task ShareApplyRefusesWithoutWriteConsentOrAReadablePayload()
    {
        using var fixture = new RimWorldFixture();
        fixture.WriteConfig(["ludeon.rimworld"]);
        await using var host = await fixture.StartAsync();
        var share = host.ShareGames.Find("eco:rimworld")!;

        var noConsent = await share.ApplyAsync(new ShareApplyRequest(
            ShareProfile(new ShareGamePayload("rimworld/loadorder-v1", """{"activeMods":[]}""")),
            LocalTargetId: null,
            AllowNetwork: false,
            AllowWrite: false,
            AllowUserData: false,
            Replace: false,
            Force: false,
            LocalTargetName: null));
        noConsent.Succeeded.Should().BeFalse();
        noConsent.Detail.Should().Contain("--allow-write");

        var wrongKind = ShareProfile(new ShareGamePayload("minecraft.mrpack", "{}"));
        var preview = await share.PreviewAsync(
            new SharePreviewRequest(wrongKind, LocalTargetId: null, Replace: false));
        preview.CanApply.Should().BeFalse();
        preview.Conflicts.Should().Contain(conflict => conflict.Contains("minecraft.mrpack"));

        var wrongKindApply = await share.ApplyAsync(new ShareApplyRequest(
            wrongKind, null, false, true, false, false, false, null));
        wrongKindApply.Succeeded.Should().BeFalse();
        wrongKindApply.Detail.Should().Contain("minecraft.mrpack");

        var badJson = ShareProfile(new ShareGamePayload("rimworld/loadorder-v1", "not json"));
        var badPreview = await share.PreviewAsync(
            new SharePreviewRequest(badJson, LocalTargetId: null, Replace: false));
        badPreview.CanApply.Should().BeFalse();
        badPreview.Conflicts.Should().Contain(conflict => conflict.Contains("not valid JSON"));

        var unsafeName = ShareProfile(new ShareGamePayload(
            "rimworld/loadorder-v1", """{"activeMods":["ludeon.rimworld"]}"""));
        var unsafeApply = await share.ApplyAsync(new ShareApplyRequest(
            unsafeName, "../escape", false, true, false, false, false, null));
        unsafeApply.Succeeded.Should().BeFalse();
        unsafeApply.Detail.Should().Contain("safe profile name");
        File.Exists(Path.Combine(fixture.Root, "escape.json")).Should().BeFalse();
    }

    [Fact]
    public async Task ShareApplyRefusesAnExistingProfileWithoutReplaceThenReplacesIt()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha");
        fixture.CreateMod("Beta", "author.beta");
        fixture.WriteConfig(["author.alpha", "author.beta"]);
        await using var host = await fixture.StartAsync();
        var share = host.ShareGames.Find("eco:rimworld")!;

        var saved = await host.RunAsync("--json", "rimworld", "profiles", "save", "shared");
        saved.Succeeded.Should().BeTrue(saved.StandardError);
        var profilePath = Path.Combine(
            fixture.Paths.Data, "rimworld", "profiles", "shared.json");
        var before = File.ReadAllBytes(profilePath);

        // The shared order differs from the stored profile the caller names.
        fixture.WriteConfig(["author.beta"]);
        var target = (await share.ListTargetsAsync()).Single(item => item.Id == "active");
        var capture = await share.CaptureAsync(
            new ShareCaptureRequest(target, "Active", null, null, IncludeUserFiles: false));
        var profile = ShareProfile(capture.Payload);

        var preview = await share.PreviewAsync(
            new SharePreviewRequest(profile, "shared", Replace: false));
        preview.CanApply.Should().BeFalse();
        preview.Conflicts.Should().Contain(conflict => conflict.Contains("--replace"));

        var refused = await share.ApplyAsync(new ShareApplyRequest(
            profile, "shared", false, true, false, false, false, null));
        refused.Succeeded.Should().BeFalse();
        refused.Detail.Should().Contain("--replace");
        File.ReadAllBytes(profilePath).Should().Equal(before);
        ReadActive(fixture.ModsConfigPath).Should().Equal("author.beta");

        var replaced = await share.ApplyAsync(new ShareApplyRequest(
            profile, "shared", false, true, false,
            Replace: true, Force: false, LocalTargetName: null));
        replaced.Succeeded.Should().BeTrue(replaced.Detail);
        replaced.LocalTargetId.Should().Be("shared");
        ReadActive(fixture.ModsConfigPath).Should().Equal("author.beta");
        var stored = new RimWorldProfileStore(Path.GetDirectoryName(profilePath)!)
            .Load("shared");
        stored.Should().NotBeNull();
        stored!.Profile.ActiveMods.Should().Equal("author.beta");
    }

    private static ShareProfileDocument ShareProfile(ShareGamePayload payload)
    {
        var now = DateTimeOffset.UtcNow;
        return new ShareProfileDocument(
            SchemaVersion: 1,
            ProfileId: "shared",
            Name: "Shared",
            Description: null,
            Author: null,
            GameId: "eco:rimworld",
            GameName: "RimWorld",
            Revision: 1,
            RevisionId: "revision-1",
            CreatedAt: now,
            UpdatedAt: now,
            Payload: payload,
            Attachments: [],
            Sources: [],
            ApproximateBytes: 0);
    }

    private static void CreateZip(string path, params (string Name, string Content)[] entries)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(content);
        }
    }

    private static string AboutXml(string packageId, string name) =>
        "<ModMetaData>"
        + $"<name>{name}</name><author>Test Author</author>"
        + $"<packageId>{packageId}</packageId><modVersion>1.0</modVersion>"
        + "</ModMetaData>";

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

    private static IReadOnlyList<string> ReadActive(string path)
    {
        var document = System.Xml.Linq.XDocument.Load(path);
        return document.Root!
            .Element("activeMods")!
            .Elements("li")
            .Select(element => element.Value)
            .ToArray();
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
