using FluentAssertions;
using Re.Steam;

namespace Re.Eco.RimWorld.Tests;

/// <summary>About parsing must tolerate optional and unknown elements, while one invalid package id
/// or unreadable file is reported without hiding the other mods.</summary>
public sealed class RimWorldAboutTests : IDisposable
{
    private readonly TestTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public void ParsesEveryOrderingAndCompatibilityField()
    {
        var mod = _tree.CreateMod(
            _tree.CreateGame(),
            "Alpha",
            "author.alpha",
            name: "Alpha Mod",
            supported: ["1.5", "1.6"],
            dependencies: ["brrainz.harmony"],
            loadAfter: ["a.before"],
            loadBefore: ["z.after"],
            forceLoadAfter: ["c.forced"],
            forceLoadBefore: ["d.forced"],
            incompatible: ["e.enemy"]);

        var parsed = RimWorldAboutReader.Read(mod);

        parsed.Issue.Should().BeNull();
        var about = parsed.About!;
        about.Name.Should().Be("Alpha Mod");
        about.Author.Should().Be("Test Author");
        about.PackageId.Should().Be("author.alpha");
        about.ModVersion.Should().Be("1.0");
        about.SupportedVersions.Should().Equal("1.5", "1.6");
        about.Dependencies.Should().Equal("brrainz.harmony");
        about.LoadAfter.Should().Equal("a.before");
        about.LoadBefore.Should().Equal("z.after");
        about.ForceLoadAfter.Should().Equal("c.forced");
        about.ForceLoadBefore.Should().Equal("d.forced");
        about.IncompatibleWith.Should().Equal("e.enemy");
    }

    [Fact]
    public void RejectsAPackageIdWithoutANamespaceDot()
    {
        var mod = _tree.CreateMod(_tree.CreateGame(), "Bad", "NoDot");

        var parsed = RimWorldAboutReader.Read(mod);

        parsed.About.Should().BeNull();
        parsed.Issue!.Code.Should().Be(RimWorldDiagnosticCodes.InvalidPackageId);
        parsed.Issue.Paths.Should().ContainSingle().Which.Should().EndWith("About.xml");
    }

    [Fact]
    public void ReportsUnreadableXmlAsATypedIssue()
    {
        var game = _tree.CreateGame();
        var root = Path.Combine(game, "Mods", "Broken");
        Directory.CreateDirectory(Path.Combine(root, "About"));
        File.WriteAllText(
            Path.Combine(root, "About", "About.xml"),
            "<ModMetaData><name>Broken");

        var parsed = RimWorldAboutReader.Read(root);

        parsed.Issue!.Code.Should().Be(RimWorldDiagnosticCodes.UnreadableAbout);
        parsed.Issue.Message.Should().Contain("Cannot read");
    }

    [Fact]
    public void ReportsAModDirectoryWithNoAboutFile()
    {
        var game = _tree.CreateGame();
        Directory.CreateDirectory(Path.Combine(game, "Mods", "NoAbout"));

        var catalog = RimWorldModCatalog.Scan(game);

        catalog.Issues.Should().ContainSingle(issue =>
            issue.Code == RimWorldDiagnosticCodes.MissingAbout);
    }

    [Fact]
    public void FindsNestedAuthorFoldersAndLocalOfficialContent()
    {
        var game = _tree.CreateGame();
        _tree.CreateOfficial(game, "Royalty", "ludeon.rimworld.royalty");
        var nested = Path.Combine(game, "Mods", "SomeAuthor", "NestedMod");
        Directory.CreateDirectory(Path.Combine(nested, "About"));
        File.WriteAllText(
            Path.Combine(nested, "About", "About.xml"),
            TestTree.AboutXml("author.nested", "Nested Mod"));

        var catalog = RimWorldModCatalog.Scan(game);

        catalog.Mods.Select(mod => mod.PackageId).Should().BeEquivalentTo(
            "ludeon.rimworld", "ludeon.rimworld.royalty", "author.nested");
        catalog.Mods.Select(mod => mod.Source).Should().Contain(RimWorldModSource.Official);
        catalog.Mods.Single(mod => mod.PackageId == "author.nested").Path
            .Should().Be(Path.GetFullPath(nested));
    }

    [Fact]
    public void DetectsDuplicatePackageIdsAcrossSourcesWithBothPaths()
    {
        var game = _tree.CreateGame();
        var local = _tree.CreateMod(game, "Dupe", "ludeon.rimworld");

        var catalog = RimWorldModCatalog.Scan(game);

        var duplicate = catalog.Duplicates.Should().ContainSingle().Subject;
        duplicate.PackageId.Should().Be("ludeon.rimworld");
        duplicate.Paths.Should().HaveCount(2);
        duplicate.Paths.Should().Contain(Path.GetFullPath(local));
        duplicate.Paths.Should().Contain(Path.GetFullPath(
            Path.Combine(game, "Data", "Core")));
        catalog.Issues.Should().Contain(issue =>
            issue.Code == RimWorldDiagnosticCodes.DuplicatePackageId);
    }

    [Fact]
    public void ReadsWorkshopItemsAndReportsDuplicatesWithALocalCopy()
    {
        var game = _tree.CreateGame();
        var local = _tree.CreateMod(game, "Local", "author.shared");
        var steamRoot = _tree.Combine("steam");
        _tree.Write("steam/steamapps/appmanifest_294100.acf", """
            "AppState"
            {
                "appid" "294100"
                "name" "RimWorld"
                "StateFlags" "4"
                "installdir" "RimWorld"
                "buildid" "123"
            }
            """);
        var item = _tree.Combine("steam", "steamapps", "workshop", "content", "294100", "999");
        Directory.CreateDirectory(Path.Combine(item, "About"));
        File.WriteAllText(
            Path.Combine(item, "About", "About.xml"),
            TestTree.AboutXml("author.shared", "Workshop Copy"));
        File.WriteAllText(Path.Combine(item, "PublishedFileId.txt"), "999");
        var steam = SteamEnvironment.Discover(
            [RimWorldDiscovery.SteamAppId],
            new SteamDiscoveryOptions(Root: steamRoot, Home: _tree.Root));

        var catalog = RimWorldModCatalog.Scan(game, steam);

        var workshop = catalog.Mods.Single(mod => mod.Source == RimWorldModSource.Workshop);
        workshop.PublishedFileId.Should().Be(999);
        workshop.Path.Should().Be(Path.GetFullPath(item));
        var duplicate = catalog.Duplicates.Should().ContainSingle().Subject;
        duplicate.Paths.Should().Contain(Path.GetFullPath(local));
        duplicate.Paths.Should().Contain(Path.GetFullPath(item));
    }

    [Fact]
    public void MarksActiveIdsCaseInsensitivelyButKeepsCanonicalSpelling()
    {
        var game = _tree.CreateGame();
        _tree.CreateMod(game, "Mixed", "Author.MixedCase");
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(config, ["author.mixedcase"]);

        var catalog = RimWorldModCatalog.Scan(game, null, ["author.mixedcase"]);

        catalog.Mods.Single(mod => mod.PackageId == "Author.MixedCase")
            .Active.Should().BeTrue();
    }
}
