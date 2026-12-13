using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Steam;

namespace Re.Eco.Terraria.Tests;

public sealed class TerrariaModsTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-terraria-tests", Guid.NewGuid().ToString("n"));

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
    public async Task ListsWorkshopAndLocalModsWithEnabledState()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        Directory.CreateDirectory(layout.Mods);
        TmodFixture.Write(Path.Combine(layout.Mods, "LocalMod.tmod"), "LocalMod");
        var workshop = Path.Combine(
            _root, "steam", "steamapps", "workshop", "content", "1281930", "2562953970");
        Directory.CreateDirectory(Path.Combine(workshop, "2026.6"));
        TmodFixture.Write(
            Path.Combine(workshop, "2026.6", "BetterZoom.tmod"), "BetterZoom");
        await File.WriteAllTextAsync(
            layout.EnabledFile, JsonSerializer.Serialize(new[] { "BetterZoom" }));
        var mods = CreateMods(layout);

        var list = await mods.ListAsync(default);

        list.Should().ContainSingle(mod => mod.Name == "BetterZoom")
            .Which.Enabled.Should().BeTrue();
        list.Should().ContainSingle(mod => mod.Name == "BetterZoom")
            .Which.WorkshopId.Should().Be(2562953970);
        list.Should().Contain(mod => mod.Name == "LocalMod" && mod.Source == "local");
    }

    [Fact]
    public async Task ListsByTheArchiveIdentityNotTheFileName()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        Directory.CreateDirectory(layout.Mods);
        TmodFixture.Write(
            Path.Combine(layout.Mods, "renamed-file.tmod"),
            "BetterZoom",
            version: "5.3.0");

        var list = await CreateMods(layout).ListAsync(default);

        list.Should().ContainSingle().Which.Name.Should().Be("BetterZoom");
        list[0].Version.Should().Be("5.3.0");
    }

    [Fact]
    public async Task SelectsTheCompatibleWorkshopArchiveAndReportsTheSkippedBuild()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var environment = Environment();
        var content = environment.WorkshopContent(TerrariaSteam.TModLoaderAppId)!;
        TmodFixture.Write(
            Path.Combine(content, "1001", "2022.9", "CalamityMod.tmod"),
            "CalamityMod",
            version: "4.3.1",
            tModLoaderVersion: "2022.9.47.30");
        TmodFixture.Write(
            Path.Combine(content, "1001", "2026.6", "CalamityMod.tmod"),
            "CalamityMod",
            version: "5.3.0",
            tModLoaderVersion: "2026.6.3.4");
        var mods = new TerrariaMods(
            layout,
            environment,
            new SteamClient(environment, new WorkshopRunner(environment)),
            catalog: null,
            isGameRunning: () => false,
            installedTModLoaderVersion: () => "2026.6.3.4");

        var listing = await mods.ListWithIssuesAsync(default);

        listing.Mods.Should().ContainSingle().Which.Version.Should().Be("5.3.0");
        listing.Issues.Should().ContainSingle()
            .Which.Reason.Should().Contain("targets tModLoader 2022.9.47.30");
    }

    [Fact]
    public async Task AnIncompatibleWorkshopArchiveIsNeverEnabled()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var environment = Environment();
        var mods = new TerrariaMods(
            layout,
            environment,
            new SteamClient(environment, new WorkshopRunner(
                environment, tModLoaderVersion: "2022.9.47.30")),
            catalog: null,
            isGameRunning: () => false,
            installedTModLoaderVersion: () => "2026.6.3.4");

        var act = () => mods.InstallAsync(["1001"], false, null, default);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*did not provide settled content*");
        File.Exists(layout.EnabledFile).Should().BeFalse();
    }

    [Fact]
    public async Task InstallingResolvesDependenciesDownloadsAndEnablesThem()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var environment = Environment();
        var runner = new WorkshopRunner(environment);
        var steam = new SteamClient(environment, runner);
        var http = new HttpClient(new CatalogHandler());
        var catalog = new TerrariaModCatalog(http, Path.Combine(_root, "cache"));
        var mods = new TerrariaMods(
            layout, environment, steam, catalog, isGameRunning: () => false);

        var result = await mods.InstallAsync(["CalamityMod"], false, null, default);

        result.Requested.Should().ContainSingle(mod => mod.InternalName == "CalamityMod");
        result.Dependencies.Should().ContainSingle(mod => mod.InternalName == "CalamityModMusic");
        result.Enabled.Should().Contain(["CalamityMod", "CalamityModMusic"]);
        var enabled = JsonSerializer.Deserialize<string[]>(
            await File.ReadAllTextAsync(layout.EnabledFile))!;
        enabled.Should().Contain(["CalamityMod", "CalamityModMusic"]);
        Directory.Exists(Path.Combine(
                environment.WorkshopContent(TerrariaSteam.TModLoaderAppId)!,
                "1001"))
            .Should().BeTrue();
        Directory.Exists(Path.Combine(
                environment.WorkshopContent(TerrariaSteam.TModLoaderAppId)!,
                "1002"))
            .Should().BeTrue();
    }

    [Fact]
    public async Task InvalidInternalNamesAreSkippedWithATypedIssue()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        Directory.CreateDirectory(layout.Mods);
        TmodFixture.Write(Path.Combine(layout.Mods, "...tmod"), "..");
        TmodFixture.Write(Path.Combine(layout.Mods, "ValidMod.tmod"), "ValidMod");
        var mods = CreateMods(layout);

        var listing = await mods.ListWithIssuesAsync(default);

        listing.Mods.Should().ContainSingle()
            .Which.Name.Should().Be("ValidMod");
        listing.Issues.Should().ContainSingle()
            .Which.Reason.Should().Contain("traversal");
        (await mods.SetEnabledAsync("../escape", true, default)).Should().BeFalse();
    }

    [Fact]
    public async Task WriteEnabledDropsInvalidNames()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var mods = CreateMods(layout);

        await mods.WriteEnabledAsync(["ValidMod", "../escape", "bad/name"], default);

        var names = JsonSerializer.Deserialize<string[]>(
            await File.ReadAllTextAsync(layout.EnabledFile))!;
        names.Should().Equal("ValidMod");
    }

    [Fact]
    public async Task DuplicateInternalNamesFromTwoWorkshopItemsAreReported()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var environment = Environment();
        foreach (var id in new[] { "1001", "1002" })
        {
            var directory = Path.Combine(
                environment.WorkshopContent(TerrariaSteam.TModLoaderAppId)!, id, "2026.6");
            Directory.CreateDirectory(directory);
            TmodFixture.Write(Path.Combine(directory, "SameName.tmod"), "SameName");
        }
        var mods = new TerrariaMods(
            layout, environment, new SteamClient(environment, new WorkshopRunner(environment)),
            catalog: null, isGameRunning: () => false);

        var listing = await mods.ListWithIssuesAsync(default);

        listing.Mods.Should().ContainSingle().Which.Name.Should().Be("SameName");
        listing.Issues.Should().ContainSingle()
            .Which.Reason.Should().Contain("provided by Workshop items");
    }

    [Fact]
    public async Task UpdateRefreshesAnAlreadyDownloadedWorkshopItem()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var environment = Environment();
        var workshop = Path.Combine(
            environment.WorkshopContent(TerrariaSteam.TModLoaderAppId)!, "1001", "2026.6");
        Directory.CreateDirectory(workshop);
        TmodFixture.Write(Path.Combine(workshop, "CalamityMod.tmod"), "CalamityMod");
        Directory.CreateDirectory(layout.Mods);
        await File.WriteAllTextAsync(
            layout.EnabledFile, JsonSerializer.Serialize(new[] { "CalamityMod" }));
        var mods = new TerrariaMods(
            layout,
            environment,
            new SteamClient(environment, new WorkshopRunner(environment)),
            catalog: null,
            isGameRunning: () => false);

        var result = await mods.UpdateAsync(null, default);

        result.Steam.Started.Should().BeTrue();
        result.Steam.ExitCode.Should().Be(0);
        result.Requested.Should().ContainSingle(mod => mod.InternalName == "CalamityMod");
        result.Enabled.Should().Contain("CalamityMod");
    }

    [Fact]
    public async Task PartialDownloadIsNeverEnabled()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var environment = Environment();
        var runner = new PartialRunner(environment);
        var mods = new TerrariaMods(
            layout, environment, new SteamClient(environment, runner), catalog: null,
            isGameRunning: () => false,
            downloadTimeout: TimeSpan.FromMilliseconds(250));

        var act = () => mods.InstallAsync(["1001"], false, null, default);

        await act.Should().ThrowAsync<TimeoutException>();
        File.Exists(layout.EnabledFile).Should().BeFalse();
    }

    [Fact]
    public async Task CancelThenRetryRequeuesPartialContentAndNeverEnablesIt()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var environment = Environment();
        var partial = new PartialRunner(environment);
        var first = new TerrariaMods(
            layout,
            environment,
            new SteamClient(environment, partial),
            catalog: null,
            isGameRunning: () => false,
            downloadTimeout: TimeSpan.FromMilliseconds(250));
        var act = () => first.InstallAsync(["1001"], false, null, default);
        await act.Should().ThrowAsync<TimeoutException>();
        File.Exists(layout.EnabledFile).Should().BeFalse();

        var retry = new TerrariaMods(
            layout,
            environment,
            new SteamClient(environment, new WorkshopRunner(environment)),
            catalog: null,
            isGameRunning: () => false);
        var result = await retry.InstallAsync(["1001"], false, null, default);

        result.Enabled.Should().Contain("CalamityMod");
        Directory.Exists(Path.Combine(
                environment.WorkshopContent(TerrariaSteam.TModLoaderAppId)!, "1001"))
            .Should().BeTrue();
    }

    [Fact]
    public async Task DisablingAnUnknownModIsAVisibleFailure()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var mods = CreateMods(layout);

        (await mods.SetEnabledAsync("Missing", true, default)).Should().BeFalse();
    }

    private TerrariaMods CreateMods(TerrariaLayout layout)
    {
        var environment = Environment();
        return new TerrariaMods(
            layout, environment, new SteamClient(environment, new WorkshopRunner(environment)),
            catalog: null, isGameRunning: () => false);
    }

    private SteamEnvironment Environment()
    {
        var root = Path.Combine(_root, "steam");
        var steamApps = Path.Combine(root, "steamapps");
        Directory.CreateDirectory(Path.Combine(steamApps, "common", "tModLoader"));
        SteamTestRoot.WriteWrapper(root);
        Directory.CreateDirectory(Path.Combine(
            steamApps, "workshop", "content", "1281930", "2562953970", "2026.6"));
        File.WriteAllText(
            Path.Combine(steamApps, "appmanifest_1281930.acf"),
            """
            "AppState"
            {
                "name" "tModLoader"
                "StateFlags" "4"
                "installdir" "tModLoader"
                "buildid" "123"
            }
            """);
        return SteamEnvironment.Discover(
            [TerrariaSteam.TModLoaderAppId],
            new SteamDiscoveryOptions(Root: root, Home: _root))!;
    }

    private sealed class PartialRunner(SteamEnvironment environment) : ISteamCommandRunner
    {
        public Task<SteamCommandResult> RunAsync(SteamCommandSpec spec, CancellationToken ct)
        {
            var content = environment.WorkshopContent(TerrariaSteam.TModLoaderAppId)!;
            var directory = Path.Combine(content, "1001", "2026.6");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "CalamityMod.tmod"), "partial");
            return Task.FromResult(new SteamCommandResult(true, 0, string.Empty, string.Empty));
        }
    }

    private sealed class WorkshopRunner(
        SteamEnvironment environment,
        string tModLoaderVersion = "2026.6.3.4") : ISteamCommandRunner
    {
        public Task<SteamCommandResult> RunAsync(SteamCommandSpec spec, CancellationToken ct)
        {
            var content = environment.WorkshopContent(TerrariaSteam.TModLoaderAppId)!;
            for (var i = 0; i < spec.Arguments.Count - 2; i++)
            {
                if (spec.Arguments[i] != "+workshop_download_item")
                    continue;
                var id = spec.Arguments[i + 2];
                var name = id == "1001" ? "CalamityMod" : "CalamityModMusic";
                var directory = Path.Combine(content, id, "2026.6");
                Directory.CreateDirectory(directory);
                TmodFixture.Write(
                    Path.Combine(directory, "renamed-" + name + ".tmod"),
                    name,
                    version: "2.0",
                    tModLoaderVersion: tModLoaderVersion);
            }
            return Task.FromResult(new SteamCommandResult(true, 0, string.Empty, string.Empty));
        }
    }

    private sealed class CatalogHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var name = Uri.UnescapeDataString(request.RequestUri!.Segments[^1]);
            var body = name switch
            {
                "CalamityMod" => Json(new
                {
                    mod_id = "1001",
                    internal_name = "CalamityMod",
                    display_name = "Calamity Mod",
                    mod_references = "CalamityModMusic",
                    versions = new[]
                    {
                        new { mod_version = "2026.6.3.4", tmodloader_version = "2.0" },
                    },
                }),
                "CalamityModMusic" => Json(new
                {
                    mod_id = 1002,
                    internal_name = "CalamityModMusic",
                    display_name = "Calamity Mod Music",
                    mod_references = "",
                    versions = new[]
                    {
                        new { mod_version = "2026.6.3.4", tmodloader_version = "2.0" },
                    },
                }),
                _ => null,
            };
            if (body is null)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }

        private static string Json(object value) =>
            JsonSerializer.Serialize(value);
    }
}

public sealed class TerrariaModsRunningTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-terraria-running-tests", Guid.NewGuid().ToString("n"));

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
    public async Task EnablingAModWhileTModLoaderRunsIsRefused()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        Directory.CreateDirectory(layout.Mods);
        TmodFixture.Write(Path.Combine(layout.Mods, "LocalMod.tmod"), "LocalMod");
        var mods = new TerrariaMods(
            layout, environment: null, steam: null, catalog: null, isGameRunning: () => true);

        var act = () => mods.SetEnabledAsync("LocalMod", true, default);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Close it before changing enabled mods*");
    }

    [Fact]
    public async Task AnIdleGameDoesNotBlockTheWrite()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        Directory.CreateDirectory(layout.Mods);
        TmodFixture.Write(Path.Combine(layout.Mods, "LocalMod.tmod"), "LocalMod");
        var mods = new TerrariaMods(
            layout, environment: null, steam: null, catalog: null, isGameRunning: () => false);

        (await mods.SetEnabledAsync("LocalMod", true, default)).Should().BeTrue();
        (await File.ReadAllTextAsync(layout.EnabledFile)).Should().Contain("LocalMod");
    }
}
