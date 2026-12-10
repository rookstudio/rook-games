using FluentAssertions;
using Re.Eco.Honkai;
using Re.Product;

namespace Re.Module.Honkai.Tests;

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
        HonkaiModuleFixture.ErrorMessage(run).Should().Contain("rl honkai update open");
        HonkaiModuleFixture.ErrorNext(run).Should().Be("rl honkai update open");
        fixture.Gate.LastGameId.Should().Be("eco:honkai");
        fixture.Gate.LastInstanceId.Should().BeNull();
        fixture.Platform.Started.Should().BeEmpty("the gate must block before any process starts");
    }

    [Fact]
    public async Task PlayPreviewsWithoutConsentAndStartsTheClientWithIt()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync();

        var preview = HonkaiModuleFixture.Payload(
            await fixture.Ok("--json", "honkai", "play"));
        preview.GetProperty("action").GetString().Should().Be("preview");
        preview.GetProperty("started").GetBoolean().Should().BeFalse();
        fixture.Platform.Started.Should().BeEmpty();

        var launched = HonkaiModuleFixture.Payload(
            await fixture.Ok("--json", "honkai", "play", "--allow-launch"));
        launched.GetProperty("action").GetString().Should().Be("external-handoff");
        launched.GetProperty("started").GetBoolean().Should().BeTrue();

        var start = fixture.Platform.Started.Should().ContainSingle().Subject;
        start.FileName.Should().Be(Path.Combine(fixture.GameRoot, "BH3.exe"));
        start.WorkingDirectory.Should().Be(fixture.GameRoot);
        start.ShellExecute.Should().BeFalse();
    }

    [Fact]
    public async Task ASteamInstallHandsLaunchAndUpdateToSteam()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync(install: false);
        var steamRoot = Path.Combine(fixture.Root, "steam-game");
        fixture.WriteInstall(steamRoot, version: "9.0.0");
        fixture.Platform.SetRegistry(HonkaiIdentity.SteamRegistryKey, steamRoot);

        var play = HonkaiModuleFixture.Payload(
            await fixture.Ok("--json", "honkai", "play", "--allow-launch"));
        play.GetProperty("command").GetString().Should().Be(HonkaiIdentity.SteamRunUrl);

        var opened = HonkaiModuleFixture.Payload(
            await fixture.Ok("--json", "honkai", "update", "open"));
        opened.GetProperty("command").GetString().Should().Be(HonkaiIdentity.SteamRunUrl);

        fixture.Platform.Started.Should().HaveCount(2);
        fixture.Platform.Started.Should().OnlyContain(start =>
            start.FileName == HonkaiIdentity.SteamRunUrl && start.ShellExecute);

        var update = fixture.Host.Games.Single().Should().BeAssignableTo<IGameUpdate>().Subject;
        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            update.ApplyAsync(new GameUpdateRequest(
                HonkaiIdentity.EcosystemId, Confirmed: true, AllowDownload: true)));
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
    }

    [Fact]
    public async Task UpdateOpenStartsTheOfficialLauncher()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync();
        var launcher = fixture.WriteLauncher();

        var run = await fixture.Ok("--json", "honkai", "update", "open");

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
        var verify = fixture.Host.Games.Single().Should().BeAssignableTo<IGameVerify>().Subject;
        var before = Snapshot(fixture.GameRoot);

        var healthy = await verify.VerifyAsync(null);
        healthy.Complete.Should().BeTrue();
        healthy.Checked.Should().Be(6);
        Snapshot(fixture.GameRoot).Should().Equal(before);

        File.Delete(Path.Combine(fixture.GameRoot, "BH3.exe"));
        var broken = await verify.VerifyAsync(null);
        broken.Complete.Should().BeFalse();
        broken.Findings.Should().Contain(finding =>
            finding.Kind == "missing"
            && finding.Message.Contains("BH3.exe", StringComparison.Ordinal));

        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            verify.RepairAsync(new GameRepairRequest(
                HonkaiIdentity.EcosystemId, Confirmed: true)));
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
