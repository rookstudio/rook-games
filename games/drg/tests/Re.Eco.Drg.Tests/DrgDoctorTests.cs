using FluentAssertions;

namespace Re.Eco.Drg.Tests;

public sealed class DrgDoctorTests
{
    [Fact]
    public async Task MissingGameFailsTheDoctorWithoutThrowing()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var integrator = new DrgIntegrator(layout, () => false);
        var game = new DrgGame(layout, null, null, profiles, integrator, () => false);

        var report = await DrgDoctor.InspectAsync(game);

        report.Healthy.Should().BeFalse();
        report.Checks.Should().Contain(check =>
            check.Code == "drg.game" && check.Status == DrgCheckStatus.Fail);
        report.Checks.Should().Contain(check =>
            check.Code == "drg.main-pak" && check.Status == DrgCheckStatus.Fail);
        report.FirstFailure.Should().NotBeNull();
    }
}
