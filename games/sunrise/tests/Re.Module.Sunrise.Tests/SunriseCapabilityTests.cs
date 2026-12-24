using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Re.Eco.Sunrise;
using Re.Product;

namespace Re.Module.Sunrise.Tests;

/// <summary>The module publishes content, saves, diagnostics and captures from the same game
/// contribution a surface already reads. These tests drive the shipping adapters over a temporary
/// instance tree: no network, no game process and no real user folder.</summary>
public sealed class SunriseCapabilityTests
{
    [Fact]
    public async Task LocalContentReadsTheManifestAndWritesTheSwitch()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        var home = await DefaultHomeAsync(fixture);
        Directory.CreateDirectory(Path.Combine(home, "sunrise-mods"));
        WriteMod(
            Path.Combine(home, "sunrise-mods", "zoom.smod"),
            """
            id = "zoom"
            name = "Zoom"
            version = "1.2.0"
            default_enabled = false

            [dependencies]
            base = "^1"
            """);

        var game = fixture.Host.Games.Single();
        var content = game.Should().BeAssignableTo<IContentGame>().Subject;

        var profile = (await content.ListProfilesAsync()).Should().ContainSingle().Subject;
        profile.GameId.Should().Be("eco:sunrise");
        profile.InstanceId.Should().Be("sunrise");
        var entry = profile.Entries.Should().ContainSingle().Subject;
        entry.Id.Should().Be("zoom");
        entry.Version.Should().Be("1.2.0");
        entry.Enabled.Should().BeFalse("a new mod defaults to the manifest's choice");
        entry.Dependencies.Should().Equal("base");
        entry.Facts["file"].Should().Be("zoom.smod");

        var edit = game.Should().BeAssignableTo<IContentEdit>().Subject;
        edit.Edits.Enabled.Should().BeTrue();
        edit.Edits.Order.Should().BeFalse();
        edit.Edits.Sort.Should().BeFalse("Sunrise registers no content sort provider");

        var conflictKinds = game.Should().BeAssignableTo<IContentConflictKindSource>().Subject;
        conflictKinds.ConflictKindMap.Map("unsupported").Should().Be(ContentSortConflictKinds.Other);

        var updated = await edit.SetEnabledAsync(
            new ContentToggleRequest("sunrise", ["zoom"], Enabled: true, Confirmed: true));

        updated.Entries.Should().ContainSingle().Which.Enabled.Should().BeTrue();
        (await File.ReadAllTextAsync(Path.Combine(home, "sunrise-mods.txt")))
            .Should().Contain("mod.zoom:true");

        await edit.Invoking(adapter => adapter.SetEnabledAsync(
                new ContentToggleRequest("sunrise", ["zoom"], Enabled: false, Confirmed: true)))
            .Should().NotThrowAsync();

        await edit.Invoking(adapter => adapter.ReorderAsync(
                new ContentOrderRequest("sunrise", ["zoom"], Confirmed: true)))
            .Should().ThrowAsync<ContentCapabilityException>()
            .Where(exception => exception.Code == ContentErrorCodes.EditUnsupported);

        (await content.SearchAsync(new ContentQuery("sunrise", "zoom"))).Should().BeEmpty(
            "the registry catalog is not wired without its signed index");
    }

    [Fact]
    public async Task SavesAndCapturesDescribeTheInstanceRoots()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        var home = await DefaultHomeAsync(fixture);
        Directory.CreateDirectory(Path.Combine(home, "saves", "world"));
        File.WriteAllText(Path.Combine(home, "saves", "world", "level.dat"), "level");
        Directory.CreateDirectory(Path.Combine(home, "screenshots", "debug"));
        File.WriteAllText(Path.Combine(home, "screenshots", "one.png"), "png");
        File.WriteAllText(Path.Combine(home, "screenshots", "debug", "two.png"), "png");

        var game = fixture.Host.Games.Single();
        var saves = game.Should().BeAssignableTo<ISaveGame>().Subject;
        var set = (await saves.ListAsync()).Should().ContainSingle().Subject;
        set.InstanceId.Should().Be("sunrise");
        set.Roots.Should().ContainSingle().Which.Id.Should().Be("saves");
        set.Roots[0].Path.Should().Be(Path.GetFullPath(Path.Combine(home, "saves")));
        (await saves.GetAsync("missing")).Should().BeNull();

        var captures = game.Should().BeAssignableTo<ICaptureSource>().Subject;
        var roots = await captures.ListRootsAsync(new CaptureSourceRequest("sunrise"));
        roots.Should().HaveCount(2);
        roots.Should().Contain(root =>
            root.Id == "screenshots" && !root.Recursive
            && root.Extensions.SequenceEqual(new[] { ".png" }));
        roots.Should().Contain(root =>
            root.Id == "screenshots/debug" && root.Recursive
            && root.Path == Path.GetFullPath(Path.Combine(home, "screenshots", "debug")));

        await captures.Invoking(source => source.ListRootsAsync(new CaptureSourceRequest("nope")))
            .Should().ThrowAsync<CaptureException>()
            .Where(exception => exception.Code == CaptureErrorCodes.NoSource);
    }

    [Fact]
    public async Task DiagnosticsRecognizeStableFailuresAndRedactSecrets()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        var home = await DefaultHomeAsync(fixture);
        Directory.CreateDirectory(Path.Combine(home, "logs"));
        Directory.CreateDirectory(Path.Combine(home, "crash-reports"));
        await File.WriteAllTextAsync(
            Path.Combine(home, "logs", "latest.log"),
            """
            [12:00:00] [Render thread/ERROR]: Sunrise: Sunrise's prepared game files are missing: no sunrise-resources.json in /tmp/x accessToken=supersecret
            [12:00:01] [Render thread/ERROR]: Java 25 is needed (javac, e.g. Eclipse Temurin 25). Install it, or set JAVA_HOME to it, and try again.
            [12:00:02] [Render thread/ERROR]: ruby requires missing mod sapphire
            [12:00:03] [Render thread/ERROR]: in native mod ruby, hook on_tick
            [12:00:04] [Render thread/ERROR]: Invalid session; the session service rejected the join
            """);
        await File.WriteAllTextAsync(
            Path.Combine(home, "crash-reports", "crash-2026-12-13_12.00.00-client.txt"),
            """
            ---- Minecraft Crash Report ----
            // Something went wrong.

            Time: 2026-12-13 12:00:00
            Description: Ticking entity

            panicked at src/main.rs:1:1
            	at tick (src/main.rs:1:1)

            -- Head --
            Thread: Render thread
            """);

        var game = fixture.Host.Games.Single();
        var diagnostics = game.Should().BeAssignableTo<IDiagnostics>().Subject;
        var sources = await diagnostics.ListSourcesAsync("sunrise");
        sources.Select(source => source.Id).Should().Equal("latest-log", "crash-report");
        sources[1].Kind.Should().Be(DiagnosticSourceKinds.CrashReport);

        var report = await diagnostics.DiagnoseAsync(new DiagnosticRequest("sunrise", TailLines: 200));

        report.Findings.Select(finding => finding.Code).Should().Contain(
            [
                "sunrise.crash.report",
                "sunrise.resources",
                "sunrise.java",
                "sunrise.mod",
                "sunrise.native-mod",
                "sunrise.session",
            ]);
        var resources = report.Findings.Single(finding => finding.Code == "sunrise.resources");
        resources.Evidence.Should().NotBeEmpty();
        resources.Evidence[0].Excerpt.Should().Contain("accessToken=[redacted]");
        resources.Evidence[0].Excerpt.Should().NotContain("supersecret");

        await diagnostics.Invoking(adapter => adapter.DiagnoseAsync(
                new DiagnosticRequest("sunrise", "nope")))
            .Should().ThrowAsync<DiagnosticException>()
            .Where(exception => exception.Code == DiagnosticErrorCodes.NoSource);
    }

    [Fact]
    public async Task PlaytimeFromTheLedgerReachesThePayloadAndTargets()
    {
        var lastPlayed = DateTimeOffset.FromUnixTimeSeconds(1_760_000_000);
        await using var fixture = await SunriseModuleFixture.StartAsync(
            new StaticPlayStats("sunrise", lastPlayed));
        await fixture.Ok("sunrise", "status");

        var run = await fixture.Ok("--json", "sunrise", "instances");
        var instance = SunriseModuleFixture.Payload(run.StandardOutput)
            .GetProperty("instances")[0];
        instance.GetProperty("playedSeconds").GetInt64().Should().Be(3725);
        instance.GetProperty("lastPlayedMilliseconds").GetInt64()
            .Should().Be(lastPlayed.ToUnixTimeMilliseconds());

        var status = await fixture.Ok("--json", "sunrise", "status");
        SunriseModuleFixture.Payload(status.StandardOutput)
            .GetProperty("instances")[0]
            .GetProperty("playedSeconds").GetInt64().Should().Be(3725);

        var shown = await fixture.Ok("--json", "sunrise", "show", "sunrise");
        SunriseModuleFixture.Payload(shown.StandardOutput)
            .GetProperty("playedSeconds").GetInt64().Should().Be(3725);
        SunriseModuleFixture.Payload(shown.StandardOutput)
            .GetProperty("lastPlayedMilliseconds").GetInt64()
            .Should().Be(lastPlayed.ToUnixTimeMilliseconds());

        var target = (await fixture.Host.Games.Single().InspectAsync())
            .Targets.Should().ContainSingle().Subject;
        target.Facts.Should().NotContainKey("playedSeconds");
        target.Facts.Should().NotContainKey("lastPlayed");
        target.Facts["launch.kind"].Should().Be(SunrisePlugin.Kind);
        target.Facts.Should().NotContainKey("launch.subject");
        target.Activity.Should().NotBeNull();
        target.Activity!.PlayedSeconds.Should().Be(3725);
        target.Activity.LastPlayedAt.Should().Be(lastPlayed);
        target.Activity.Running.Should().BeFalse();
        target.HasCapability(GameTargetCapabilities.Saves).Should().BeTrue();
        target.HasCapability(GameTargetCapabilities.Content).Should().BeTrue();
    }

    private static async Task<string> DefaultHomeAsync(SunriseModuleFixture fixture)
    {
        var status = await fixture.Ok("--json", "sunrise", "status");
        var home = SunriseModuleFixture.Payload(status.StandardOutput)
            .GetProperty("instances")[0]
            .GetProperty("home")
            .GetString()!;
        Directory.CreateDirectory(home);
        return home;
    }

    private static void WriteMod(string path, string manifest)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("sunrise-mod.toml", CompressionLevel.NoCompression);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(manifest);
    }

    private sealed class StaticPlayStats(string instanceId, DateTimeOffset lastPlayed)
        : IPlayStats
    {
        private readonly GameStats _stats = new(
            "eco:sunrise",
            "Sunrise",
            3725,
            3,
            lastPlayed.AddHours(-2),
            lastPlayed,
            300,
            1200,
            [new PlayInstanceStats(instanceId, "Sunrise", 3725, 3, lastPlayed)]);

        public Task<PlaySession?> CurrentAsync(string? gameId = null, CancellationToken ct = default) =>
            Task.FromResult<PlaySession?>(null);

        public Task<IReadOnlyList<PlaySession>> RunningAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PlaySession>>([]);

        public Task<PlaySession?> RunningForAsync(
            string gameId, string? instanceId = null, CancellationToken ct = default) =>
            Task.FromResult<PlaySession?>(null);

        public Task<PlaySession?> GetSessionAsync(
            string sessionId, CancellationToken ct = default) =>
            Task.FromResult<PlaySession?>(null);

        public Task<PlaySessionList> SessionsAsync(
            PlaySessionQuery query, CancellationToken ct = default) =>
            Task.FromResult(new PlaySessionList([]));

        public Task<GameStats?> GetGameAsync(string gameId, CancellationToken ct = default) =>
            Task.FromResult(string.Equals(gameId, _stats.GameId, StringComparison.Ordinal)
                ? _stats
                : null);

        public Task<IReadOnlyList<GameStats>> ListGamesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GameStats>>([_stats]);

        public Task<PlayStatsSummary> SummaryAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> ReconcileAsync(CancellationToken ct = default) => Task.FromResult(0);

        public Task ClearAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
