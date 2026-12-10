using FluentAssertions;
using Re.GameKit.Installs;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleDiscoveryTests
{
    [Fact]
    public void FindsTheOfficialLauncherLayoutAndItsBundledJava()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            var hytale = TestTree.Official(data);
            var report = new HytaleDiscovery(new HytaleDiscoveryOptions(
                Home: root,
                XdgDataHome: data)).Discover();

            var install = report.Installations.Should().ContainSingle().Subject;
            install.Id.Should().Be("official");
            install.Kind.Should().Be("official");
            install.GameDirectory.Should().Be(
                Path.Combine(hytale, "install", "release", "package", "game", "latest"));
            install.UserDataDirectory.Should().Be(Path.Combine(hytale, "UserData"));
            install.Branch.Should().Be("release");
            install.Installed.Should().BeTrue();
            install.HasAssets.Should().BeTrue();
            install.JavaExecutable.Should().Be(
                HytaleLayout.JavaIn(Path.Combine(
                    hytale, "install", "release", "package", "jre", "latest")));
            report.Preferred.Should().BeSameAs(install);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void FindsTheFlatpakLayoutUnderTheFlatpakDataDirectory()
    {
        var root = TestTree.NewRoot();
        try
        {
            var home = Path.Combine(root, "home");
            var hytale = TestTree.Official(Path.Combine(
                home, ".var", "app", "com.hypixel.HytaleLauncher", "data"));
            var report = new HytaleDiscovery(new HytaleDiscoveryOptions(
                Home: home,
                XdgDataHome: Path.Combine(root, "empty"))).Discover();

            var install = report.Installations.Single(item => item.Kind == "flatpak");
            install.Id.Should().Be("flatpak");
            install.Root.Should().Be(hytale);
            install.Installed.Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void FindsHyPrismInstancesAndUsesTheirMetadata()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            var hyprism = TestTree.Hyprism(data, "2f3a9c11", "My World");
            var report = new HytaleDiscovery(new HytaleDiscoveryOptions(
                Home: root,
                XdgDataHome: data)).Discover();

            var install = report.Installations.Single(item => item.Kind == "hyprism");
            install.Id.Should().Be("hyprism-my-world");
            install.DisplayName.Should().Be("My World");
            install.Build.Should().Be("72");
            install.VersionName.Should().Be("2026.09.08-e1d69dd");
            install.UserDataDirectory.Should().Be(
                Path.Combine(hyprism, "Instances", "2f3a9c11", "UserData"));
            install.JavaExecutable.Should().Be(
                HytaleLayout.JavaIn(Path.Combine(hyprism, "Jre")));
            install.Installed.Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void FindsTheHrsLauncherLayout()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            var hrs = TestTree.Hrs(data);
            var report = new HytaleDiscovery(new HytaleDiscoveryOptions(
                Home: root,
                XdgDataHome: data)).Discover();

            var install = report.Installations.Single(item => item.Kind == "hrs");
            install.Id.Should().Be("hrs");
            install.GameDirectory.Should().Be(
                Path.Combine(hrs, "release", "package", "game", "latest"));
            install.UserDataDirectory.Should().Be(Path.Combine(hrs, "UserData"));
            install.JavaExecutable.Should().Be(
                HytaleLayout.JavaIn(Path.Combine(hrs, "jre")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void HonorsAnExplicitGameDirectoryAndDeduplicatesTheSameTree()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            var hytale = TestTree.Official(data);
            var game = Path.Combine(hytale, "install", "release", "package", "game", "latest");
            var report = new HytaleDiscovery(new HytaleDiscoveryOptions(
                Root: hytale,
                GameDirectory: game,
                Home: root,
                XdgDataHome: data)).Discover();

            report.Installations.Should().ContainSingle();
            report.Installations[0].Id.Should().Be("custom");
            report.Installations[0].Kind.Should().Be("custom");
            report.Installations[0].GameDirectory.Should().Be(game);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void AnExplicitHyPrismGameDirectoryKeepsThatInstancesUserData()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            var hyprism = TestTree.Hyprism(data, "2f3a9c11", "My World");
            var instance = Path.Combine(hyprism, "Instances", "2f3a9c11");
            var report = new HytaleDiscovery(new HytaleDiscoveryOptions(
                GameDirectory: instance,
                Home: root,
                XdgDataHome: data)).Discover();

            var install = report.Installations.Single(item => item.Kind == "custom");
            install.UserDataDirectory.Should().Be(Path.Combine(instance, "UserData"));
            install.JavaExecutable.Should().Be(
                HytaleLayout.JavaIn(Path.Combine(hyprism, "Jre")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void AClientlessOfficialTreeStillReportsItsGameDirectory()
    {
        var root = TestTree.NewRoot();
        try
        {
            var hytale = Path.Combine(root, "data", "Hytale");
            Directory.CreateDirectory(Path.Combine(
                hytale, "install", "release", "package", "game", "latest"));
            var report = new HytaleDiscovery(new HytaleDiscoveryOptions(
                Home: root,
                XdgDataHome: Path.Combine(root, "data"))).Discover();

            var install = report.Installations.Should().ContainSingle().Subject;
            install.Installed.Should().BeFalse();
            report.AnyInstalled.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ProvidersExposeTheirOwnIdAndNeutralCandidateKinds()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            var hytale = TestTree.Official(data);
            TestTree.Hrs(data);
            TestTree.Hyprism(data, "2f3a9c11", "My World");
            var context = new ExternalInstallContext("hytale", root, data);

            var official = new HytaleOfficialInstallProvider();
            official.Id.Should().Be("hytale-official");
            var officialCandidate = official.Discover(context).Candidates
                .Should().ContainSingle().Subject;
            officialCandidate.ProviderId.Should().Be("hytale-official");
            officialCandidate.InstallId.Should().Be("official");
            officialCandidate.Facts![HytaleInstallFacts.Kind].Should().Be("official");

            var hyprism = new HytaleHyprismInstallProvider();
            hyprism.Id.Should().Be("hytale-hyprism");
            var hyprismCandidate = hyprism.Discover(context).Candidates
                .Should().ContainSingle().Subject;
            hyprismCandidate.ProviderId.Should().Be("hytale-hyprism");
            hyprismCandidate.InstallId.Should().Be("hyprism-my-world");
            hyprismCandidate.Facts![HytaleInstallFacts.Kind].Should().Be("hyprism");

            var hrs = new HytaleHrsInstallProvider();
            hrs.Id.Should().Be("hytale-hrs");
            var hrsCandidate = hrs.Discover(context).Candidates.Should().ContainSingle().Subject;
            hrsCandidate.ProviderId.Should().Be("hytale-hrs");
            hrsCandidate.InstallId.Should().Be("hrs");
            hrsCandidate.Facts![HytaleInstallFacts.Kind].Should().Be("hrs");

            var custom = new HytaleCustomInstallProvider();
            custom.Id.Should().Be("hytale-custom");
            var game = Path.Combine(hytale, "install", "release", "package", "game", "latest");
            var customCandidate = custom.Discover(context with { GameDirectory = game })
                .Candidates.Should().ContainSingle().Subject;
            customCandidate.ProviderId.Should().Be("hytale-custom");
            customCandidate.InstallId.Should().Be("custom");
            customCandidate.Facts![HytaleInstallFacts.Kind].Should().Be("custom");

            if (OperatingSystem.IsLinux())
            {
                var home = Path.Combine(root, "home");
                TestTree.Official(Path.Combine(
                    home, ".var", "app", "com.hypixel.HytaleLauncher", "data"));
                var flatpak = new HytaleFlatpakInstallProvider();
                flatpak.Id.Should().Be("hytale-flatpak");
                var flatpakCandidate = flatpak.Discover(context with { Home = home })
                    .Candidates.Should().ContainSingle().Subject;
                flatpakCandidate.ProviderId.Should().Be("hytale-flatpak");
                flatpakCandidate.InstallId.Should().Be("flatpak");
                flatpakCandidate.Facts![HytaleInstallFacts.Kind].Should().Be("flatpak");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DuplicateGameTreeFromTwoProvidersIsCollapsed()
    {
        var root = TestTree.NewRoot();
        try
        {
            var game = Path.Combine(root, "game");
            var report = ExternalInstallDiscovery.Discover(
                [
                    new StubInstallProvider("first", root),
                    new StubInstallProvider("second", root),
                ],
                new ExternalInstallContext("hytale", root, root, GameDirectory: game));

            var candidate = report.Candidates.Should().ContainSingle().Subject;
            candidate.ProviderId.Should().Be("first");
            report.Searched.Should().Equal(
                Path.Combine(root, "first"),
                Path.Combine(root, "second"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class StubInstallProvider(string id, string root) : IExternalInstallProvider
    {
        public string Id => id;

        public string DisplayName => id;

        public ExternalInstallProviderResult Discover(
            ExternalInstallContext context,
            CancellationToken ct = default) =>
            new(
                [
                    new ExternalInstallCandidate(
                        Id,
                        DisplayName,
                        context.GameId,
                        Id,
                        "Game",
                        root,
                        context.GameDirectory!,
                        Branch: "release",
                        Build: "1"),
                ],
                [Path.Combine(root, id)]);
    }
}
