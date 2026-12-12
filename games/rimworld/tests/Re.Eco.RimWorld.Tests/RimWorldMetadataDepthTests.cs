using FluentAssertions;

namespace Re.Eco.RimWorld.Tests;

/// <summary>RimWorld 1.6/1.7 metadata and rule-file depth: dependency alternatives, Workshop links,
/// per-version lists, LoadFolders selection and the RimPy/RimSort community-rules shape.</summary>
public sealed class RimWorldMetadataDepthTests : IDisposable
{
    private readonly TestTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public void ReadsDependencyAlternativesWorkshopLinksAndAuthors()
    {
        var game = _tree.CreateGame();
        var root = _tree.CreateMod(game, "Alpha", "author.alpha");
        File.WriteAllText(
            Path.Combine(root, "About", "About.xml"),
            """
            <ModMetaData>
              <name>Alpha</name>
              <author>Alice, Bob</author>
              <packageId>author.alpha</packageId>
              <url>https://example/alpha</url>
              <description>A test mod.</description>
              <modDependencies>
                <li>
                  <packageId>dep.primary</packageId>
                  <displayName>Primary Dependency</displayName>
                  <steamWorkshopUrl>steam://url/CommunityFilePage/2557224146</steamWorkshopUrl>
                  <alternativePackageIds><li>dep.alternative</li></alternativePackageIds>
                </li>
              </modDependencies>
            </ModMetaData>
            """);

        var parsed = RimWorldAboutReader.Read(root);

        parsed.Issue.Should().BeNull();
        var about = parsed.About!;
        about.Authors.Should().Equal("Alice", "Bob");
        about.Url.Should().Be("https://example/alpha");
        about.Description.Should().Be("A test mod.");
        var dependency = about.DependencyDetails.Should().ContainSingle().Subject;
        dependency.PackageId.Should().Be("dep.primary");
        dependency.DisplayName.Should().Be("Primary Dependency");
        dependency.WorkshopId.Should().Be(2557224146);
        dependency.AlternativePackageIds.Should().Equal("dep.alternative");
        dependency.IsSatisfiedBy("DEP.ALTERNATIVE").Should().BeTrue();
        about.Dependencies.Should().Equal("dep.primary");
    }

    [Fact]
    public void VersionSpecificListsOverrideTheBaseForThatVersion()
    {
        var game = _tree.CreateGame();
        var root = _tree.CreateMod(game, "Versioned", "author.versioned");
        File.WriteAllText(
            Path.Combine(root, "About", "About.xml"),
            """
            <ModMetaData>
              <name>Versioned</name>
              <author>Test Author</author>
              <packageId>author.versioned</packageId>
              <modDependencies>
                <li><packageId>base.dep</packageId></li>
              </modDependencies>
              <modDependenciesByVersion>
                <v1.7><li><packageId>v17.dep</packageId></li></v1.7>
              </modDependenciesByVersion>
              <loadAfter><li>base.after</li></loadAfter>
              <loadAfterByVersion>
                <v1.7><li>v17.after</li></v1.7>
              </loadAfterByVersion>
              <loadBefore><li>base.before</li></loadBefore>
              <loadBeforeByVersion>
                <v1.7><li>v17.before</li></v1.7>
              </loadBeforeByVersion>
              <incompatibleWith><li>base.enemy</li></incompatibleWith>
              <incompatibleWithByVersion>
                <v1.7><li>v17.enemy</li></v1.7>
              </incompatibleWithByVersion>
            </ModMetaData>
            """);

        var v17 = RimWorldAboutReader.Read(root, "1.7").About!;
        var v16 = RimWorldAboutReader.Read(root, "1.6").About!;

        v17.Dependencies.Should().Equal("v17.dep");
        v17.LoadAfter.Should().Equal("v17.after");
        v17.LoadBefore.Should().Equal("v17.before");
        v17.IncompatibleWith.Should().Equal("v17.enemy");
        v16.Dependencies.Should().Equal("base.dep");
        v16.LoadAfter.Should().Equal("base.after");
        v16.LoadBefore.Should().Equal("base.before");
        v16.IncompatibleWith.Should().Equal("base.enemy");
    }

    [Fact]
    public void ParsesTheCommunityRulesShapeAndMergesUserRules()
    {
        const string community = """
            {
              "timestamp": 1789239946,
              "rules": {
                "krkr.rocketman": {
                  "loadAfter": {
                    "chaeren.sizedapparel": { "name": ["Sized Apparel"], "comment": ["keep last"] }
                  },
                  "loadBottom": { "comment": "always last", "value": true }
                },
                "imranfish.xmlextensions": {
                  "loadTop": { "value": true },
                  "loadBefore": { "unlimitedhugs.hugslib": { "name": ["HugsLib"] } }
                }
              }
            }
            """;
        const string user = """
            {
              "rules": {
                "krkr.rocketman": {
                  "loadAfter": { "user.custom": { "name": ["Custom"] } }
                },
                "my.framework": { "isFramework": true },
                "my.enemy": { "incompatibleWith": { "other.mod": {} } }
              }
            }
            """;

        var merged = RimWorldRules.Merge([
            RimWorldRules.Parse(community),
            RimWorldRules.Parse(user),
        ]);

        merged.Count.Should().Be(4);
        var rocket = merged.Find("KRKR.ROCKETMAN")!;
        rocket.LoadAfter.Should().BeEquivalentTo("chaeren.sizedapparel", "user.custom");
        rocket.LoadBottom.Should().BeTrue();
        rocket.Comment.Should().Be("always last");
        merged.Find("imranfish.xmlextensions")!.LoadTop.Should().BeTrue();
        merged.Find("my.framework")!.IsFramework.Should().BeTrue();
        merged.Find("my.enemy")!.IncompatibleWith.Should().Equal("other.mod");
    }

    [Fact]
    public void ReadsLoadFoldersForTheVersionAndEvaluatesConditions()
    {
        var game = _tree.CreateGame();
        var root = _tree.CreateMod(game, "Foldered", "author.foldered");
        Directory.CreateDirectory(Path.Combine(root, "1.7"));
        Directory.CreateDirectory(Path.Combine(root, "1.6"));
        Directory.CreateDirectory(Path.Combine(root, "Odyssey"));
        File.WriteAllText(
            Path.Combine(root, "LoadFolders.xml"),
            """
            <loadFolders>
              <v1.6>
                <li>/</li>
                <li>1.6</li>
              </v1.6>
              <v1.7>
                <li>/</li>
                <li>1.7</li>
                <li IfModActive="ludeon.rimworld.odyssey">Odyssey</li>
                <li IfModNotActive="ludeon.rimworld.odyssey">Missing</li>
              </v1.7>
            </loadFolders>
            """);

        var withOdyssey = RimWorldLoadFolders.Read(
            root, "1.7", ["ludeon.rimworld.odyssey"]);
        var withoutOdyssey = RimWorldLoadFolders.Read(root, "1.7", []);
        var old = RimWorldLoadFolders.Read(root, "1.6", []);

        withOdyssey.MatchedVersion.Should().BeTrue();
        withOdyssey.Folders.Should().Equal("/", "1.7", "Odyssey");
        withOdyssey.MissingFolders.Should().BeEmpty();
        withoutOdyssey.Folders.Should().Equal("/", "1.7", "Missing");
        withoutOdyssey.MissingFolders.Should().Equal("Missing");
        old.Folders.Should().Equal("/", "1.6");
    }

    [Fact]
    public void ReportsALoadFoldersFileWithNoEntryForTheRunningVersion()
    {
        var game = _tree.CreateGame();
        var root = _tree.CreateMod(game, "OldFolders", "author.oldfolders");
        File.WriteAllText(
            Path.Combine(root, "LoadFolders.xml"),
            "<loadFolders><v1.5><li>1.5</li></v1.5></loadFolders>");

        var result = RimWorldLoadFolders.Read(root, "1.7", []);

        result.HasFile.Should().BeTrue();
        result.MatchedVersion.Should().BeFalse();
        result.Folders.Should().BeEmpty();
    }
}
