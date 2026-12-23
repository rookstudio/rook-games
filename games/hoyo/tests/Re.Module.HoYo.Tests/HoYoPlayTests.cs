using FluentAssertions;
using Re.Eco.HoYo;
using Re.Product;

namespace Re.Module.HoYo.Tests;

/// <summary>Shared play, update and verify tests for the HoYo modules without Steam support.</summary>
public abstract class HoYoPlayTests
{
    protected abstract HoYoModuleTestProfile Profile { get; }

    [Fact]
    public async Task PlayRefusesAStaleMandatoryClientWithTheGatesNext()
    {
        await using var fixture = await HoYoModuleFixture.StartAsync(Profile);
        fixture.Gate.Decision = new LaunchGateDecision(
            false,
            $"{Profile.EcosystemId} runs only on {Profile.SetupAlternateVersion}; "
            + $"{Profile.DefaultVersion} is not that version.",
            $"rl {Profile.ModuleId} update open");

        var run = await fixture.Fails(
            "--json", Profile.ModuleId, "play", "--allow-launch");

        HoYoModuleFixture.ErrorCode(run).Should().Be($"{Profile.ModuleId}.update-required");
        HoYoModuleFixture.ErrorMessage(run).Should().Contain(Profile.SetupAlternateVersion)
            .And.NotContain($"rl {Profile.ModuleId} update open")
            .And.NotContain("Run:");
        var payload = HoYoModuleFixture.Payload(run);
        payload.GetProperty("action").GetString().Should().Be("refused");
        payload.GetProperty("next").GetString().Should().Be(
            $"rl {Profile.ModuleId} update open");
        fixture.Gate.LastGameId.Should().Be(Profile.EcosystemId);
        fixture.Gate.LastInstanceId.Should().BeNull();
        fixture.Platform.Started.Should().BeEmpty("the gate must block before any process starts");
        fixture.Plays.Started.Should().BeEmpty("the gate must block before any session begins");
    }

    [Fact]
    public async Task PlayHandsOffToTheOfficialLauncherAndDirectStartsTheClient()
    {
        await using var fixture = await HoYoModuleFixture.StartAsync(Profile);
        var launcher = fixture.WriteLauncher();

        var preview = HoYoModuleFixture.Payload(
            await fixture.Ok("--json", Profile.ModuleId, "play"));
        preview.GetProperty("action").GetString().Should().Be("preview");
        preview.GetProperty("command").GetString().Should().Be(launcher);
        preview.GetProperty("started").GetBoolean().Should().BeFalse();
        fixture.Platform.Started.Should().BeEmpty();
        fixture.Plays.Started.Should().BeEmpty();

        var launched = HoYoModuleFixture.Payload(
            await fixture.Ok("--json", Profile.ModuleId, "play", "--allow-launch"));
        launched.GetProperty("action").GetString().Should().Be("external-handoff");
        launched.GetProperty("started").GetBoolean().Should().BeTrue();

        var direct = HoYoModuleFixture.Payload(
            await fixture.Ok("--json", Profile.ModuleId, "play", "--allow-launch", "--direct"));
        direct.GetProperty("detail").GetString().Should().Contain("bypass");

        fixture.Platform.Started.Should().HaveCount(2);
        fixture.Platform.Started[0].FileName.Should().Be(launcher);
        fixture.Platform.Started[0].WorkingDirectory.Should().Be(Path.GetDirectoryName(launcher));
        fixture.Platform.Started[1].FileName
            .Should().Be(Path.Combine(fixture.GameRoot, Profile.ExecutableName));
        fixture.Platform.Started[1].WorkingDirectory.Should().Be(fixture.GameRoot);

        fixture.Plays.Started.Should().HaveCount(2);
        var handoff = fixture.Plays.Started[0];
        handoff.Start.GameId.Should().Be(Profile.EcosystemId);
        handoff.Start.GameName.Should().Be(Profile.DisplayName);
        handoff.Start.InstanceId.Should().Be(ContentInstanceIds.Single);
        handoff.Start.AccountId.Should().BeNull();
        handoff.Start.Source.Should().Be(PlaySessionSources.External);
        handoff.Start.Tracking.Should().Be(PlayTrackingModes.External);
        handoff.Evidence.Names.Should().Contain("HYP.exe").And.Contain(Profile.ExecutableName);
        fixture.Plays.Started[1].Evidence.Names.Should().Equal(Profile.ExecutableName);
    }

    [Fact]
    public async Task PlayWithoutTheOfficialLauncherRefusesTheHandOffButKeepsDirect()
    {
        await using var fixture = await HoYoModuleFixture.StartAsync(Profile);

        var missing = await fixture.Fails(
            "--json", Profile.ModuleId, "play", "--allow-launch");
        HoYoModuleFixture.ErrorCode(missing).Should().Be($"{Profile.ModuleId}.launcher-missing");
        HoYoModuleFixture.ErrorMessage(missing).Should().Contain("HYP.exe")
            .And.NotContain("rl ");
        HoYoModuleFixture.Payload(missing).GetProperty("next").GetString()
            .Should().Be($"rl {Profile.ModuleId} play --allow-launch --direct");
        fixture.Plays.Started.Should().BeEmpty("a refused hand-off must not begin a session");

        var direct = HoYoModuleFixture.Payload(
            await fixture.Ok("--json", Profile.ModuleId, "play", "--allow-launch", "--direct"));
        direct.GetProperty("started").GetBoolean().Should().BeTrue();
        fixture.Platform.Started.Should().ContainSingle()
            .Which.FileName.Should().Be(Path.Combine(fixture.GameRoot, Profile.ExecutableName));
        fixture.Plays.Started.Should().ContainSingle()
            .Which.Evidence.Names.Should().Equal(Profile.ExecutableName);
    }

    [Fact]
    public async Task UpdateOpenRefusesWhenTheLauncherIsMissing()
    {
        await using var fixture = await HoYoModuleFixture.StartAsync(Profile);

        var run = await fixture.Fails("--json", Profile.ModuleId, "update", "open");

        HoYoModuleFixture.ErrorCode(run).Should().Be($"{Profile.ModuleId}.launcher-missing");
        HoYoModuleFixture.ErrorMessage(run).Should().Contain("HYP.exe");
        fixture.Platform.Started.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateOpenPreviewsThenStartsTheOfficialLauncher()
    {
        await using var fixture = await HoYoModuleFixture.StartAsync(Profile);
        var launcher = fixture.WriteLauncher();

        var preview = HoYoModuleFixture.Payload(
            await fixture.Ok("--json", Profile.ModuleId, "update", "open"));
        preview.GetProperty("action").GetString().Should().Be("preview");
        preview.GetProperty("command").GetString().Should().Be(launcher);
        preview.GetProperty("started").GetBoolean().Should().BeFalse();
        fixture.Platform.Started.Should().BeEmpty();

        var run = await fixture.Ok(
            "--json", Profile.ModuleId, "update", "open", "--allow-launch");

        var payload = HoYoModuleFixture.Payload(run);
        payload.GetProperty("command").GetString().Should().Be(launcher);
        payload.GetProperty("started").GetBoolean().Should().BeTrue();
        fixture.Platform.Started.Should().ContainSingle()
            .Which.FileName.Should().Be(launcher);
    }

    [Fact]
    public async Task VerifyIsPresenceOnlyAndReportsMissingFilesWithoutInventingAppInfo()
    {
        await using var fixture = await HoYoModuleFixture.StartAsync(Profile);
        var verify = fixture.Host.Games.Single(game => game.Id == Profile.EcosystemId)
            .Should().BeAssignableTo<IGameVerify>().Subject;
        var before = Snapshot(fixture.GameRoot);

        var healthy = await verify.VerifyAsync(null);
        healthy.Complete.Should().BeTrue();
        healthy.Checked.Should().Be(5);
        healthy.ChecksKind.Should().Be("presence");
        healthy.Warnings.Should().Contain(warning =>
            warning.Contains("presence-only", StringComparison.Ordinal));
        healthy.Findings.Should().BeEmpty();
        Snapshot(fixture.GameRoot).Should().Equal(before, "verification is read-only");

        File.Delete(Path.Combine(fixture.GameRoot, Profile.ExecutableName));
        var broken = await verify.VerifyAsync(null);
        broken.Complete.Should().BeFalse();
        broken.Findings.Should().Contain(finding =>
            finding.Kind == "missing"
            && finding.Message.Contains(Profile.ExecutableName, StringComparison.Ordinal));
        broken.Findings.Should().NotContain(finding =>
            finding.Message.Contains("app.info", StringComparison.Ordinal));

        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            verify.RepairAsync(new GameRepairRequest(
                Profile.Descriptor.EcosystemId, Confirmed: true)));
        exception.Code.Should().Be(GameUpdateErrorCodes.NotOwned);
        exception.Message.Should().Contain($"rl {Profile.ModuleId} update open");
    }

    [Fact]
    public async Task ApplyNeverWritesAnOwnedInstallAndNamesTheOfficialLauncher()
    {
        await using var fixture = await HoYoModuleFixture.StartAsync(Profile);
        var update = fixture.Host.Games.Single(game => game.Id == Profile.EcosystemId)
            .Should().BeAssignableTo<IGameUpdate>().Subject;

        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            update.ApplyAsync(new GameUpdateRequest(
                Profile.Descriptor.EcosystemId, Confirmed: true, AllowDownload: true)));

        exception.Code.Should().Be(GameUpdateErrorCodes.NotOwned);
        exception.Message.Should().Contain($"rl {Profile.ModuleId} update open");
        exception.Message.Should().Contain("Sophon");
    }

    protected static List<string> Snapshot(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path =>
            {
                var info = new FileInfo(path);
                return $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            })
            .ToList();
}
