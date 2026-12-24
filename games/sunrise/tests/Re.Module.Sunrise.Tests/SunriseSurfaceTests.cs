using FluentAssertions;
using Re.Eco.Sunrise;
using Re.Module.Sunrise;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Sunrise.Tests;

/// <summary>The Sunrise game tab and menu expose only safe read-only local settings, never the
/// instance folder, icon/JVM paths or legacy JVM arguments.</summary>
public sealed class SunriseSurfaceTests
{
    [Fact]
    public async Task SurfaceIsRegisteredByTheModuleAndReadsTheSelectedInstance()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        var provider = fixture.Host.Services.Find<IModuleSurfaceRegistry>()!.Snapshot()
            .Select(registration => registration.Provider)
            .OfType<SunriseSurfaceProvider>()
            .Should().ContainSingle().Subject;
        var surface = await provider.ReadAsync(CancellationToken.None);

        surface.Id.Should().Be("sunrise.game");
        surface.Mounts!.Select(mount => mount.Slot)
            .Should().BeEquivalentTo(new[] { SurfaceSlots.GameTab, SurfaceSlots.GameMenu });
        surface.Mounts!.Should().OnlyContain(mount => mount.SectionId == "sunrise.settings");

        var item = surface.Sections.Should().ContainSingle().Subject
            .Items.Should().ContainSingle().Subject;
        item.GameId.Should().Be("eco:sunrise");
        item.Form.Should().NotBeNull();
        var form = item.Form!;
        form.Submit.Should().BeNull();
        form.Revision.Should().BeNull();
        form.Effects.Should().BeNull();
        form.Fields.Select(field => field.Name).Should().Equal(
            "name", "kind", "sunriseVersion", "group", "selected", "playedSeconds", "lastPlayed");
        form.Fields.Should().OnlyContain(field => field.ReadOnly);
        form.Fields.Single(field => field.Name == "name").Default.Should().Be("Sunrise");
        form.Fields.Single(field => field.Name == "selected").Default.Should().Be("true");
        form.Fields.Select(field => field.Default ?? string.Empty)
            .Should().OnlyContain(value => !value.Contains(fixture.SunriseRoot));

        ((object)provider is ISurfaceFormProvider).Should().BeFalse();
        await FluentActions.Awaiting(() => provider.EditAsync(
                new SurfaceEdit("sunrise.game", "set-favorite"), CancellationToken.None))
            .Should().ThrowAsync<NotSupportedException>();
    }

    [Fact]
    public async Task SurfaceDropsLegacyPathsAndJvmArgumentsFromSafeFields()
    {
        var provider = new SunriseSurfaceProvider(new FakeLauncher(
            new SunriseInstance(
                "demo",
                "Demo",
                "port",
                "/private/sunrise/home",
                "#3fa7d6",
                "friends",
                false,
                "v1",
                "Release 1",
                new SunriseJava(
                    "1.21.1",
                    "/private/java/home",
                    4096,
                    "-Dsecret=1",
                    "1280x720",
                    "fabric",
                    "0.15.11"),
                3725,
                1_760_000_000_000)));

        var surface = await provider.ReadAsync(CancellationToken.None);
        var form = surface.Sections.Single().Items.Single().Form!;
        form.Fields.Select(field => field.Name).Should().Equal(
            "name", "kind", "sunriseVersion", "group", "selected", "playedSeconds", "lastPlayed",
            "minecraft", "loader", "memoryMiB", "window");
        form.Fields.Should().OnlyContain(field => field.ReadOnly);
        string[] unsafeFields = ["home", "icon", "javaHome", "jvmArgs"];
        form.Fields.Select(field => field.Name)
            .Should().NotContain(name => unsafeFields.Contains(name));
        form.Fields.Single(field => field.Name == "memoryMiB").Default.Should().Be("4096");
        form.Fields.Single(field => field.Name == "window").Default.Should().Be("1280x720");
        form.Fields.Single(field => field.Name == "loader").Default.Should().Be("fabric 0.15.11");
        form.Fields.Single(field => field.Name == "minecraft").Default.Should().Be("1.21.1");
        form.Fields.Select(field => field.Default ?? string.Empty)
            .Should().OnlyContain(value => !value.Contains("/private"));
        form.Fields.Select(field => field.Default ?? string.Empty)
            .Should().OnlyContain(value => !value.Contains("-Dsecret"));
    }

    private sealed class FakeLauncher(params SunriseInstance[] instances) : ISunriseLauncher
    {
        public string Executable => "/private/sunrise-launcher";

        public Task<SunriseStatus> StatusAsync(CancellationToken ct) =>
            throw new InvalidOperationException("The read-only surface does not read status.");

        public Task<IReadOnlyList<SunriseInstance>> InstancesAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SunriseInstance>>(instances);

        public Task<SunriseVersions> VersionsAsync(bool includeAvailable, CancellationToken ct) =>
            throw new InvalidOperationException("The read-only surface does not list versions.");

        public Task<SunriseAccounts> AccountsAsync(CancellationToken ct) =>
            throw new InvalidOperationException("The read-only surface does not read accounts.");

        public Task<IReadOnlyList<SunriseMod>> ModsAsync(
            string instanceId,
            CancellationToken ct) =>
            throw new InvalidOperationException("The read-only surface does not read mods.");
    }
}
