using FluentAssertions;
using Re.Eco.RimWorld;
using Re.Product;

namespace Re.Module.RimWorld.Tests;

/// <summary>The diagnostic adapter declares only log files that exist, reads a bounded tail and
/// recognizes the failure text RimWorld actually writes. Each finding carries stable evidence and
/// never leaks a user path.</summary>
public sealed class RimWorldDiagnosticsTests
{
    [Fact]
    public async Task DeclaresTheExistingPlayerLogAndReportsVerifiedCauses()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("NightVision", "author.nightvision");
        var log = Path.Combine(fixture.GameConfig, "Player.log");
        File.WriteAllText(log, string.Join('\n',
        [
            "RimWorld 1.6.4633 rev1261",
            "Exception loading file at C:\\Users\\Alice\\AppData\\LocalLow\\Ludeon Studios\\"
                + "RimWorld by Ludeon Studios\\Mods\\NightVision\\LoadFolders.xml. Loading "
                + "defaults instead. Exception was: System.Xml.XmlException: bad token",
            "Tried loading mod with the same packageId multiple times: author.dup. Ignoring "
                + "the duplicates.",
            "Mod Needs Dep dependency (missing.dep) needs to have <downloadUrl> and/or "
                + "<steamWorkshopUrl> specified.",
            "Mod Old Mod is missing supported versions list in About.xml!",
            "OutOfMemoryException: Out of memory",
            "InitializeEngineGraphics failed",
        ]));
        var diagnostics = new RimWorldDiagnostics(Workspace(fixture));

        var sources = await diagnostics.ListSourcesAsync(ContentInstanceIds.Single);
        sources.Should().ContainSingle(source =>
            source.Id == "log"
            && source.Kind == DiagnosticSourceKinds.SessionLog
            && source.Path == Path.GetFullPath(log));

        var report = await diagnostics.DiagnoseAsync(
            new DiagnosticRequest(ContentInstanceIds.Single));

        report.GameId.Should().Be(RimWorldGameStatus.EcosystemId);
        var codes = report.Findings.Select(finding => finding.Code).ToArray();
        foreach (var expected in new[]
        {
            "rimworld.xml.load-failure",
            "rimworld.mod.duplicate-package-id",
            "rimworld.mod.missing-dependency",
            "rimworld.mod.unsupported-version",
            "rimworld.memory.out-of-memory",
            "rimworld.gpu.initialize-failed",
        })
        {
            codes.Should().Contain(expected);
        }
        report.Findings.Should().OnlyContain(finding => finding.Evidence.Count <= 3);
        var evidence = string.Join(
            " ",
            report.Findings.SelectMany(finding => finding.Evidence).Select(item => item.Excerpt));
        evidence.Should().NotContain("Alice");
        report.Findings.Single(finding =>
                finding.Code == "rimworld.mod.missing-dependency")
            .Detail.Should().Contain("missing.dep");
    }

    [Fact]
    public async Task NamesTheModBehindAWindowExceptionFromItsContextAndStack()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("NV", "author.nightvision");
        File.WriteAllText(
            Path.Combine(fixture.GameConfig, "Player.log"),
            string.Join('\n',
            [
                "Exception filling window for NightVision.NVStatWorker_LightMultiplier: "
                    + "System.NullReferenceException: Object reference not set to an instance "
                    + "of an object",
                "  at NightVision.NVStatWorker_LightMultiplier.IsDisabledFor (Verse.Thing thing) "
                    + "[0x0001c]",
            ]));
        var diagnostics = new RimWorldDiagnostics(Workspace(fixture));

        var report = await diagnostics.DiagnoseAsync(
            new DiagnosticRequest(ContentInstanceIds.Single));

        var finding = report.Findings.Should().ContainSingle(item =>
            item.Code == "rimworld.mod.load-exception").Subject;
        finding.Severity.Should().Be(DiagnosticSeverities.Error);
        finding.Title.Should().Contain("NightVision");
        finding.Detail.Should().Contain("NightVision");
        finding.Evidence.Should().Contain(item =>
            item.Line == 1 && item.Excerpt.Contains("NullReferenceException"));
    }

    [Fact]
    public async Task ANonPlayerLogIsDeclaredAsThePreviousSession()
    {
        using var fixture = new RimWorldFixture();
        var previous = Path.Combine(fixture.GameConfig, "Player-prev.log");
        File.WriteAllText(previous, "RimWorld 1.6.4633 rev1261\n");

        var sources = await new RimWorldDiagnostics(Workspace(fixture))
            .ListSourcesAsync(ContentInstanceIds.Single);

        sources.Should().ContainSingle(source =>
            source.Id == "previous-log"
            && source.Kind == DiagnosticSourceKinds.GameLog
            && source.Path == Path.GetFullPath(previous));
    }

    [Fact]
    public async Task NoLogFileMeansNoSourcesAndNoFindings()
    {
        using var fixture = new RimWorldFixture();
        var diagnostics = new RimWorldDiagnostics(Workspace(fixture));

        var sources = await diagnostics.ListSourcesAsync(ContentInstanceIds.Single);
        var report = await diagnostics.DiagnoseAsync(
            new DiagnosticRequest(ContentInstanceIds.Single));

        sources.Should().BeEmpty();
        report.Findings.Should().BeEmpty();
        report.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task AnUnknownInstanceIsRejectedWithTheStableCode()
    {
        using var fixture = new RimWorldFixture();
        var diagnostics = new RimWorldDiagnostics(Workspace(fixture));

        var refusal = await Assert.ThrowsAsync<DiagnosticException>(
            () => diagnostics.ListSourcesAsync("other"));

        refusal.Code.Should().Be(DiagnosticErrorCodes.NoInstance);
    }

    private static RimWorldWorkspace Workspace(RimWorldFixture fixture) => new(
        fixture.Paths.Data,
        environmentGameDir: fixture.Game,
        environmentConfigDir: fixture.GameConfig,
        isGameRunning: () => false,
        platform: RimWorldPlatform.Linux,
        home: Path.Combine(fixture.Root, "home"));
}
