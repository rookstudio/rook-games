using FluentAssertions;
using Re.Module.HoYo.Tests;

namespace Re.Module.Honkai.Tests;

public sealed class HonkaiModuleTests : HoYoModuleTests
{
    protected override HoYoModuleTestProfile Profile => HonkaiTestProfile.Instance;

    [Fact]
    public void DeclaresTheHonkaiCommandRoot() => AssertCommandRoot();

    [Fact]
    public void EveryCommandUsesTheHonkaiProductNamespace() => AssertProductNamespace();

    [Fact]
    public Task GameStatusPublishesOneInstalledCapability() => AssertGameStatusAsync();

    [Fact]
    public async Task Hi3DiscoveryPrefersTheModernHoYoPlayRoot()
    {
        HonkaiGame.Descriptor.DefaultInstallPaths[0]
            .Should().Be("HoYoPlay/games/Honkai Impact 3rd game");
        await using var fixture = await HonkaiModuleFixture.StartAsync(install: false);
        var modern = Path.Combine(
            fixture.Root, "HoYoPlay", "games", "Honkai Impact 3rd game");
        fixture.WriteInstall(modern, version: "9.5.0");

        var payload = HonkaiModuleFixture.Payload(
            await fixture.Ok("--json", "honkai", "status"));

        payload.GetProperty("installation").GetString().Should().Be(modern);
        payload.GetProperty("source").GetString().Should().Be("default");
        payload.GetProperty("version").GetString().Should().Be("9.5.0");
    }
}
