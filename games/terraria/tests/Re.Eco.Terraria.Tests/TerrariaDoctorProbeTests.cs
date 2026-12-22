using FluentAssertions;
using Re.Application.Doctor;
using Re.Module.Terraria;
using Re.Steam;

namespace Re.Eco.Terraria.Tests;

public sealed class TerrariaDoctorProbeTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-terraria-doctor", Guid.NewGuid().ToString("n"));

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
    }

    [Fact]
    public async Task MissingSteamIsAnErrorWithRemediation()
    {
        var (game, _) = Game(environment: null, layout: Layout());
        var findings = await new TerrariaDoctorProbe(game).InspectAsync();

        findings.Should().ContainSingle()
            .Which.Code.Should().Be(TerrariaDoctorProbe.SteamMissing);
        findings[0].Severity.Should().Be(DoctorSeverity.Error);
        findings[0].Remediation.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task MissingAppsAreWarningFindings()
    {
        var (game, _) = Game(environment: Environment(terraria: false, tmod: false), layout: Layout());
        var findings = await new TerrariaDoctorProbe(game).InspectAsync();

        findings.Should().Contain(finding => finding.Code == TerrariaDoctorProbe.AppMissing);
        findings.Count(finding => finding.Code == TerrariaDoctorProbe.AppMissing)
            .Should().Be(2);
    }

    [Fact]
    public async Task AMalformedManifestIsNamedAndDoesNotHideOtherApps()
    {
        var root = Path.Combine(_root, "steam");
        Directory.CreateDirectory(Path.Combine(root, "steamapps", "common", "tModLoader"));
        File.WriteAllText(
            Path.Combine(root, "steamapps", "appmanifest_1281930.acf"),
            "\"AppState\" { \"name\" ");
        var environment = SteamEnvironment.Discover(
            [105600, 1281930],
            new SteamDiscoveryOptions(Root: root, Home: _root))!;
        var (game, _) = Game(environment, Layout());

        var findings = await new TerrariaDoctorProbe(game).InspectAsync();

        findings.Should().Contain(finding => finding.Code == TerrariaDoctorProbe.ManifestUnreadable);
    }

    [Fact]
    public async Task AnUnwritableModsDirectoryIsAWarning()
    {
        if (OperatingSystem.IsWindows())
            return;

        var layout = Layout();
        Directory.CreateDirectory(layout.Mods);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                layout.Mods,
                UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }
        try
        {
            var (game, _) = Game(Environment(terraria: true, tmod: true), layout);
            var findings = await new TerrariaDoctorProbe(game).InspectAsync();

            findings.Should().Contain(finding =>
                finding.Code == TerrariaDoctorProbe.EnabledListUnwritable);
        }
        finally
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    layout.Mods,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }

    [Fact]
    public async Task RecordedWorkshopItemWithoutContentIsAWarning()
    {
        var root = Path.Combine(_root, "steam");
        WriteApp(root, 105600, "Terraria");
        WriteApp(root, 1281930, "tModLoader");
        var workshop = Path.Combine(root, "steamapps", "workshop");
        Directory.CreateDirectory(workshop);
        File.WriteAllText(
            Path.Combine(workshop, "appworkshop_1281930.acf"),
            """
            "AppWorkshop"
            {
                "appid" "1281930"
                "WorkshopItemsInstalled"
                {
                    "42" { "size" "7" "timeupdated" "1700000000" "manifest" "1" }
                }
            }
            """);
        var environment = SteamEnvironment.Discover(
            [105600, 1281930],
            new SteamDiscoveryOptions(Root: root, Home: _root))!;
        var (game, _) = Game(environment, Layout());

        var findings = await new TerrariaDoctorProbe(game).InspectAsync();

        var finding = findings.Should().ContainSingle(item =>
            item.Code == TerrariaDoctorProbe.WorkshopContentMissing).Subject;
        finding.Severity.Should().Be(DoctorSeverity.Warning);
        finding.Details!["itemId"].Should().Be("42");
    }

    [Fact]
    public async Task SteamDlcIdsAreInformationWithoutAContentMapping()
    {
        var root = Path.Combine(_root, "steam");
        WriteApp(root, 105600, "Terraria");
        WriteApp(
            root, 1281930, "tModLoader",
            extraAcf: """
                "InstalledDepots"
                {
                    "1281931" { "manifest" "1" "size" "1" "dlcappid" "1281935" }
                }
                """);
        var environment = SteamEnvironment.Discover(
            [105600, 1281930],
            new SteamDiscoveryOptions(Root: root, Home: _root))!;
        var (game, _) = Game(environment, Layout());

        var findings = await new TerrariaDoctorProbe(game).InspectAsync();

        findings.Should().Contain(finding =>
            finding.Code == TerrariaDoctorProbe.SteamDlc
            && finding.Severity == DoctorSeverity.Information
            && finding.Details!["appIds"] == "1281935");
    }

    private TerrariaLayout Layout() =>
        TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));

    private SteamEnvironment Environment(bool terraria, bool tmod)
    {
        var root = Path.Combine(_root, "steam");
        Directory.CreateDirectory(Path.Combine(root, "steamapps", "common"));
        if (terraria)
            WriteApp(root, 105600, "Terraria");
        if (tmod)
            WriteApp(root, 1281930, "tModLoader");
        return SteamEnvironment.Discover(
            [105600, 1281930],
            new SteamDiscoveryOptions(Root: root, Home: _root))!;
    }

    private (TerrariaGame Game, TerrariaMods Mods) Game(
        SteamEnvironment? environment,
        TerrariaLayout layout)
    {
        var handoff = environment is null ? null : new FakeExternalHandoff();
        var mods = new TerrariaMods(layout, environment, handoff, catalog: null);
        var discovery = environment is null
            ? SteamEnvironment.Describe(new SteamDiscoveryOptions(
                Home: Path.Combine(_root, "empty-home"),
                XdgDataHome: Path.Combine(_root, "empty-data")))
            : new SteamDiscoveryReport(
                environment.Root,
                environment.SearchedRoots,
                environment.Libraries.Select(library => library.Root).ToArray(),
                environment.DiscoveryDetail);
        return (new TerrariaGame(layout, environment, handoff, mods, discovery), mods);
    }

    private static void WriteApp(
        string root,
        uint id,
        string name,
        string extraAcf = "")
    {
        var install = Path.Combine(root, "steamapps", "common", name);
        Directory.CreateDirectory(install);
        File.WriteAllText(
            Path.Combine(root, "steamapps", $"appmanifest_{id}.acf"),
            $$"""
            "AppState"
            {
                "name" "{{name}}"
                "StateFlags" "4"
                "installdir" "{{name}}"
            {{extraAcf}}
            }
            """);
    }
}
