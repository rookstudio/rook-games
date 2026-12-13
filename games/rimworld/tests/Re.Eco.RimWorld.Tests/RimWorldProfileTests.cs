using System.Xml.Linq;
using FluentAssertions;

namespace Re.Eco.RimWorld.Tests;

/// <summary>Profiles are ordinary JSON files under the launcher's data root, with
/// <c>ModsConfig.xml</c> import/export for RimPy/RimSort interchange. Names are one safe path
/// segment and overwrite is never implicit.</summary>
public sealed class RimWorldProfileTests : IDisposable
{
    private readonly TestTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public void SavesListsLoadsAndDeletesAProfile()
    {
        var store = new RimWorldProfileStore(_tree.Combine("profiles"), new TestJournal());
        var profile = Profile("main", ["a.one", "b.two"]);

        var saved = store.Save(profile, overwrite: false);

        saved.Path.Should().EndWith(Path.Combine("profiles", "main.json"));
        store.List().Should().ContainSingle().Which.Profile.Name.Should().Be("main");
        store.Load("main")!.Profile.ActiveMods.Should().Equal("a.one", "b.two");
        store.Delete("main").Should().BeTrue();
        store.List().Should().BeEmpty();
    }

    [Fact]
    public void RefusesToOverwriteUnlessExplicitlyAllowed()
    {
        var store = new RimWorldProfileStore(_tree.Combine("profiles"), new TestJournal());
        store.Save(Profile("main", ["a.one"]), overwrite: false);

        var save = () => store.Save(Profile("main", ["b.two"]), overwrite: false);

        save.Should().Throw<InvalidOperationException>().WithMessage("*--overwrite*");
        store.Save(Profile("main", ["b.two"]), overwrite: true);
        store.Load("main")!.Profile.ActiveMods.Should().Equal("b.two");
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("")]
    public void RejectsTraversalAndSeparatorNames(string name)
    {
        var store = new RimWorldProfileStore(_tree.Combine("profiles"), new TestJournal());
        store.List().Should().BeEmpty();
        var save = () => store.Save(Profile(name, ["a.one"]), overwrite: true);

        save.Should().Throw<InvalidOperationException>();
        var load = () => store.Load(name);

        load.Should().Throw<InvalidOperationException>();
        Directory.Exists(_tree.Combine("profiles")).Should().BeFalse();
    }

    [Fact]
    public void ExportsAndImportsProfilesWithoutLosingTheName()
    {
        var store = new RimWorldProfileStore(_tree.Combine("profiles"), new TestJournal());
        store.Save(Profile("source", ["a.one", "b.two"]), overwrite: false);
        var destination = _tree.Combine("exported.json");

        var exported = store.Export("source", destination);
        var imported = store.Import(destination, "copy", overwrite: false);

        exported.Path.Should().Be(Path.GetFullPath(destination));
        imported.Profile.Name.Should().Be("copy");
        imported.Profile.ActiveMods.Should().Equal("a.one", "b.two");
        store.List().Select(file => file.Profile.Name).Should().BeEquivalentTo("source", "copy");
    }

    [Fact]
    public void ExportsAndImportsModsConfigXml()
    {
        var store = new RimWorldProfileStore(_tree.Combine("profiles"), new TestJournal());
        store.Save(Profile("source", ["b.two", "a.one", "b.two"]), overwrite: false);
        var destination = _tree.Combine("ModsConfig.xml");

        var exported = store.Export("source", destination);

        exported.Path.Should().Be(Path.GetFullPath(destination));
        File.ReadAllBytes(destination)[0].Should().Be((byte)'<');
        var document = XDocument.Load(destination);
        document.Root!.Name.LocalName.Should().Be("ModsConfigData");
        document.Root.Element("version")!.Value.Should().Be("1.6");
        document.Root.Element("activeMods")!.Elements("li").Select(li => li.Value)
            .Should().Equal("b.two", "a.one", "b.two");
        document.Root.Element("knownExpansions").Should().NotBeNull();

        var named = store.Import(destination, "fromxml", overwrite: false);
        var fromStem = store.Import(destination, name: null, overwrite: false);

        named.Profile.Name.Should().Be("fromxml");
        named.Profile.GameVersion.Should().Be("1.6");
        named.Profile.ActiveMods.Should().Equal("b.two", "a.one", "b.two");
        fromStem.Profile.Name.Should().Be("ModsConfig");
        fromStem.Profile.ActiveMods.Should().Equal("b.two", "a.one", "b.two");
    }

    [Fact]
    public void WritesKnownExpansionsAsPackageIds()
    {
        var store = new RimWorldProfileStore(_tree.Combine("profiles"), new TestJournal());
        store.Save(Profile("source", ["ludeon.rimworld"]), overwrite: false);
        var destination = _tree.Combine("ModsConfig.xml");

        store.Export(
            "source",
            destination,
            ["ludeon.rimworld", "ludeon.rimworld.royalty", "ludeon.rimworld.royalty"]);

        var document = XDocument.Load(destination);
        document.Root!.Element("knownExpansions")!
            .Elements("li")
            .Select(element => element.Value)
            .Should().Equal("ludeon.rimworld", "ludeon.rimworld.royalty");
    }

    [Fact]
    public void ReadsModsConfigWithoutActiveModsAsAnEmptyList()
    {
        var path = _tree.Write(
            "Config/ModsConfig.xml",
            "<ModsConfigData><version>1.7.2</version></ModsConfigData>");

        var profile = RimWorldProfileStore.ReadExternal(path);

        profile.Name.Should().Be("ModsConfig");
        profile.GameVersion.Should().Be("1.7");
        profile.ActiveMods.Should().BeEmpty();
    }

    [Fact]
    public void DetectsModsConfigXmlByItsFirstByte()
    {
        var path = _tree.Write(
            "loadorder",
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><ModsConfigData>"
            + "<version>1.6.4633 rev1270</version><activeMods><li>a.one</li></activeMods>"
            + "</ModsConfigData>");

        var profile = RimWorldProfileStore.ReadExternal(path);

        profile.GameVersion.Should().Be("1.6");
        profile.ActiveMods.Should().Equal("a.one");
    }

    [Theory]
    [InlineData("<ModsConfigData><version>1.6")]
    [InlineData("<NotModsConfig />")]
    public void RefusesMalformedModsConfigXmlWithoutWriting(string xml)
    {
        var store = new RimWorldProfileStore(_tree.Combine("profiles"), new TestJournal());
        var path = _tree.Write("broken.xml", xml);

        var import = () => store.Import(path, "broken", overwrite: false);

        import.Should().Throw<InvalidOperationException>().WithMessage("*ModsConfig.xml*");
        store.List().Should().BeEmpty();
        Directory.Exists(_tree.Combine("profiles")).Should().BeFalse();
    }

    [Fact]
    public void RefusesAProfileSchemaNewerThanThisBuild()
    {
        var path = _tree.Write(
            "future.json",
            """
            {
              "schemaVersion": 99,
              "name": "future",
              "gameVersion": "1.7",
              "savedAt": "2026-01-01T00:00:00+00:00",
              "activeMods": ["a.one"]
            }
            """);

        var import = () => RimWorldProfileStore.ReadExternal(path);

        import.Should().Throw<InvalidOperationException>().WithMessage("*newer*");
    }

    private static RimWorldProfile Profile(string name, IReadOnlyList<string> active) =>
        new(
            RimWorldProfile.CurrentSchemaVersion,
            name,
            "1.6",
            DateTimeOffset.UtcNow,
            active);
}
