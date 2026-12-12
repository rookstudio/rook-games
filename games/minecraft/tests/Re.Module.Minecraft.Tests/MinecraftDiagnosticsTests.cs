using FluentAssertions;
using Re.Module.Testing;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>Minecraft's diagnostic capability reads only its own logs and crash reports, returns
/// stable cause ids and bounded redacted evidence, and never launches or writes.</summary>
public sealed class MinecraftDiagnosticsTests
{
    [Fact]
    public async Task RecognizesActionableCausesAndRedactsCredentials()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Demo");
        var storage = fixture.StorageRoot("demo");
        var logs = Path.Combine(storage, "logs");
        Directory.CreateDirectory(logs);
        var latest = Path.Combine(logs, "latest.log");
        File.WriteAllLines(latest,
        [
            "[12:00:00] [main/ERROR]: java.lang.UnsupportedClassVersionError: "
                + "net/minecraft/client/main/Main has been compiled by a more recent version",
            "[12:00:01] [main/ERROR]: Missing or unsupported mandatory dependencies: "
                + "mod 'example' requires 'other'",
            "[12:00:02] [main/ERROR]: java.lang.OutOfMemoryError: Java heap space "
                + "accessToken=super-secret --accessToken jvm-secret "
                + "auth_uuid uuid-secret clientId client-secret "
                + "Authorization: Bearer header-secret",
        ]);
        var crashes = Path.Combine(storage, "crash-reports");
        Directory.CreateDirectory(crashes);
        File.WriteAllText(
            Path.Combine(crashes, "crash-demo.txt"),
            "Description: Test crash\n"
            + "Time: 2026-01-01 00:00:00\n"
            + "Minecraft Version: 1.20.1\n"
            + "java.lang.UnsupportedClassVersionError: broken\n");

        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == "eco:minecraft");
        var diagnostics = game.Should().BeAssignableTo<IDiagnostics>().Subject;
        var sources = await diagnostics.ListSourcesAsync(instanceId);
        sources.Select(source => source.Id).Should().BeEquivalentTo("log", "crash");
        sources.Should().OnlyContain(source => Path.IsPathFullyQualified(source.Path));

        var report = await diagnostics.DiagnoseAsync(
            new DiagnosticRequest(instanceId, TailLines: 100));

        report.GameId.Should().Be("eco:minecraft");
        report.InstanceId.Should().Be(instanceId);
        report.Sources.Should().HaveCount(2);
        report.Findings.Select(finding => finding.Code).Should().Contain(
            "minecraft.java.incompatible",
            "minecraft.mod.missing",
            "minecraft.memory.out-of-memory");
        var memory = report.Findings.Single(finding =>
            finding.Code == "minecraft.memory.out-of-memory");
        memory.Evidence.Should().ContainSingle();
        memory.Evidence[0].Excerpt.Should().NotContain("super-secret")
            .And.NotContain("jvm-secret")
            .And.NotContain("uuid-secret")
            .And.NotContain("client-secret")
            .And.NotContain("header-secret")
            .And.Contain("accessToken=[redacted]")
            .And.Contain("--accessToken [redacted]")
            .And.Contain("Authorization=[redacted]");
        memory.Next.Should().Contain(instanceId);

        var crashOnly = await diagnostics.DiagnoseAsync(
            new DiagnosticRequest(instanceId, SourceId: "crash", TailLines: 20));
        crashOnly.Findings.Should().ContainSingle(finding =>
            finding.Code == "minecraft.java.incompatible");
        crashOnly.Findings[0].Evidence.Should().OnlyContain(evidence =>
            evidence.SourceId == "crash");

        var missing = await diagnostics.Invoking(game => game.ListSourcesAsync("missing"))
            .Should().ThrowAsync<DiagnosticException>();
        missing.Which.Code.Should().Be(DiagnosticErrorCodes.NoInstance);
        File.ReadAllLines(latest).Should().HaveCount(3);
        fixture.Http.Requests.Should().BeEmpty();
    }
}
