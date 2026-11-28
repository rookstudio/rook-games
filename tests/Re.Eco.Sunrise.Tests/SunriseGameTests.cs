using FluentAssertions;

namespace Re.Eco.Sunrise.Tests;

/// <summary>The direct Play needs exactly the files Sunrise's own installer leaves behind, and a
/// native build must read its base version's prepared resources rather than its own folder.</summary>
public sealed class SunriseGameTests
{
    [Fact]
    public void ResolvesTheInstalledGameAndPreparedResources()
    {
        var root = NewRoot();
        try
        {
            var home = Path.Combine(root, "home");
            var version = Path.Combine(root, "launcher", "versions", "v2026.11.01");
            var resources = Path.Combine(
                version, ".local", "sunrise-client", "26.3");
            Directory.CreateDirectory(resources);
            Directory.CreateDirectory(home);
            File.WriteAllText(Path.Combine(version, ".installed"), string.Empty);
            File.WriteAllText(
                Path.Combine(version, "research-lock.json"),
                """{"minecraft":{"version":"26.3"}}""");
            File.WriteAllText(
                Path.Combine(resources, "sunrise-resources.json"), "{}");
            var executable = Path.Combine(version, "sunrise-client");
            File.WriteAllText(executable, "#!/bin/sh\n");

            var instance = Instance(home);
            var game = new SunriseGameLocator(
                Path.Combine(root, "launcher"), home).Locate(instance, "v2026.11.01");

            game.VersionTag.Should().Be("v2026.11.01");
            game.BaseVersion.Should().Be("v2026.11.01");
            game.VersionDirectory.Should().Be(version);
            game.Executable.Should().Be(executable);
            game.ResourcesDirectory.Should().Be(resources);
            game.Home.Should().Be(home);
            game.GameVersion.Should().Be("26.3");
            game.SessionDirectory.Should().Be(Path.Combine(home, "sessions"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ANativeBuildReadsTheBaseVersionResourcesButItsOwnBinary()
    {
        var root = NewRoot();
        try
        {
            var launcher = Path.Combine(root, "launcher");
            var home = Path.Combine(root, "home");
            Directory.CreateDirectory(home);
            var baseVersion = Path.Combine(launcher, "versions", "v2026.11.01");
            var nativeVersion = Path.Combine(launcher, "versions", "nightly-fps");
            var resources = Path.Combine(
                baseVersion, ".local", "sunrise-client", "26.3");
            Directory.CreateDirectory(resources);
            foreach (var version in new[] { baseVersion, nativeVersion })
            {
                Directory.CreateDirectory(version);
                File.WriteAllText(Path.Combine(version, ".installed"), string.Empty);
            }
            File.WriteAllText(
                Path.Combine(baseVersion, "research-lock.json"),
                """{"minecraft":{"version":"26.3"}}""");
            File.WriteAllText(
                Path.Combine(resources, "sunrise-resources.json"), "{}");
            File.WriteAllText(
                Path.Combine(nativeVersion, "native-mods.json"),
                """{"base":"v2026.11.01","target":"client"}""");
            var executable = Path.Combine(nativeVersion, "sunrise-client");
            File.WriteAllText(executable, "#!/bin/sh\n");

            var game = new SunriseGameLocator(launcher, home)
                .Locate(Instance(home), "nightly-fps");

            game.BaseVersion.Should().Be("v2026.11.01");
            game.ResourcesDirectory.Should().Be(resources);
            game.Executable.Should().Be(executable);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RefusesAnInstalledVersionThatWasNeverPrepared()
    {
        var root = NewRoot();
        try
        {
            var launcher = Path.Combine(root, "launcher");
            var home = Path.Combine(root, "home");
            var version = Path.Combine(launcher, "versions", "v2026.11.01");
            Directory.CreateDirectory(version);
            Directory.CreateDirectory(home);
            File.WriteAllText(Path.Combine(version, ".installed"), string.Empty);
            File.WriteAllText(
                Path.Combine(version, "research-lock.json"),
                """{"minecraft":{"version":"26.3"}}""");

            var locate = () => new SunriseGameLocator(launcher, home)
                .Locate(Instance(home), "v2026.11.01");

            locate.Should().Throw<SunriseGameException>()
                .WithMessage("*not prepared*rl sunrise prepare --build v2026.11.01*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RefusesAVersionTagThatWouldEscapeTheVersionsFolder()
    {
        var root = NewRoot();
        try
        {
            var launcher = Path.Combine(root, "launcher");
            var home = Path.Combine(root, "home");
            Directory.CreateDirectory(home);

            var locate = () => new SunriseGameLocator(launcher, home)
                .Locate(Instance(home), "../outside");

            locate.Should().Throw<SunriseGameException>()
                .WithMessage("*unusable version tag*");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static SunriseInstance Instance(string home) => new(
        "demo",
        "Demo",
        "own",
        home,
        null,
        null,
        false,
        null,
        null,
        null,
        0,
        null);

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"re-sunrise-game-{Guid.NewGuid():n}");
}
