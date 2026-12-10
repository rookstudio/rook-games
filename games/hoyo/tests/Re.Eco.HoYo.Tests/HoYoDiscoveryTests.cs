using FluentAssertions;
using Re.Eco.HoYo;
using Re.Testing;

namespace Re.Eco.HoYo.Tests;

public sealed class HoYoDiscoveryTests
{
    [Fact]
    public async Task AcceptsAnExplicitInstallAndKeepsItsVersion()
    {
        using var tree = new TempTree();
        var root = tree.Install(version: "9.1");
        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        await settings.SetGameDirectoryAsync(root);
        var platform = new TestHoYoPlatform { IsWindows = false };
        var discovery = new HoYoDiscovery(Game.Descriptor, platform, settings);

        var result = await discovery.DiscoverAsync();

        result.Found.Should().BeTrue();
        result.Ready.Should().BeTrue();
        result.ExplicitRoot.Should().Be(root);
        result.Install!.Source.Should().Be(HoYoInstallSource.Explicit);
        result.Install.Version.Should().Be("9.1");
        result.Install.Problems.Should().BeEmpty();
        result.Searched.Should().Contain(root);
    }

    [Fact]
    public async Task RejectsAnExplicitRootWithoutTheDeclaredStructure()
    {
        using var tree = new TempTree();
        var root = tree.EmptyInstall();
        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        await settings.SetGameDirectoryAsync(root);
        var discovery = new HoYoDiscovery(Game.Descriptor, new TestHoYoPlatform { IsWindows = false }, settings);

        var result = await discovery.DiscoverAsync();

        result.Install.Should().NotBeNull("the persisted path is reported, not replaced");
        result.Install!.IsUsable.Should().BeFalse();
        result.Ready.Should().BeFalse();
        result.ExplicitRoot.Should().Be(root);
        result.Problems.Should().Contain(problem => problem.Contains("BH3.exe", StringComparison.Ordinal));
        result.Problems.Should().Contain(problem =>
            problem.Contains("BH3_Data", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RejectsAnExecutableAtOrBelowTheMinimumSize()
    {
        using var tree = new TempTree();
        var root = tree.Install(executableBytes: 64 * 1024);
        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        await settings.SetGameDirectoryAsync(root);
        var discovery = new HoYoDiscovery(Game.Descriptor, new TestHoYoPlatform { IsWindows = false }, settings);

        var result = await discovery.DiscoverAsync();

        result.Install!.IsUsable.Should().BeFalse();
        result.Problems.Should().Contain(problem =>
            problem.Contains("65536", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ProbesTheDocumentedDefaultWhenNoRootIsSaved()
    {
        using var tree = new TempTree();
        var root = tree.Install(version: "9.1.0");
        var platform = new TestHoYoPlatform
        {
            IsWindows = true,
            ProgramFiles = tree.Root,
        };
        var discovery = new HoYoDiscovery(Game.Descriptor, platform, new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor));

        var result = await discovery.DiscoverAsync();

        result.Ready.Should().BeTrue();
        result.Install!.Root.Should().Be(root);
        result.Install.Source.Should().Be(HoYoInstallSource.Default);
    }

    [Fact]
    public async Task FallsBackToTheEnvironmentVariable()
    {
        using var tree = new TempTree();
        var root = tree.Install(version: "9.1.0");
        var platform = new TestHoYoPlatform { IsWindows = false }
            .SetEnvironment("RL_HONKAI_DIR", root);
        var discovery = new HoYoDiscovery(Game.Descriptor, platform, new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor));

        var result = await discovery.DiscoverAsync();

        result.Ready.Should().BeTrue();
        result.Install!.Root.Should().Be(root);
        result.Install.Source.Should().Be(HoYoInstallSource.Environment);
    }

    [Fact]
    public async Task NeverInventsAPathWhenNothingMatches()
    {
        var platform = new TestHoYoPlatform { IsWindows = false };
        var discovery = new HoYoDiscovery(Game.Descriptor, platform, new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor));

        var result = await discovery.DiscoverAsync();

        result.Found.Should().BeFalse();
        result.Install.Should().BeNull();
        result.Problems.Should().BeEmpty();
    }

    [Fact]
    public async Task DetectsASteamInstallAsNotOwned()
    {
        using var tree = new TempTree();
        var root = tree.Install(version: "9.0.0");
        var platform = new TestHoYoPlatform { IsWindows = true }
            .SetRegistry(Game.Descriptor.SteamRegistryKey!, root);
        var discovery = new HoYoDiscovery(Game.Descriptor, platform, new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor));

        var result = await discovery.DiscoverAsync();

        result.Steam.Should().BeTrue();
        result.Install!.Kind.Should().Be(HoYoInstallKind.Steam);
        result.Install.Source.Should().Be(HoYoInstallSource.Steam);
        result.Install.Version.Should().Be("9.0.0");
        result.Install.Warnings.Should().Contain(warning =>
            warning.Contains("Steam owns", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnAppInfoMismatchIsAWarningNotAFailure()
    {
        using var tree = new TempTree();
        var root = tree.Install(appInfo: "miHoYo\n");
        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        await settings.SetGameDirectoryAsync(root);
        var discovery = new HoYoDiscovery(Game.Descriptor, new TestHoYoPlatform { IsWindows = false }, settings);

        var result = await discovery.DiscoverAsync();

        result.Ready.Should().BeTrue();
        result.Install!.Warnings.Should().Contain(warning =>
            warning.Contains("app.info", StringComparison.Ordinal));
    }
}
