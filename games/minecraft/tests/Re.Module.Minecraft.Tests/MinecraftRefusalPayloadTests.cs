using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Module.Minecraft;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>Guided play and instance launch refusals carry typed next fields and never leave
/// continuation commands in diagnostic prose.</summary>
public sealed class MinecraftRefusalPayloadTests
{
    [Fact]
    public async Task GuidedPlayWithoutAccountCarriesTypedNextAndCommandFreeDiagnostic()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var run = await fixture.Fails(
            "--json", "minecraft", "play", "Main", "--game-version", "1.20.1");

        var error = MinecraftModuleFixture.Error(run.StandardOutput);
        error.GetProperty("code").GetString().Should().Be("minecraft.license-required");
        error.GetProperty("message").GetString().Should().Contain("No online Minecraft account")
            .And.NotContain("rl ").And.NotContain("Run");
        var payload = MinecraftModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("next").GetString().Should()
            .Be("rl account login-capability minecraft:client-download");
        payload.GetProperty("accountId").GetString().Should().BeEmpty();
        payload.GetProperty("instanceId").GetString().Should().BeEmpty();
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task GuidedPlayExplicitMissingAccountCarriesTypedNext()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var run = await fixture.Fails(
            "--json", "minecraft", "play", "Main", "--game-version", "1.20.1",
            "--account", "Missing");

        var error = MinecraftModuleFixture.Error(run.StandardOutput);
        error.GetProperty("code").GetString().Should().Be("minecraft.account-not-found");
        error.GetProperty("message").GetString().Should().Contain("Account 'Missing' does not exist.")
            .And.NotContain("rl ").And.NotContain("Run");
        MinecraftModuleFixture.Payload(run.StandardOutput).GetProperty("next").GetString()
            .Should().Be("rl account login-capability minecraft:client-download");
    }

    [Fact]
    public async Task GuidedPlayMissingVersionCarriesTypedNextAndCommandFreeDiagnostic()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.SelectOfficialAccountAsync("Alex");

        var run = await fixture.Fails("--json", "minecraft", "play", "Main", "--yes");

        var error = MinecraftModuleFixture.Error(run.StandardOutput);
        error.GetProperty("code").GetString().Should()
            .Be("minecraft.version-catalog-unavailable");
        error.GetProperty("message").GetString().Should().Contain("version catalog")
            .And.NotContain("rl ").And.NotContain("Run");
        var payload = MinecraftModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("next").GetString().Should()
            .Be("rl minecraft play Main --game-version VERSION --yes");
        payload.GetProperty("instanceId").GetString().Should().BeEmpty();
    }

    [Fact]
    public async Task GuidedPlayUnconsentedSourcesCarriesTypedNext()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var run = await fixture.Fails(
            "--json", "minecraft", "play", "Main", "--game-version", "1.20.1", "--demo");

        var error = MinecraftModuleFixture.Error(run.StandardOutput);
        error.GetProperty("code").GetString().Should().Be("minecraft.sources");
        error.GetProperty("message").GetString().Should().Contain("Downloads need consent")
            .And.NotContain("rl ").And.NotContain("Run");
        var payload = MinecraftModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("instanceId").GetString().Should().Be("main");
        payload.GetProperty("next").GetString().Should()
            .Be("rl minecraft play main --demo --allow-sources all --allow-launch");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task GuidedPlayLicenseRefusalCarriesTypedNext()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        await fixture.Offline.EnsureAsync("Steve", null, "minecraft");

        var run = await fixture.Fails(
            "--json", "minecraft", "play", "Demo", "--allow-sources", "all",
            "--allow-launch");

        var error = MinecraftModuleFixture.Error(run.StandardOutput);
        error.GetProperty("code").GetString().Should().Be("minecraft.license-required");
        error.GetProperty("message").GetString().Should().Contain("Minecraft game files")
            .And.NotContain("rl ").And.NotContain("Run");
        var payload = MinecraftModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("instanceId").GetString().Should().Be("demo");
        payload.GetProperty("next").GetString().Should()
            .Be("rl account login-capability minecraft:client-download");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task GuidedPlayBlockedLaunchCarriesTypedNextAndCommandFreeDiagnostic()
    {
        var gate = new ScriptedLaunchGate(new LaunchGateDecision(
            false,
            "The Minecraft client needs an update.",
            "rl content status --instance default")
        {
            Warnings = ["A prior deployment was recovered."],
        });
        await using var fixture = await MinecraftModuleFixture.StartAsync(launchGate: gate);
        var instanceId = await fixture.CreateInstanceAsync("Demo");
        await SealInstanceAsync(fixture, instanceId);
        await fixture.SelectOfficialAccountAsync("Alex");

        var run = await fixture.Fails(
            "--json", "minecraft", "play", "Demo", "--allow-launch",
            "--allow-sources", "all");

        var error = MinecraftModuleFixture.Error(run.StandardOutput);
        error.GetProperty("code").GetString().Should().Be("eco:minecraft.update-required");
        error.GetProperty("message").GetString().Should().Contain("needs an update")
            .And.NotContain("rl ").And.NotContain("Run");
        var payload = MinecraftModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("next").GetString().Should()
            .Be("rl content status --instance default");
        payload.GetProperty("launch").GetString().Should().Be("failed");
        payload.GetProperty("instanceId").GetString().Should().Be("demo");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task InstanceLaunchBlockedGateCarriesTypedRefusalPayload()
    {
        var gate = new ScriptedLaunchGate(new LaunchGateDecision(
            false,
            "The Minecraft client needs an update.",
            "rl content status --instance default")
        {
            Warnings = ["A prior deployment was recovered."],
        });
        await using var fixture = await MinecraftModuleFixture.StartAsync(launchGate: gate);
        await fixture.CreateInstanceAsync("Demo");

        var run = await fixture.Fails(
            "--json", "minecraft", "instance", "launch", "Demo", "--allow-launch");

        var error = MinecraftModuleFixture.Error(run.StandardOutput);
        error.GetProperty("code").GetString().Should().Be("eco:minecraft.update-required");
        error.GetProperty("message").GetString().Should().Contain("needs an update")
            .And.NotContain("rl ").And.NotContain("Run");
        var payload = MinecraftModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("instanceId").GetString().Should().Be("demo");
        payload.GetProperty("code").GetString().Should().Be("eco:minecraft.update-required");
        payload.GetProperty("message").GetString().Should().Contain("needs an update");
        payload.GetProperty("next").GetString().Should()
            .Be("rl content status --instance default");
        payload.GetProperty("warnings").EnumerateArray()
            .Select(warning => warning.GetString())
            .Should().Contain(warning =>
                warning!.Contains("prior deployment was recovered"));
        fixture.Http.Requests.Should().BeEmpty();
    }

    private static async Task SealInstanceAsync(MinecraftModuleFixture fixture, string instanceId)
    {
        var entity = new EntityRef(MinecraftInstance.ComponentId, instanceId);
        var stored = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(entity);
        await fixture.Host.ModuleStore.SetAsync(
            entity,
            stored! with { Install = new MinecraftInstallState("sealed") });
    }

    private sealed class ScriptedLaunchGate(LaunchGateDecision decision) : IGameLaunchGate
    {
        public Task<LaunchGateDecision> PrepareLaunchAsync(
            string gameId,
            string? instanceId,
            CancellationToken ct = default) => Task.FromResult(decision);
    }
}
