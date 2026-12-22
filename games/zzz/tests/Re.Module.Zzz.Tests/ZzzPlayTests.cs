using FluentAssertions;
using Re.Eco.HoYo;
using Re.Product;

namespace Re.Module.Zzz.Tests;

public sealed class ZzzPlayTests
{
    [Fact]
    public async Task PlayRefusesAStaleMandatoryClientWithTheGatesNext()
    {
        await using var fixture = await ZzzModuleFixture.StartAsync();
        fixture.Gate.Decision = new LaunchGateDecision(
            false,
            "eco:zzz runs only on 3.4.0; 3.3.0 is not that version.",
            "rl zzz update open");

        var run = await fixture.Fails("--json", "zzz", "play", "--allow-launch");

        ZzzModuleFixture.ErrorCode(run).Should().Be("zzz.update-required");
        ZzzModuleFixture.ErrorMessage(run).Should().Contain("3.4.0")
            .And.NotContain("rl zzz update open")
            .And.NotContain("Run:");
        var payload = ZzzModuleFixture.Payload(run);
        payload.GetProperty("action").GetString().Should().Be("refused");
        payload.GetProperty("next").GetString().Should().Be("rl zzz update open");
        fixture.Gate.LastGameId.Should().Be("eco:zzz");
        fixture.Gate.LastInstanceId.Should().BeNull();
        fixture.Platform.Started.Should().BeEmpty("the gate must block before any process starts");
        fixture.Plays.Started.Should().BeEmpty("the gate must block before any session begins");
    }

    [Fact]
    public async Task PlayHandsOffToTheOfficialLauncherAndDirectStartsTheClient()
    {
        await using var fixture = await ZzzModuleFixture.StartAsync();
        var launcher = fixture.WriteLauncher();

        var preview = ZzzModuleFixture.Payload(await fixture.Ok("--json", "zzz", "play"));
        preview.GetProperty("action").GetString().Should().Be("preview");
        preview.GetProperty("command").GetString().Should().Be(launcher);
        preview.GetProperty("started").GetBoolean().Should().BeFalse();
        fixture.Platform.Started.Should().BeEmpty();
        fixture.Plays.Started.Should().BeEmpty();

        var launched = ZzzModuleFixture.Payload(
            await fixture.Ok("--json", "zzz", "play", "--allow-launch"));
        launched.GetProperty("action").GetString().Should().Be("external-handoff");
        launched.GetProperty("started").GetBoolean().Should().BeTrue();

        var direct = ZzzModuleFixture.Payload(
            await fixture.Ok("--json", "zzz", "play", "--allow-launch", "--direct"));
        direct.GetProperty("detail").GetString().Should().Contain("bypass");

        fixture.Platform.Started.Should().HaveCount(2);
        fixture.Platform.Started[0].FileName.Should().Be(launcher);
        fixture.Platform.Started[0].WorkingDirectory.Should().Be(Path.GetDirectoryName(launcher));
        fixture.Platform.Started[1].FileName
            .Should().Be(Path.Combine(fixture.GameRoot, "ZenlessZoneZero.exe"));
        fixture.Platform.Started[1].WorkingDirectory.Should().Be(fixture.GameRoot);

        fixture.Plays.Started.Should().HaveCount(2);
        var handoff = fixture.Plays.Started[0];
        handoff.Start.GameId.Should().Be("eco:zzz");
        handoff.Start.GameName.Should().Be("Zenless Zone Zero");
        handoff.Start.InstanceId.Should().Be(ContentInstanceIds.Single);
        handoff.Start.AccountId.Should().BeNull();
        handoff.Start.Source.Should().Be(PlaySessionSources.External);
        handoff.Start.Tracking.Should().Be(PlayTrackingModes.External);
        handoff.Evidence.Names.Should().Contain("HYP.exe").And.Contain("ZenlessZoneZero.exe");
        fixture.Plays.Started[1].Evidence.Names.Should().Equal("ZenlessZoneZero.exe");
    }

    [Fact]
    public async Task PlayWithoutTheOfficialLauncherRefusesTheHandOffButKeepsDirect()
    {
        await using var fixture = await ZzzModuleFixture.StartAsync();

        var missing = await fixture.Fails("--json", "zzz", "play", "--allow-launch");
        ZzzModuleFixture.ErrorCode(missing).Should().Be("zzz.launcher-missing");
        ZzzModuleFixture.ErrorMessage(missing).Should().Contain("HYP.exe")
            .And.NotContain("rl ");
        ZzzModuleFixture.Payload(missing).GetProperty("next").GetString()
            .Should().Be("rl zzz play --allow-launch --direct");
        fixture.Plays.Started.Should().BeEmpty("a refused hand-off must not begin a session");

        var direct = ZzzModuleFixture.Payload(
            await fixture.Ok("--json", "zzz", "play", "--allow-launch", "--direct"));
        direct.GetProperty("started").GetBoolean().Should().BeTrue();
        fixture.Platform.Started.Should().ContainSingle()
            .Which.FileName.Should().Be(Path.Combine(fixture.GameRoot, "ZenlessZoneZero.exe"));
        fixture.Plays.Started.Should().ContainSingle()
            .Which.Evidence.Names.Should().Equal("ZenlessZoneZero.exe");
    }

    [Fact]
    public async Task UpdateOpenRefusesWhenTheLauncherIsMissing()
    {
        await using var fixture = await ZzzModuleFixture.StartAsync();

        var run = await fixture.Fails("--json", "zzz", "update", "open");

        ZzzModuleFixture.ErrorCode(run).Should().Be("zzz.launcher-missing");
        ZzzModuleFixture.ErrorMessage(run).Should().Contain("HYP.exe");
        fixture.Platform.Started.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateOpenPreviewsThenStartsTheOfficialLauncher()
    {
        await using var fixture = await ZzzModuleFixture.StartAsync();
        var launcher = fixture.WriteLauncher();

        var preview = ZzzModuleFixture.Payload(
            await fixture.Ok("--json", "zzz", "update", "open"));
        preview.GetProperty("action").GetString().Should().Be("preview");
        preview.GetProperty("command").GetString().Should().Be(launcher);
        preview.GetProperty("started").GetBoolean().Should().BeFalse();
        fixture.Platform.Started.Should().BeEmpty();

        var run = await fixture.Ok("--json", "zzz", "update", "open", "--allow-launch");

        var payload = ZzzModuleFixture.Payload(run);
        payload.GetProperty("command").GetString().Should().Be(launcher);
        payload.GetProperty("started").GetBoolean().Should().BeTrue();
        fixture.Platform.Started.Should().ContainSingle()
            .Which.FileName.Should().Be(launcher);
    }

    [Fact]
    public async Task VerifyIsPresenceOnlyAndReportsMissingFilesWithoutInventingAppInfo()
    {
        await using var fixture = await ZzzModuleFixture.StartAsync();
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

        File.Delete(Path.Combine(fixture.GameRoot, "ZenlessZoneZero.exe"));
        var broken = await verify.VerifyAsync(null);
        broken.Complete.Should().BeFalse();
        broken.Findings.Should().Contain(finding =>
            finding.Kind == "missing"
            && finding.Message.Contains("ZenlessZoneZero.exe", StringComparison.Ordinal));
        broken.Findings.Should().NotContain(finding =>
            finding.Message.Contains("app.info", StringComparison.Ordinal));

        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            verify.RepairAsync(new GameRepairRequest(
                ZzzGame.Descriptor.EcosystemId, Confirmed: true)));
        exception.Code.Should().Be(GameUpdateErrorCodes.NotOwned);
        exception.Message.Should().Contain("rl zzz update open");
    }

    [Fact]
    public async Task ApplyNeverWritesAnOwnedInstallAndNamesTheOfficialLauncher()
    {
        await using var fixture = await ZzzModuleFixture.StartAsync();
        var update = fixture.Host.Games.Single().Should().BeAssignableTo<IGameUpdate>().Subject;

        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            update.ApplyAsync(new GameUpdateRequest(
                ZzzGame.Descriptor.EcosystemId, Confirmed: true, AllowDownload: true)));

        exception.Code.Should().Be(GameUpdateErrorCodes.NotOwned);
        exception.Message.Should().Contain("rl zzz update open");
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
