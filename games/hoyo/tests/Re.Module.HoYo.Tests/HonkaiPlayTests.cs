using FluentAssertions;
using Re.Eco.HoYo;
using Re.Product;

namespace Re.Module.HoYo.Tests;

public sealed class HonkaiPlayTests
{
    [Fact]
    public async Task PlayRefusesAStaleMandatoryClientWithTheGatesNext()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync();
        fixture.Gate.Result = new GameUpdateGate(
            true, false, "eco:honkai runs only on 9.1.0; 9.0.0 is not that version.",
            "9.0.0", "9.1.0")
        {
            Next = "rl honkai update open",
        };

        var run = await fixture.Fails("--json", "honkai", "play", "--allow-launch");

        HonkaiModuleFixture.ErrorCode(run).Should().Be("honkai.update-required");
        HonkaiModuleFixture.ErrorMessage(run).Should().Contain("9.1.0")
            .And.NotContain("rl honkai update open")
            .And.NotContain("Run:");
        var payload = HonkaiModuleFixture.Payload(run);
        payload.GetProperty("action").GetString().Should().Be("refused");
        payload.GetProperty("next").GetString().Should().Be("rl honkai update open");
        fixture.Gate.LastGameId.Should().Be("eco:honkai");
        fixture.Gate.LastInstanceId.Should().BeNull();
        fixture.Platform.Started.Should().BeEmpty("the gate must block before any process starts");
        fixture.Plays.Started.Should().BeEmpty("the gate must block before any session begins");
    }

    [Fact]
    public async Task PlayPreviewsWithoutConsentAndHandsOffToTheOfficialLauncher()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync();
        var launcher = fixture.WriteLauncher();

        var preview = HonkaiModuleFixture.Payload(
            await fixture.Ok("--json", "honkai", "play"));
        preview.GetProperty("action").GetString().Should().Be("preview");
        preview.GetProperty("command").GetString().Should().Be(launcher);
        preview.GetProperty("started").GetBoolean().Should().BeFalse();
        fixture.Platform.Started.Should().BeEmpty();
        fixture.Plays.Started.Should().BeEmpty();

        var launched = HonkaiModuleFixture.Payload(
            await fixture.Ok("--json", "honkai", "play", "--allow-launch"));
        launched.GetProperty("action").GetString().Should().Be("external-handoff");
        launched.GetProperty("started").GetBoolean().Should().BeTrue();

        var start = fixture.Platform.Started.Should().ContainSingle().Subject;
        start.FileName.Should().Be(launcher);
        start.WorkingDirectory.Should().Be(Path.GetDirectoryName(launcher));
        start.ShellExecute.Should().BeFalse();

        var session = fixture.Plays.Started.Should().ContainSingle().Subject;
        session.Start.GameId.Should().Be("eco:honkai");
        session.Start.GameName.Should().Be("Honkai Impact 3rd");
        session.Start.InstanceId.Should().Be(ContentInstanceIds.Single);
        session.Start.AccountId.Should().BeNull();
        session.Start.Source.Should().Be(PlaySessionSources.External);
        session.Start.Tracking.Should().Be(PlayTrackingModes.External);
        session.Evidence.Names.Should().Contain("HYP.exe").And.Contain("BH3.exe");
    }

    [Fact]
    public async Task DirectPlayStartsTheGameExecutableAndSaysWhatItBypasses()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync();

        var launched = HonkaiModuleFixture.Payload(
            await fixture.Ok("--json", "honkai", "play", "--allow-launch", "--direct"));

        launched.GetProperty("started").GetBoolean().Should().BeTrue();
        launched.GetProperty("detail").GetString().Should().Contain("bypass");
        var start = fixture.Platform.Started.Should().ContainSingle().Subject;
        start.FileName.Should().Be(Path.Combine(fixture.GameRoot, "BH3.exe"));
        start.WorkingDirectory.Should().Be(fixture.GameRoot);
        start.ShellExecute.Should().BeFalse();
        fixture.Plays.Started.Should().ContainSingle()
            .Which.Evidence.Names.Should().Equal("BH3.exe");
    }

    [Fact]
    public async Task DirectOnASteamInstallRefusesWithTheNamedCodeAndNext()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync(install: false);
        var steamRoot = Path.Combine(fixture.Root, "steam-game");
        fixture.WriteInstall(steamRoot, version: "9.0.0");
        fixture.Platform.SetRegistry(HonkaiGame.Descriptor.SteamRegistryKey!, steamRoot);

        var preview = await fixture.Fails("--json", "honkai", "play", "--direct");
        HonkaiModuleFixture.ErrorCode(preview).Should().Be(
            "honkai.steam-direct-unsupported");
        HonkaiModuleFixture.ErrorMessage(preview).Should().Contain("Steam")
            .And.NotContain("rl honkai play --allow-launch");
        HonkaiModuleFixture.Payload(preview).GetProperty("next").GetString().Should()
            .Be(HonkaiGame.Descriptor.PlayCommand);

        var launched = await fixture.Fails(
            "--json", "honkai", "play", "--allow-launch", "--direct");
        HonkaiModuleFixture.ErrorCode(launched).Should().Be(
            "honkai.steam-direct-unsupported");
        HonkaiModuleFixture.Payload(launched).GetProperty("next").GetString().Should()
            .Be(HonkaiGame.Descriptor.PlayCommand);
        fixture.Platform.Started.Should().BeEmpty(
            "Rook does not own the Steam executable, so it must not start one");
        fixture.Plays.Started.Should().BeEmpty(
            "a refused hand-off must not begin a session");
    }

    [Fact]
    public async Task ASteamInstallHandsLaunchAndUpdateToSteam()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync(install: false);
        var steamRoot = Path.Combine(fixture.Root, "steam-game");
        fixture.WriteInstall(steamRoot, version: "9.0.0");
        fixture.Platform.SetRegistry(HonkaiGame.Descriptor.SteamRegistryKey!, steamRoot);

        var play = HonkaiModuleFixture.Payload(
            await fixture.Ok("--json", "honkai", "play", "--allow-launch"));
        play.GetProperty("command").GetString().Should().Be(HonkaiGame.Descriptor.SteamRunUrl!);

        var opened = HonkaiModuleFixture.Payload(
            await fixture.Ok("--json", "honkai", "update", "open", "--allow-launch"));
        opened.GetProperty("command").GetString().Should().Be(HonkaiGame.Descriptor.SteamRunUrl!);

        fixture.Platform.Started.Should().HaveCount(2);
        fixture.Platform.Started.Should().OnlyContain(start =>
            start.FileName == HonkaiGame.Descriptor.SteamRunUrl!
            && start.ShellExecute
            && start.HandoffName == HoYoExternalLaunchables.SteamUri);

        fixture.Plays.Started.Should().HaveCount(2);
        fixture.Plays.Started.Should().OnlyContain(watch =>
            watch.Start.GameId == "eco:honkai"
            && watch.Start.Source == PlaySessionSources.External
            && watch.Start.Tracking == PlayTrackingModes.External
            && watch.Evidence.Names.SequenceEqual(new[] { "BH3.exe" }));

        var steamStatus = await fixture.Host.Games.Single(game =>
            game.Id == HonkaiGame.Descriptor.EcosystemId).InspectAsync();
        steamStatus.OwningStore.Should().Be("steam");
        steamStatus.ExternalIdentity.Should().Be(new GameExternalIdentity(
            HoYoGameStatus.SteamAppKind, HonkaiGame.Descriptor.SteamAppId!));

        var update = fixture.Host.Games.Single(game =>
                game.Id == HonkaiGame.Descriptor.EcosystemId)
            .Should().BeAssignableTo<IGameUpdate>().Subject;
        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            update.ApplyAsync(new GameUpdateRequest(
                HonkaiGame.Descriptor.EcosystemId, Confirmed: true, AllowDownload: true)));
        exception.Code.Should().Be(GameUpdateErrorCodes.NotOwned);
        exception.Message.Should().Contain("Steam");
    }

    [Fact]
    public async Task UpdateOpenRefusesWhenNeitherTheLauncherNorSteamExists()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync();

        var run = await fixture.Fails("--json", "honkai", "update", "open");

        HonkaiModuleFixture.ErrorCode(run).Should().Be("honkai.launcher-missing");
        HonkaiModuleFixture.ErrorMessage(run).Should().Contain("HYP.exe");
        fixture.Platform.Started.Should().BeEmpty();
        fixture.Plays.Started.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateOpenPreviewsThenStartsTheOfficialLauncher()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync();
        var launcher = fixture.WriteLauncher();

        var preview = HonkaiModuleFixture.Payload(
            await fixture.Ok("--json", "honkai", "update", "open"));
        preview.GetProperty("action").GetString().Should().Be("preview");
        preview.GetProperty("command").GetString().Should().Be(launcher);
        preview.GetProperty("started").GetBoolean().Should().BeFalse();
        fixture.Platform.Started.Should().BeEmpty();

        var run = await fixture.Ok("--json", "honkai", "update", "open", "--allow-launch");

        var payload = HonkaiModuleFixture.Payload(run);
        payload.GetProperty("command").GetString().Should().Be(launcher);
        payload.GetProperty("started").GetBoolean().Should().BeTrue();
        fixture.Platform.Started.Should().ContainSingle()
            .Which.FileName.Should().Be(launcher);
    }

    [Fact]
    public async Task VerifyReportsFindingsWithoutWriting()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync();
        var verify = fixture.Host.Games.Single(game =>
                game.Id == HonkaiGame.Descriptor.EcosystemId)
            .Should().BeAssignableTo<IGameVerify>().Subject;
        var before = Snapshot(fixture.GameRoot);

        var healthy = await verify.VerifyAsync(null);
        healthy.Complete.Should().BeTrue();
        healthy.Checked.Should().Be(6);
        healthy.ChecksKind.Should().Be("presence");
        Snapshot(fixture.GameRoot).Should().Equal(before);

        File.Delete(Path.Combine(fixture.GameRoot, "BH3.exe"));
        var broken = await verify.VerifyAsync(null);
        broken.Complete.Should().BeFalse();
        broken.Findings.Should().Contain(finding =>
            finding.Kind == "missing"
            && finding.Message.Contains("BH3.exe", StringComparison.Ordinal));

        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            verify.RepairAsync(new GameRepairRequest(
                HonkaiGame.Descriptor.EcosystemId, Confirmed: true)));
        exception.Code.Should().Be(GameUpdateErrorCodes.NotOwned);
        exception.Message.Should().Contain("rl honkai update open");
    }

    private static List<string> Snapshot(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path =>
            {
                var info = new FileInfo(path);
                return $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            })
            .ToList();
}
