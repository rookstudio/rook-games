using FluentAssertions;
using Re.Product;

namespace Re.Module.Terraria.Tests;

/// <summary>The game contribution also carries the save, capture and diagnostic capabilities the
/// platform discovers through the same registration. These tests read a temp Steam tree and never
/// touch the real user's save or log directories.</summary>
public sealed class TerrariaCapabilityTests
{
    [Fact]
    public async Task TheSaveSetNamesWorldsPlayersAndConfigForTheInstall()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();
        var saves = (ISaveGame)fixture.Host.Games.Single();

        var set = await saves.GetAsync(ContentInstanceIds.Single);

        set.Should().NotBeNull();
        set!.GameId.Should().Be(TerrariaGameStatus.EcosystemId);
        set.InstanceId.Should().Be("install");
        set.Roots.Select(root => root.Id).Should().Equal("worlds", "players", "config");
        set.Roots.Single(root => root.Id == "worlds").Path.Should()
            .Be(Path.GetFullPath(fixture.Layout.Worlds));
        set.Roots.Single(root => root.Id == "players").Path.Should()
            .Be(Path.GetFullPath(fixture.Layout.Players));
        set.Roots.Single(root => root.Id == "config").Path.Should()
            .Be(Path.GetFullPath(fixture.Layout.TModLoaderRoot));
        set.Excluded.Should().Contain(exclusion =>
            exclusion.RootId == "config" && exclusion.RelativePath == "Mods");
        set.Excluded.Should().Contain(exclusion =>
            exclusion.RootId == "config" && exclusion.RelativePath == "Worlds");

        (await saves.GetAsync("other")).Should().BeNull();
        (await saves.ListAsync()).Should().ContainSingle()
            .Which.InstanceId.Should().Be("install");
    }

    [Fact]
    public async Task TheCaptureRootIsCameraModeCapturesInsideTheTModLoaderSave()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();
        var captures = (ICaptureSource)fixture.Host.Games.Single();

        var roots = await captures.ListRootsAsync(new CaptureSourceRequest());

        var root = roots.Should().ContainSingle().Subject;
        root.Id.Should().Be("captures");
        root.InstanceId.Should().Be("install");
        root.Path.Should().Be(
            Path.GetFullPath(Path.Combine(fixture.Layout.TModLoaderRoot, "Captures")));
        root.Extensions.Should().Equal(".png");
        root.Recursive.Should().BeTrue("an unpacked snapshot is a folder of PNG chunks");

        var filtered = await captures.ListRootsAsync(
            new CaptureSourceRequest(ContentInstanceIds.Single));
        filtered.Should().ContainSingle().Which.InstanceId.Should().Be(ContentInstanceIds.Single);

        var unknown = await FluentActions.Awaiting(() => captures.ListRootsAsync(
                new CaptureSourceRequest("other")))
            .Should().ThrowAsync<CaptureException>();
        unknown.Which.Code.Should().Be(CaptureErrorCodes.NoSource);
    }

    [Fact]
    public async Task DiagnosticsDeclaresTheFourLogsAndReportsStableFindings()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();
        fixture.WriteLog(
            "client.log",
            """
            [10:00:00.000] [1/Info] [tML]: Starting tModLoader client 1.4.4.9+2026.1.3.3
            Missing mod: CalamityModMusic required by CalamityMod -pass hunter2 76561198000000000
            Hash mismatch, data blob has been modified or corrupted
            Terraria.ModLoader.Exceptions.JITException: In ExampleMod.ExampleClass..ctor
            """);
        fixture.WriteLog("server.log", "Starting tModLoader server\n");
        fixture.WriteLog("Natives.log", "Fatal Error\n");
        fixture.WriteLog(
            "Launch.log",
            "Download of portable dotnet runtime seems to have failed,\n"
                + "Proceeding will probably fall back to system wide installed runtime\n");
        var diagnostics = (IDiagnostics)fixture.Host.Games.Single();

        var sources = await diagnostics.ListSourcesAsync(ContentInstanceIds.Single);
        sources.Select(source => source.Id).Should().Equal(
            "client-log", "server-log", "natives-log", "launch-log");
        sources.Should().OnlyContain(source => Path.IsPathRooted(source.Path));

        var report = await diagnostics.DiagnoseAsync(
            new DiagnosticRequest(ContentInstanceIds.Single, TailLines: 200));

        report.Findings.Select(finding => finding.Code).Should().Contain(
        [
            "terraria.jit-exception",
            "terraria.missing-dependency",
            "terraria.hash-mismatch",
            "terraria.dotnet-bootstrap",
        ]);
        report.Sources.Should().HaveCount(4);
        report.Findings.Should().OnlyContain(finding =>
            finding.Evidence.Count >= 1 && finding.Evidence.Count <= 3);
        var dependency = report.Findings.Single(finding =>
            finding.Code == "terraria.missing-dependency");
        dependency.Evidence.Single().Excerpt.Should().Contain("CalamityModMusic");
        dependency.Evidence.Single().Excerpt.Should().NotContain("hunter2");
        dependency.Evidence.Single().Excerpt.Should().NotContain("76561198000000000");
        dependency.Next.Should().Be("rl terraria mods list");
    }

    [Fact]
    public async Task ASelectedSourceAndTheTailBoundAreHonored()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();
        fixture.WriteLog(
            "client.log",
            "Missing mod: OldDependency required by OldMod\n"
                + string.Join('\n', Enumerable.Repeat("ordinary line", 20)));
        var diagnostics = (IDiagnostics)fixture.Host.Games.Single();

        var bounded = await diagnostics.DiagnoseAsync(
            new DiagnosticRequest(ContentInstanceIds.Single, "client-log", TailLines: 3));
        var full = await diagnostics.DiagnoseAsync(
            new DiagnosticRequest(ContentInstanceIds.Single, "client-log", TailLines: 200));

        bounded.Findings.Should().BeEmpty("the finding is outside the requested tail");
        full.Findings.Should().ContainSingle()
            .Which.Code.Should().Be("terraria.missing-dependency");

        var unknownSource = await FluentActions.Awaiting(() => diagnostics.DiagnoseAsync(
                new DiagnosticRequest(ContentInstanceIds.Single, "other-log")))
            .Should().ThrowAsync<DiagnosticException>();
        unknownSource.Which.Code.Should().Be(DiagnosticErrorCodes.NoSource);
    }

    [Fact]
    public async Task AnUnknownInstanceIsRefusedAndMissingLogsAreAReportedGap()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();
        var diagnostics = (IDiagnostics)fixture.Host.Games.Single();

        var unknown = await FluentActions.Awaiting(() =>
                diagnostics.ListSourcesAsync("other"))
            .Should().ThrowAsync<DiagnosticException>();
        unknown.Which.Code.Should().Be(DiagnosticErrorCodes.NoInstance);

        var report = await diagnostics.DiagnoseAsync(
            new DiagnosticRequest(ContentInstanceIds.Single));
        report.Findings.Should().BeEmpty();
        report.Sources.Should().BeEmpty();
        report.Warnings.Should().ContainSingle()
            .Which.Should().Contain("No client.log, server.log, Natives.log or Launch.log");
    }
}
