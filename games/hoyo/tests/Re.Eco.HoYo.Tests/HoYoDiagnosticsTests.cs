using FluentAssertions;
using Re.Eco.HoYo;
using Re.Module.Testing;
using Re.Product;
using Re.Testing;

namespace Re.Eco.HoYo.Tests;

public sealed class HoYoDiagnosticsTests
{
    [Fact]
    public async Task DeclaresTheVerifiedLogAndRedactsAccountMaterial()
    {
        using var tree = new TempTree();
        var root = tree.Install(version: "9.1.0");
        var profile = Path.Combine(tree.Root, "profile");
        var logDirectory = Path.Combine(
            profile, "AppData", "LocalLow", "miHoYo", "Honkai Impact 3rd");
        Directory.CreateDirectory(logDirectory);
        File.WriteAllText(
            Path.Combine(logDirectory, "Player.log"),
            "startup\nUID: 123456789\nEXCEPTION_ACCESS_VIOLATION in nvoglv64.dll\n");

        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        await settings.SetGameDirectoryAsync(root);
        var platform = new TestHoYoPlatform { IsWindows = false, UserProfile = profile };
        var diagnostics = new HoYoDiagnostics(
            Game.Descriptor,
            new HoYoDiscovery(Game.Descriptor, platform, settings),
            platform);

        var sources = await diagnostics.ListSourcesAsync("install");

        sources.Should().ContainSingle(source => source.Id == "session-log")
            .Which.Path.Should().Be(Path.Combine(logDirectory, "Player.log"));
        sources.Should().Contain(source => source.Id == "config");

        var report = await diagnostics.DiagnoseAsync(new DiagnosticRequest("install"));

        report.GameId.Should().Be("eco:honkai");
        report.InstanceId.Should().Be("install");
        report.Sources.Should().Contain(source => source.Id == "session-log");
        var finding = report.Findings
            .Should().ContainSingle(item => item.Code == "hoyo.log.graphics-driver").Subject;
        finding.Severity.Should().Be(DiagnosticSeverities.Warning);
        finding.Evidence.Should().ContainSingle();
        finding.Evidence[0].Excerpt.Should().Contain("nvoglv64.dll");
    }

    [Fact]
    public async Task RedactsTheUidFromTheExcerpt()
    {
        using var tree = new TempTree();
        var root = tree.Install();
        var profile = Path.Combine(tree.Root, "profile");
        var logDirectory = Path.Combine(
            profile, "AppData", "LocalLow", "miHoYo", "Honkai Impact 3rd");
        Directory.CreateDirectory(logDirectory);
        File.WriteAllText(
            Path.Combine(logDirectory, "Player.log"),
            "UID: 987654321 out of memory\n");

        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        await settings.SetGameDirectoryAsync(root);
        var platform = new TestHoYoPlatform { IsWindows = false, UserProfile = profile };
        var diagnostics = new HoYoDiagnostics(
            Game.Descriptor,
            new HoYoDiscovery(Game.Descriptor, platform, settings),
            platform);

        var report = await diagnostics.DiagnoseAsync(new DiagnosticRequest("install"));

        var finding = report.Findings
            .Should().ContainSingle(item => item.Code == "hoyo.log.out-of-memory").Subject;
        finding.Evidence[0].Excerpt.Should().NotContain("987654321");
        finding.Evidence[0].Excerpt.Should().NotContain("123456789");
    }

    [Fact]
    public async Task AnUnknownInstanceIsANamedRefusal()
    {
        using var tree = new TempTree();
        var root = tree.Install();
        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        await settings.SetGameDirectoryAsync(root);
        var platform = new TestHoYoPlatform { IsWindows = false };
        var diagnostics = new HoYoDiagnostics(
            Game.Descriptor,
            new HoYoDiscovery(Game.Descriptor, platform, settings),
            platform);

        var exception = await Assert.ThrowsAsync<DiagnosticException>(
            () => diagnostics.ListSourcesAsync("default"));

        exception.Code.Should().Be(DiagnosticErrorCodes.NoInstance);
        exception.Message.Should().Contain("install");
    }
}
