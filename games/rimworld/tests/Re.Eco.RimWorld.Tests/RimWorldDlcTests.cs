using FluentAssertions;
using Re.Steam;

namespace Re.Eco.RimWorld.Tests;

public sealed class RimWorldDlcTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-rimworld-dlc-tests", Guid.NewGuid().ToString("n"));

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
    public void ReconcilesSteamDepotsWithDataFolders()
    {
        var content = Content("game");
        AddDlc(content, "Core");
        AddDlc(content, "Royalty");
        AddDlc(content, "Anomaly");
        var steam = Steam(
            (1149640, 1149640),
            (1392840, 1392840),
            (2380740, 2380740),
            (999999, 999999));

        var state = RimWorldDlc.Inspect(content, steam);

        state.Content.Should().BeEquivalentTo(
        [
            new RimWorldDlcContent(
                1149640, "Royalty", true, true,
                Path.Combine(content, "Data", "Royalty")),
            new RimWorldDlcContent(1392840, "Ideology", true, false, null),
            new RimWorldDlcContent(
                2380740, "Anomaly", true, true,
                Path.Combine(content, "Data", "Anomaly")),
            new RimWorldDlcContent(999999, "DLC 999999", true, false, null),
        ]);
        state.Issues.Select(issue => issue.Code).Should().BeEquivalentTo(
            [RimWorldDiagnosticCodes.DlcContentMissing, RimWorldDiagnosticCodes.DlcUnknownApp]);
    }

    [Fact]
    public void ReadsContentWithoutSteamAndDoesNotInventAMismatch()
    {
        var content = Content("game");
        AddDlc(content, "Core");
        AddDlc(content, "Biotech");

        var state = RimWorldDlc.Inspect(content, null);

        state.Content.Should().ContainSingle().Which.Should().Be(new RimWorldDlcContent(
            1826140, "Biotech", false, true, Path.Combine(content, "Data", "Biotech")));
        state.Issues.Should().BeEmpty();
    }

    [Fact]
    public void WarnsWhenAFolderIsInstalledButOtherSteamDlcOmitsIt()
    {
        var content = Content("game");
        AddDlc(content, "Core");
        AddDlc(content, "Royalty");
        AddDlc(content, "Biotech");
        var steam = Steam((1149640, 1149640));

        var state = RimWorldDlc.Inspect(content, steam);

        state.Content.Should().Contain(new RimWorldDlcContent(
            1826140, "Biotech", false, true, Path.Combine(content, "Data", "Biotech")));
        state.Issues.Should().ContainSingle().Which.Code.Should()
            .Be(RimWorldDiagnosticCodes.DlcManifestMismatch);
    }

    private string Content(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void AddDlc(string content, string name)
    {
        var about = Path.Combine(content, "Data", name, "About");
        Directory.CreateDirectory(about);
        File.WriteAllText(
            Path.Combine(about, "About.xml"),
            $"<ModMetaData><packageId>ludeon.rimworld.{name.ToLowerInvariant()}</packageId>"
            + $"<name>{name}</name></ModMetaData>");
    }

    private SteamEnvironment Steam(params (uint Depot, uint Dlc)[] depots)
    {
        var steamApps = Path.Combine(_root, "steam", "steamapps");
        Directory.CreateDirectory(Path.Combine(steamApps, "common", "RimWorld"));
        var installed = string.Join(
            "\n",
            depots.Select(item => $$"""
                "{{item.Depot}}" { "manifest" "1" "size" "1024" "dlcappid" "{{item.Dlc}}" }
                """));
        File.WriteAllText(
            Path.Combine(steamApps, "appmanifest_294100.acf"),
            $$"""
            "AppState"
            {
                "appid" "294100"
                "name" "RimWorld"
                "StateFlags" "4"
                "installdir" "RimWorld"
                "buildid" "1"
                "InstalledDepots"
                {
            {{installed}}
                }
            }
            """);
        return SteamEnvironment.Discover(
            [RimWorldDiscovery.SteamAppId],
            new SteamDiscoveryOptions(Root: Path.Combine(_root, "steam"), Home: _root))!;
    }
}
