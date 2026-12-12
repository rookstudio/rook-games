using FluentAssertions;
using Re.Application.Doctor;
using Re.Eco.RimWorld;
using Re.Steam;

namespace Re.Module.RimWorld.Tests;

public sealed class RimWorldDoctorProbeTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-rimworld-doctor-tests", Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task MissingGameAndConfigAreActionableButNotErrors()
    {
        var workspace = new RimWorldWorkspace(
            Path.Combine(_root, "data"),
            Path.Combine(_root, "missing-game"),
            Path.Combine(_root, "missing-config"));
        var probe = new RimWorldDoctorProbe(workspace);

        var findings = await probe.InspectAsync();

        findings.Should().Contain(finding =>
            finding.Code == RimWorldDoctorProbe.GameMissing
            && finding.Severity == DoctorSeverity.Warning
            && finding.Remediation == "setup-rimworld");
        findings.Should().Contain(finding =>
            finding.Code == RimWorldDoctorProbe.SteamMissing
            && finding.Severity == DoctorSeverity.Information);
    }

    [Fact]
    public async Task SteamDlcRecordedWithoutItsContentFolderIsReported()
    {
        var steam = Path.Combine(_root, "steam");
        var apps = Path.Combine(steam, "steamapps");
        var game = Path.Combine(apps, "common", "RimWorld");
        Directory.CreateDirectory(Path.Combine(game, "Data", "Core", "About"));
        File.WriteAllText(
            Path.Combine(game, "Data", "Core", "About", "About.xml"),
            "<ModMetaData><name>Core</name><author>Ludeon Studios</author>"
            + "<packageId>ludeon.rimworld</packageId><modVersion>1.6</modVersion>"
            + "</ModMetaData>");
        Directory.CreateDirectory(Path.Combine(game, "Mods"));
        File.WriteAllText(Path.Combine(steam, "steam.sh"), "#!/bin/sh\n");
        File.WriteAllText(
            Path.Combine(apps, "appmanifest_294100.acf"),
            """
            "AppState"
            {
                "appid" "294100"
                "name" "RimWorld"
                "StateFlags" "4"
                "installdir" "RimWorld"
                "buildid" "1"
                "InstalledDepots"
                {
                    "294101" { "manifest" "1" "size" "1" "dlcappid" "1149640" }
                }
            }
            """);
        var environment = SteamEnvironment.Discover(
            [RimWorldDiscovery.SteamAppId], new SteamDiscoveryOptions(Root: steam));
        environment.Should().NotBeNull();
        var workspace = new RimWorldWorkspace(
            Path.Combine(_root, "data"),
            game,
            Path.Combine(_root, "config"),
            environment);
        var probe = new RimWorldDoctorProbe(workspace);

        var findings = await probe.InspectAsync();

        findings.Should().Contain(finding =>
            finding.Code == RimWorldDoctorProbe.DlcIssue
            && finding.Severity == DoctorSeverity.Warning
            && finding.Remediation == "check-rimworld-dlc"
            && finding.Message!.Contains("Royalty"));
    }
}
