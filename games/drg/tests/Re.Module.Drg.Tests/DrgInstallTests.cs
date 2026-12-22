using FluentAssertions;
using Re.Eco.Drg;

namespace Re.Module.Drg.Tests;

public sealed class DrgInstallTests
{
    [Fact]
    public async Task InstallWhileTheGameRunsAddsTheModAndDefersTheBuild()
    {
        using var temp = new DrgTestHost.TempLayout();
        var (operations, mods, layout) = DrgTestHost.Create(temp.Root, () => true);
        var source = DrgTestHost.CreatePak(temp.Root);

        var result = await operations.ExecuteAsync(
            "drg.mods.install",
            new DrgModsInstallInput(source, null, false, true),
            DrgTestHost.NoContext.Instance,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Fields.Should().Contain(field => field.Label == "Pending");
        result.Fields.Should().Contain(field =>
            field.Label == "Next" && field.Value == "rl drg play --allow-launch --allow-write");
        (await mods.ListAsync()).Mods.Should().ContainSingle(mod => mod.Name == "Test");
        layout.ModsPak.Should().BeNull("this fixture has no game install to rebuild");
        result.Payload.Should().BeOfType<DrgIntegrationView>()
            .Which.Apply.Should().BeNull();
    }

    [Fact]
    public async Task InstallDefersWhenTheGameStartsBeforeTheRebuild()
    {
        using var temp = new DrgTestHost.TempLayout();
        var checks = 0;
        bool Running() => Interlocked.Increment(ref checks) > 1;
        var (operations, mods, _) = DrgTestHost.Create(temp.Root, Running);
        var source = DrgTestHost.CreatePak(temp.Root);

        var result = await operations.ExecuteAsync(
            "drg.mods.install",
            new DrgModsInstallInput(source, null, false, true),
            DrgTestHost.NoContext.Instance,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Fields.Should().Contain(field => field.Label == "Pending");
        (await mods.ListAsync()).Mods.Should().ContainSingle(mod => mod.Name == "Test");
    }
}
