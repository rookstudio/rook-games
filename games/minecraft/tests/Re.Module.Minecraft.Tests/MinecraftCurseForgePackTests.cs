using FluentAssertions;

namespace Re.Module.Minecraft.Tests;

/// <summary>CurseForge modpack discovery is gated twice: no network request happens without
/// <c>--allow-sources</c>, and without an API key the command refuses with a typed diagnostic that
/// names the setting instead of sending a request that can only fail. Both gates are checked here
/// through the shipping command surface, so a missing check or a leaked request fails the test.</summary>
public sealed class MinecraftCurseForgePackTests
{
    [Fact]
    public async Task SearchIsRefusedWithoutSourceConsentBeforeAnyRequest()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var run = await fixture.Host.RunAsync(
            "minecraft", "pack", "search", "better", "--provider", "curseforge");

        run.Succeeded.Should().BeFalse();
        (run.StandardOutput + run.StandardError).Should().Contain("--allow-sources");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchWithConsentButNoKeyIsATypedRefusal()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var run = await fixture.Host.RunAsync(
            "minecraft", "pack", "search", "better",
            "--provider", "curseforge", "--allow-sources", "all");

        run.Succeeded.Should().BeFalse();
        var output = run.StandardOutput + run.StandardError;
        output.Should().Contain("minecraft.pack.curseforge.key")
            .And.Contain("RELIB_CURSEFORGE_API_KEY");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallIsRefusedWithoutSourceConsentBeforeAnyRequest()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var run = await fixture.Host.RunAsync(
            "minecraft", "pack", "install", "123456", "--provider", "curseforge");

        run.Succeeded.Should().BeFalse();
        (run.StandardOutput + run.StandardError).Should().Contain("--allow-sources");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallWithConsentButNoKeyIsATypedRefusal()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var run = await fixture.Host.RunAsync(
            "minecraft", "pack", "install", "123456",
            "--provider", "curseforge", "--allow-sources", "all");

        run.Succeeded.Should().BeFalse();
        var output = run.StandardOutput + run.StandardError;
        output.Should().Contain("minecraft.pack.curseforge.key")
            .And.Contain("RELIB_CURSEFORGE_API_KEY");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task OmittingTheProviderKeepsTheModrinthBehaviour()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var run = await fixture.Host.RunAsync("minecraft", "pack", "search", "better");

        run.Succeeded.Should().BeFalse();
        (run.StandardOutput + run.StandardError).Should().Contain("Modrinth")
            .And.Contain("--allow-sources");
        fixture.Http.Requests.Should().BeEmpty();
    }
}
