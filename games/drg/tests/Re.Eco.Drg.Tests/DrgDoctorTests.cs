using FluentAssertions;
using Re.Steam;

namespace Re.Eco.Drg.Tests;

public sealed class DrgDoctorTests
{
    [Fact]
    public async Task MissingGameFailsTheDoctorWithoutThrowing()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var integrator = new DrgIntegrator(layout, () => false, codec: TestPakCodec.Instance);
        var game = new DrgGame(layout, null, null, profiles, integrator, () => false);

        var report = await DrgDoctor.InspectAsync(game);

        report.Healthy.Should().BeFalse();
        report.Checks.Should().Contain(check =>
            check.Code == "drg.game" && check.Status == DrgCheckStatus.Fail);
        report.Checks.Should().Contain(check =>
            check.Code == "drg.main-pak" && check.Status == DrgCheckStatus.Fail);
        report.FirstFailure.Should().NotBeNull();
    }

    [Fact]
    public async Task SharedDepotWithoutItsOwningManifestIsAWarning()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var steamRoot = Path.Combine(temp.Path, "steam");
        var install = Path.Combine(
            steamRoot, "steamapps", "common", DrgSteam.InstallDirectoryName);
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(steamRoot, "steam.sh"), "#!/bin/sh\n");
        File.WriteAllText(
            Path.Combine(steamRoot, "steamapps", $"appmanifest_{DrgSteam.AppId}.acf"),
            $$"""
            "AppState"
            {
                "appid" "{{DrgSteam.AppId}}"
                "name" "Deep Rock Galactic"
                "StateFlags" "4"
                "installdir" "{{DrgSteam.InstallDirectoryName}}"
                "SharedDepots"
                {
                    "228986" "228980"
                }
            }
            """);
        var environment = SteamEnvironment.Discover(
            [DrgSteam.AppId], new SteamDiscoveryOptions(Root: steamRoot))!;
        var profiles = new DrgProfiles(layout);
        var integrator = new DrgIntegrator(layout, () => false, codec: TestPakCodec.Instance);
        var game = new DrgGame(
            layout, environment, null, profiles, integrator, () => false);

        var report = await DrgDoctor.InspectAsync(game);

        report.Checks.Should().Contain(check =>
            check.Code == "drg.shared-depots"
            && check.Status == DrgCheckStatus.Warning
            && check.Detail.Contains("228980"));
    }
}
