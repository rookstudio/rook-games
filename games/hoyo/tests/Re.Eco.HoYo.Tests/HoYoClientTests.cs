using FluentAssertions;
using Re.Eco.HoYo;
using Re.GameKit;
using Re.Module.Testing;
using Re.Testing;

namespace Re.Eco.HoYo.Tests;

public sealed class HoYoClientTests
{
    private const string GameConfigs = """
        {
          "retcode": 0,
          "data": {
            "launch_configs": [
              {
                "game": { "id": "4ziysqXOQ8", "biz": "hkrpg_global" },
                "exe_file_name": "StarRail.exe",
                "installation_dir": "Star Rail Games"
              },
              {
                "game": { "id": "5TIVvvcwtM", "biz": "bh3_global" },
                "exe_file_name": "BH3.exe",
                "installation_dir": "Honkai Impact 3rd game",
                "game_screenshot_dir": "ScreenShot",
                "game_log_gen_dir": "%systemdrive%/Users/%username%/AppData/LocalLow/miHoYo/Honkai Impact 3rd",
                "game_crash_file_gen_dir": "%systemdrive%/Users/%username%/AppData/LocalLow/miHoYo/Honkai Impact 3rd/Crashes"
              }
            ]
          }
        }
        """;

    [Fact]
    public void ParsesThePublicGameConfigsAndSelectsTheDescriptorGame()
    {
        var configs = HoYoVersionSource.ParseGameConfigs(GameConfigs);

        configs.Should().HaveCount(2);
        var selected = HoYoVersionSource.Select(Game.Descriptor, configs);

        selected.Should().NotBeNull();
        selected!.Executable.Should().Be("BH3.exe");
        selected.InstallationDirectory.Should().Be("Honkai Impact 3rd game");
        selected.ScreenshotDirectory.Should().Be("ScreenShot");
        selected.LogDirectory.Should().Contain("Honkai Impact 3rd");
        selected.CrashDirectory.Should().EndWith("Crashes");
    }

    [Fact]
    public void MissingLaunchConfigsAreARefusalNotAnEmptyList()
    {
        var exception = Assert.Throws<Re.Product.GameUpdateException>(() =>
            HoYoVersionSource.ParseGameConfigs("""{ "data": { } }"""));

        exception.Code.Should().Be(Re.Product.GameUpdateErrorCodes.CheckFailed);
    }

    [Fact]
    public void LauncherFinderPrefersHypExecutableUnderTheDocumentedRoots()
    {
        using var tree = new TempTree();
        var root = Path.Combine(tree.Root, "HoYoPlay");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "Launcher.exe"), "legacy");
        File.WriteAllText(Path.Combine(root, "HYP.exe"), "current");
        var platform = new TestHoYoPlatform
        {
            IsWindows = true,
            ProgramFiles = tree.Root,
        };
        var discovery = new HoYoDiscovery(
            Game.Descriptor,
            platform,
            new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor));
        var finder = new HoYoLauncherFinder(discovery, platform);

        var found = finder.Find();

        found.Should().NotBeNull();
        found!.Path.Should().Be(Path.Combine(root, "HYP.exe"));
        finder.Supported.Should().BeTrue();
    }

    [Fact]
    public async Task AnOptionalBaselineAddsFileEvidenceWithoutFakingAManifest()
    {
        using var tree = new TempTree();
        var root = tree.Install();
        var baseline = await FileBaseline.RecordAsync(root);
        baseline.Should().NotBeEmpty();
        File.Delete(Path.Combine(root, "BH3.exe"));
        var platform = new TestHoYoPlatform
        {
            IsWindows = false,
            LocalAppData = Path.Combine(tree.Root, "local"),
        };
        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        await settings.SetGameDirectoryAsync(root);
        var verify = new HoYoClientVerify(
            Game.Descriptor,
            new HoYoDiscovery(Game.Descriptor, platform, settings),
            platform,
            baseline);

        var result = await verify.VerifyAsync(null);

        result.Complete.Should().BeFalse();
        result.ChecksKind.Should().Be("presence");
        result.Checked.Should().BeGreaterThan(6, "the baseline files are counted too");
        result.Findings.Should().Contain(finding =>
            finding.Path == "BH3.exe" && finding.Kind == "missing");
        result.Warnings.Should().NotContain(warning =>
            warning.Contains("presence-only", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SettingsNamespacesKeepTwoGamesApart()
    {
        var store = new InMemoryStore();
        var other = Game.Descriptor with { SettingsNamespace = "other-hoyo" };
        var first = new HoYoSettingsStore(store, Game.Descriptor);
        var second = new HoYoSettingsStore(store, other);

        await first.SetGameDirectoryAsync("/games/honkai");

        (await first.ReadAsync()).GameDirectory.Should().Be("/games/honkai");
        (await second.ReadAsync()).GameDirectory.Should().BeNull();
        first.StoreKind.Should().NotBe(second.StoreKind);
    }

    [Fact]
    public void IncompleteDescriptorIsRefusedInsteadOfProbedEmpty()
    {
        var incomplete = Game.Descriptor with { ExecutableName = "" };

        var exception = Assert.Throws<InvalidOperationException>(incomplete.Validate);

        exception.Message.Should().Contain("ExecutableName");
    }
}
