using FluentAssertions;
using Re.Module.SS14;
using Re.Product;

namespace Re.Module.SS14.Tests;

/// <summary>The SS14 game tab and menu expose only safe local settings as a truthful read-only
/// form, never paths, server/user data, account names or engine arguments.</summary>
public sealed class SS14SurfaceTests
{
    [Fact]
    public async Task SurfaceExposesSafeReadOnlyCountsAndNoEdits()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();
        await fixture.Ok("--json", "ss14", "settings", "--extra-args", "--private-arg");

        var provider = fixture.Host.Services.Find<IModuleSurfaceRegistry>()!.Snapshot()
            .Select(registration => registration.Provider)
            .OfType<SS14SurfaceProvider>()
            .Should().ContainSingle().Subject;
        var surface = await provider.ReadAsync(CancellationToken.None);

        surface.Id.Should().Be("ss14.game");
        surface.Mounts!.Select(mount => mount.Slot)
            .Should().BeEquivalentTo(new[] { SurfaceSlots.GameTab, SurfaceSlots.GameMenu });
        surface.Mounts!.Should().OnlyContain(mount => mount.SectionId == "ss14.settings");

        var item = surface.Sections.Should().ContainSingle().Subject
            .Items.Should().ContainSingle().Subject;
        item.GameId.Should().Be("eco:ss14");
        item.Form.Should().NotBeNull();
        var form = item.Form!;
        form.Submit.Should().BeNull();
        form.Revision.Should().BeNull();
        form.Effects.Should().BeNull();
        form.Fields.Select(field => field.Name).Should().Equal("engines", "content");
        form.Fields.Should().OnlyContain(field => field.ReadOnly);
        form.Fields.Single(field => field.Name == "engines").Default.Should().Be("0");
        form.Fields.Single(field => field.Name == "content").Default.Should().Be("0");

        ((object)provider is ISurfaceFormProvider).Should().BeFalse();
        await FluentActions.Awaiting(() => provider.EditAsync(
                new SurfaceEdit("ss14.game", "set-favorite"), CancellationToken.None))
            .Should().ThrowAsync<NotSupportedException>();
    }
}
