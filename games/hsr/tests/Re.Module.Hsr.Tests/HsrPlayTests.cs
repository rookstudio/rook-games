using FluentAssertions;
using Re.Eco.HoYo;
using Re.Product;

namespace Re.Module.Hsr.Tests;

public sealed class HsrPlayTests
{
    [Fact]
    public async Task PlayRefusesAStaleMandatoryClientWithTheGatesNext()
    {
        await using var fixture = await HsrModuleFixture.StartAsync();
        fixture.Gate.Decision = new LaunchGateDecision(
            false,
            "eco:hsr runs only on 4.7.0; 4.6.0 is not that version.",
            "rl hsr update open");

        var run = await fixture.Fails("--json", "hsr", "play", "--allow-launch");

        HsrModuleFixture.ErrorCode(run).Should().Be("hsr.update-required");
        HsrModuleFixture.ErrorMessage(run).Should().Contain("4.7.0")
            .And.NotContain("rl hsr update open")
            .And.NotContain("Run:");
        var payload = HsrModuleFixture.Payload(run);
        payload.GetProperty("action").GetString().Should().Be("refused");
        payload.GetProperty("next").GetString().Should().Be("rl hsr update open");
        fixture.Gate.LastGameId.Should().Be("eco:hsr");
        fixture.Gate.LastInstanceId.Should().BeNull();
        fixture.Platform.Started.Should().BeEmpty("the gate must block before any process starts");
        fixture.Plays.Started.Should().BeEmpty("the gate must block before any session begins");
    }

    [Fact]
    public async Task PlayHandsOffToTheOfficialLauncherAndDirectStartsTheClient()
    {
        await using var fixture = await HsrModuleFixture.StartAsync();
        var launcher = fixture.WriteLauncher();

        var preview = HsrModuleFixture.Payload(await fixture.Ok("--json", "hsr", "play"));
        preview.GetProperty("action").GetString().Should().Be("preview");
        preview.GetProperty("command").GetString().Should().Be(launcher);
        preview.GetProperty("started").GetBoolean().Should().BeFalse();
        fixture.Platform.Started.Should().BeEmpty();
        fixture.Plays.Started.Should().BeEmpty();

        var launched = HsrModuleFixture.Payload(
            await fixture.Ok("--json", "hsr", "play", "--allow-launch"));
        launched.GetProperty("action").GetString().Should().Be("external-handoff");
        launched.GetProperty("started").GetBoolean().Should().BeTrue();

        var direct = HsrModuleFixture.Payload(
            await fixture.Ok("--json", "hsr", "play", "--allow-launch", "--direct"));
        direct.GetProperty("detail").GetString().Should().Contain("bypass");

        fixture.Platform.Started.Should().HaveCount(2);
        fixture.Platform.Started[0].FileName.Should().Be(launcher);
        fixture.Platform.Started[0].WorkingDirectory.Should().Be(Path.GetDirectoryName(launcher));
        fixture.Platform.Started[1].FileName
            .Should().Be(Path.Combine(fixture.GameRoot, "StarRail.exe"));
        fixture.Platform.Started[1].WorkingDirectory.Should().Be(fixture.GameRoot);

        fixture.Plays.Started.Should().HaveCount(2);
        var handoff = fixture.Plays.Started[0];
        handoff.Start.GameId.Should().Be("eco:hsr");
        handoff.Start.GameName.Should().Be("Honkai: Star Rail");
        handoff.Start.InstanceId.Should().Be(ContentInstanceIds.Single);
        handoff.Start.AccountId.Should().BeNull();
        handoff.Start.Source.Should().Be(PlaySessionSources.External);
        handoff.Start.Tracking.Should().Be(PlayTrackingModes.External);
        handoff.Evidence.Names.Should().Contain("HYP.exe").And.Contain("StarRail.exe");
        fixture.Plays.Started[1].Evidence.Names.Should().Equal("StarRail.exe");
    }

    [Fact]
    public async Task PlayWithoutTheOfficialLauncherRefusesTheHandOffButKeepsDirect()
    {
        await using var fixture = await HsrModuleFixture.StartAsync();

        var missing = await fixture.Fails("--json", "hsr", "play", "--allow-launch");
        HsrModuleFixture.ErrorCode(missing).Should().Be("hsr.launcher-missing");
        HsrModuleFixture.ErrorMessage(missing).Should().Contain("HYP.exe")
            .And.NotContain("rl ");
        HsrModuleFixture.Payload(missing).GetProperty("next").GetString()
            .Should().Be("rl hsr play --allow-launch --direct");
        fixture.Plays.Started.Should().BeEmpty("a refused hand-off must not begin a session");

        var direct = HsrModuleFixture.Payload(
            await fixture.Ok("--json", "hsr", "play", "--allow-launch", "--direct"));
        direct.GetProperty("started").GetBoolean().Should().BeTrue();
        fixture.Platform.Started.Should().ContainSingle()
            .Which.FileName.Should().Be(Path.Combine(fixture.GameRoot, "StarRail.exe"));
        fixture.Plays.Started.Should().ContainSingle()
            .Which.Evidence.Names.Should().Equal("StarRail.exe");
    }

    [Fact]
    public async Task UpdateOpenRefusesWhenTheLauncherIsMissing()
    {
        await using var fixture = await HsrModuleFixture.StartAsync();

        var run = await fixture.Fails("--json", "hsr", "update", "open");

        HsrModuleFixture.ErrorCode(run).Should().Be("hsr.launcher-missing");
        HsrModuleFixture.ErrorMessage(run).Should().Contain("HYP.exe");
        fixture.Platform.Started.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateOpenPreviewsThenStartsTheOfficialLauncher()
    {
        await using var fixture = await HsrModuleFixture.StartAsync();
        var launcher = fixture.WriteLauncher();

        var preview = HsrModuleFixture.Payload(
            await fixture.Ok("--json", "hsr", "update", "open"));
        preview.GetProperty("action").GetString().Should().Be("preview");
        preview.GetProperty("command").GetString().Should().Be(launcher);
        preview.GetProperty("started").GetBoolean().Should().BeFalse();
        fixture.Platform.Started.Should().BeEmpty();

        var run = await fixture.Ok("--json", "hsr", "update", "open", "--allow-launch");

        var payload = HsrModuleFixture.Payload(run);
        payload.GetProperty("command").GetString().Should().Be(launcher);
        payload.GetProperty("started").GetBoolean().Should().BeTrue();
        fixture.Platform.Started.Should().ContainSingle()
            .Which.FileName.Should().Be(launcher);
    }

    [Fact]
    public async Task VerifyIsPresenceOnlyAndReportsMissingFilesWithoutInventingAppInfo()
    {
        await using var fixture = await HsrModuleFixture.StartAsync();
        var verify = fixture.Host.Games.Single().Should().BeAssignableTo<IGameVerify>().Subject;
        var before = Snapshot(fixture.GameRoot);

        var healthy = await verify.VerifyAsync(null);
        healthy.Complete.Should().BeTrue();
        healthy.Checked.Should().Be(5);
        healthy.ChecksKind.Should().Be("presence");
        healthy.Warnings.Should().Contain(warning =>
            warning.Contains("presence-only", StringComparison.Ordinal));
        healthy.Findings.Should().BeEmpty();
        Snapshot(fixture.GameRoot).Should().Equal(before, "verification is read-only");

        File.Delete(Path.Combine(fixture.GameRoot, "StarRail.exe"));
        var broken = await verify.VerifyAsync(null);
        broken.Complete.Should().BeFalse();
        broken.Findings.Should().Contain(finding =>
            finding.Kind == "missing"
            && finding.Message.Contains("StarRail.exe", StringComparison.Ordinal));
        broken.Findings.Should().NotContain(finding =>
            finding.Message.Contains("app.info", StringComparison.Ordinal));

        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            verify.RepairAsync(new GameRepairRequest(
                HsrGame.Descriptor.EcosystemId, Confirmed: true)));
        exception.Code.Should().Be(GameUpdateErrorCodes.NotOwned);
        exception.Message.Should().Contain("rl hsr update open");
    }

    [Fact]
    public async Task ApplyNeverWritesAnOwnedInstallAndNamesTheOfficialLauncher()
    {
        await using var fixture = await HsrModuleFixture.StartAsync();
        var update = fixture.Host.Games.Single().Should().BeAssignableTo<IGameUpdate>().Subject;

        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            update.ApplyAsync(new GameUpdateRequest(
                HsrGame.Descriptor.EcosystemId, Confirmed: true, AllowDownload: true)));

        exception.Code.Should().Be(GameUpdateErrorCodes.NotOwned);
        exception.Message.Should().Contain("rl hsr update open");
        exception.Message.Should().Contain("Sophon");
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
