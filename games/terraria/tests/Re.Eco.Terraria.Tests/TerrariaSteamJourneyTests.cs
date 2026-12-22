using FluentAssertions;
using Re.Steam;

namespace Re.Eco.Terraria.Tests;

/// <summary>A fake Steam client at the process seam: install, launch and Workshop download are
/// requested in the real order, and the resulting tModLoader state is observable without launching
/// the user's game or Steam.</summary>
public sealed class TerrariaSteamJourneyTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-terraria-journey", Guid.NewGuid().ToString("n"));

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
    public async Task InstallLaunchAndWorkshopDownloadUseTheSteamBoundary()
    {
        var root = Path.Combine(_root, "steam");
        SteamTestRoot.WriteWrapper(root);
        WriteApp(root, 105600, "Terraria");
        WriteApp(root, 1281930, "tModLoader");
        Directory.CreateDirectory(Path.Combine(
            root, "steamapps", "workshop", "content", "1281930"));
        var environment = SteamEnvironment.Discover(
            [105600, 1281930],
            new SteamDiscoveryOptions(Root: root, Home: _root))!;
        var handoff = new FakeExternalHandoff();
        handoff.OnRequest = request =>
        {
            if (request.Arguments is not { } arguments)
                return;
            var content = environment.WorkshopContent(TerrariaSteam.TModLoaderAppId);
            if (content is null)
                return;
            for (var index = 0; index < arguments.Count - 2; index++)
            {
                if (arguments[index] != "+workshop_download_item")
                    continue;
                var id = arguments[index + 2];
                var directory = Path.Combine(content, id, "2026.6");
                Directory.CreateDirectory(directory);
                TmodFixture.Write(
                    Path.Combine(directory, "renamed-CalamityMod.tmod"), "CalamityMod");
            }
        };
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var mods = new TerrariaMods(
            layout, environment, handoff, catalog: null, isGameRunning: () => false);
        var game = new TerrariaGame(layout, environment, handoff, mods);

        (await game.InstallAsync(TerrariaEdition.TModLoader, true, default))
            .Accepted.Should().BeTrue();
        (await game.LaunchAsync(TerrariaEdition.TModLoader, true, null, default))
            .Accepted.Should().BeTrue();
        var result = await mods.InstallAsync(["1001"], false, null, default);

        result.Steam.AwaitingSteam.Should().BeTrue();
        result.Enabled.Should().Contain("CalamityMod");
        handoff.Requests.Should().Contain(request =>
            request.Arguments != null
            && request.Arguments.Contains("+workshop_download_item"));
        File.ReadAllText(layout.EnabledFile).Should().Contain("CalamityMod");
    }

    private static void WriteApp(string root, uint id, string name)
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
                "buildid" "1"
            }
            """);
    }
}
