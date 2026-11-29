using FluentAssertions;
using System.Xml.Linq;

namespace Re.Eco.RimWorld.Tests;

/// <summary><c>ModsConfig.xml</c> writes must preserve everything they do not own, leave a backup,
/// and refuse while RimWorld is running.</summary>
public sealed class RimWorldModsConfigTests : IDisposable
{
    private readonly TestTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public void RewritesOnlyActiveModsAndPreservesUnknownContent()
    {
        var config = _tree.Combine("config");
        var path = _tree.WriteModsConfig(
            config,
            ["old.mod"],
            "  <custom flag=\"yes\">keep me</custom>");
        var backups = _tree.Combine("backups");
        var file = new RimWorldModsConfigFile(path, backups, () => false, new TestJournal());

        file.WriteActive(["a.one", "b.two"]);

        var text = File.ReadAllText(path);
        text.Should().Contain("keep me");
        text.Should().Contain("<custom flag=\"yes\">");
        text.Should().Contain("<knownExpansions>");
        text.Should().Contain(
            "    <li>a.one</li>\n    <li>b.two</li>\n  </activeMods>");
        var snapshot = file.Read();
        snapshot.ActiveMods.Should().Equal("a.one", "b.two");
        snapshot.Document.Root!.Element("version")!.Value.Should().Be("1.6.4633 rev1270");
        Directory.GetFiles(backups).Should().ContainSingle();
    }

    [Fact]
    public void RefusesEveryWriteWhileTheGameRuns()
    {
        var config = _tree.Combine("config");
        var path = _tree.WriteModsConfig(config, ["old.mod"]);
        var before = File.ReadAllText(path);
        var file = new RimWorldModsConfigFile(
            path, _tree.Combine("backups"), () => true, new TestJournal());

        var write = () => file.WriteActive(["new.mod"]);

        write.Should().Throw<InvalidOperationException>().WithMessage("*running*");
        File.ReadAllText(path).Should().Be(before);
    }

    [Fact]
    public void CreatesTheFileFromInstalledOfficialPackagesWhenMissing()
    {
        var config = _tree.Combine("config");
        var path = Path.Combine(config, "Config", "ModsConfig.xml");
        var official = new[]
        {
            TestTree.Mod("ludeon.rimworld", RimWorldModSource.Official),
            TestTree.Mod("ludeon.rimworld.royalty", RimWorldModSource.Official),
        };
        var file = new RimWorldModsConfigFile(
            path, _tree.Combine("backups"), () => false, new TestJournal());

        var snapshot = file.EnsureExists(official, "1.6");

        File.Exists(path).Should().BeTrue();
        snapshot.ActiveMods.Should().Equal("ludeon.rimworld", "ludeon.rimworld.royalty");
        var document = XDocument.Load(path);
        document.Root!.Element("version")!.Value.Should().Be("1.6");
    }

    [Fact]
    public void RefusesCreatingTheFileWhileTheGameRuns()
    {
        var file = new RimWorldModsConfigFile(
            Path.Combine(_tree.Combine("config"), "Config", "ModsConfig.xml"),
            _tree.Combine("backups"),
            () => true,
            new TestJournal());

        var create = () => file.EnsureExists([], "1.6");

        create.Should().Throw<InvalidOperationException>().WithMessage("*running*");
        File.Exists(file.Path).Should().BeFalse();
    }

    [Fact]
    public void BackupNamesAreUniqueAndTimestamped()
    {
        var config = _tree.Combine("config");
        var path = _tree.WriteModsConfig(config, ["a.b"]);
        var file = new RimWorldModsConfigFile(path, _tree.Combine("backups"), () => false);

        var first = file.Backup();
        var second = file.Backup();

        first.Should().NotBeNull();
        second.Should().NotBeNull();
        first.Should().NotBe(second);
        Path.GetFileName(first).Should().StartWith("ModsConfig-");
    }
}
