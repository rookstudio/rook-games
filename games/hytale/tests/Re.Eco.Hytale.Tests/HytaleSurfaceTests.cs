using FluentAssertions;
using Re.Module.Hytale;
using Re.Product;

namespace Re.Eco.Hytale.Tests;

public sealed partial class HytaleModuleTests
{
    [Fact]
    public async Task GameSurfaceExposesSafeReadOnlyInstanceSettings()
    {
        var root = TestTree.NewRoot();
        try
        {
            var game = Path.Combine(root, "game");
            TestTree.Client(game);
            var javaHome = Path.Combine(root, "jre");
            TestTree.Java(javaHome);
            await using var host = await StartAsync(root, game);

            var provider = host.Services.Find<IModuleSurfaceRegistry>()!.Snapshot()
                .Select(registration => registration.Provider)
                .OfType<HytaleSurfaceProvider>()
                .Should().ContainSingle().Subject;
            var empty = await provider.ReadAsync(CancellationToken.None);
            empty.Sections.Single().Items.Single().Form.Should().BeNull();

            var setup = await host.RunAsync(
                "--json", "hytale", "setup", "--name", "Player",
                "--java", HytaleLayout.JavaIn(javaHome));
            setup.Succeeded.Should().BeTrue(setup.StandardOutput + setup.StandardError);

            var surface = await provider.ReadAsync(CancellationToken.None);
            surface.Id.Should().Be("hytale.game");
            surface.Mounts!.Select(mount => mount.Slot)
                .Should().BeEquivalentTo(new[] { SurfaceSlots.GameTab, SurfaceSlots.GameMenu });
            surface.Mounts!.Should().OnlyContain(mount => mount.SectionId == "hytale.settings");

            var item = surface.Sections.Should().ContainSingle().Subject
                .Items.Should().ContainSingle().Subject;
            item.GameId.Should().Be("eco:hytale");
            item.Form.Should().NotBeNull();
            var form = item.Form!;
            form.Submit.Should().BeNull();
            form.Revision.Should().BeNull();
            form.Effects.Should().BeNull();
            form.Fields.Select(field => field.Name).Should().Equal(
                "name", "source", "ownedUserData", "branch", "build", "versionName",
                "playedSeconds", "lastPlayed");
            form.Fields.Should().OnlyContain(field => field.ReadOnly);
            string[] unsafeFields =
            [
                "gameDirectory", "userData", "icon", "java", "offlineProfile", "description",
            ];
            form.Fields.Select(field => field.Name)
                .Should().NotContain(name => unsafeFields.Contains(name));
            form.Fields.Single(field => field.Name == "name").Default.Should().Be("Hytale");
            form.Fields.Single(field => field.Name == "ownedUserData").Default
                .Should().BeOneOf("true", "false");
            form.Fields.Single(field => field.Name == "playedSeconds").Default.Should().Be("0");
            form.Fields.Select(field => field.Default ?? string.Empty)
                .Should().OnlyContain(value => !value.Contains(root));
            form.Fields.Select(field => field.Default ?? string.Empty)
                .Should().OnlyContain(value => !value.Contains(javaHome));

            await FluentActions.Awaiting(() => provider.EditAsync(
                    new SurfaceEdit("hytale.game", "set-favorite"), CancellationToken.None))
                .Should().ThrowAsync<NotSupportedException>();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
