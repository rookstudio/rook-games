using System.IO.Compression;
using System.Text;
using FluentAssertions;

namespace Re.Eco.Hytale.Tests.Catalog;

public sealed class HytaleGameVersionTests
{
    [Fact]
    public void DetectsTheServerManifestVersion()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, _, instance) = TestTree.Instance(root);
            var server = Path.Combine(instance.GameDirectory, "Server");
            Directory.CreateDirectory(server);
            using (var archive = ZipFile.Open(
                Path.Combine(server, "HytaleServer.jar"), ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(
                    archive.CreateEntry("META-INF/MANIFEST.MF").Open(), Encoding.UTF8);
                writer.Write("Manifest-Version: 1.0\r\nImplementation-Version: 0.7.3\r\n");
            }

            HytaleGameVersion.Detect(instance).Should().Be("0.7.3");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void FallsBackToVersionNameThenBuild()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, _, instance) = TestTree.Instance(root);
            var named = instance with { VersionName = "0.8.1" };
            HytaleGameVersion.Detect(named).Should().Be("0.8.1");
            var built = instance with { VersionName = null, Build = "72" };
            HytaleGameVersion.Detect(built).Should().Be("72");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ComparesOnlyTheMajorMinorLine()
    {
        HytaleGameVersion.Evaluate("0.7.3", ["0.7.1"]).Should()
            .Be(HytaleCompatibility.Compatible);
        HytaleGameVersion.Evaluate("0.7.3", ["0.8.0"]).Should()
            .Be(HytaleCompatibility.Incompatible);
        HytaleGameVersion.Evaluate("0.7.3", []).Should()
            .Be(HytaleCompatibility.Compatible);
        HytaleGameVersion.Evaluate(null, ["0.7.1"]).Should()
            .Be(HytaleCompatibility.Unknown);
        HytaleGameVersion.Evaluate("dev", ["0.7.1"]).Should()
            .Be(HytaleCompatibility.Unknown);
        HytaleGameVersion.Evaluate("0.7.3", ["dev"]).Should()
            .Be(HytaleCompatibility.Unknown);
        HytaleGameVersion.Evaluate("2026.09.08-e1d69dd", ["2026.09.01"]).Should()
            .Be(HytaleCompatibility.Compatible);
    }
}

public sealed class HytaleModResolverTests
{
    [Fact]
    public async Task ResolvesRequiredClosureDependenciesFirstAndWarnsAboutTheRest()
    {
        var handler = new FakeHandler(request =>
        {
            var id = request.RequestUri!.AbsolutePath["/projects/".Length..];
            return CatalogFixtures.Json(id switch
            {
                "alpha" => CatalogFixtures.Project(
                    "alpha",
                    "Alpha",
                    CatalogFixtures.File(
                        "a1",
                        "1.0",
                        "alpha.jar",
                        10,
                        dependencies: "["
                            + CatalogFixtures.Dependency("beta")
                            + ","
                            + CatalogFixtures.Dependency("optional", "optional")
                            + ","
                            + CatalogFixtures.Dependency("embedded", "embedded")
                            + "]")),
                "beta" => CatalogFixtures.Project(
                    "beta",
                    "Beta",
                    CatalogFixtures.File(
                        "b1",
                        "1.0",
                        "beta.jar",
                        10,
                        dependencies: "[" + CatalogFixtures.Dependency("gamma") + "]")),
                "gamma" => CatalogFixtures.Project(
                    "gamma",
                    "Gamma",
                    CatalogFixtures.File("g1", "1.0", "gamma.jar", 10)),
                _ => throw new InvalidOperationException(id),
            });
        });
        using var http = new HttpClient(handler);
        var resolver = new HytaleModResolver(new HytaleCatalogClient(http));

        var plan = await resolver.ResolveAsync(
            "0.7.3",
            [new HytaleModSelection("modifold", "alpha")]);

        plan.CanApply.Should().BeTrue();
        plan.Packages.Select(package => package.Project.Id).Should()
            .Equal("gamma", "beta", "alpha");
        plan.Warnings.Should().Contain(warning => warning.Contains("optional dependency"));
        plan.Warnings.Should().Contain(warning => warning.Contains("embeds"));
    }

    [Fact]
    public async Task RefusesACycle()
    {
        var handler = new FakeHandler(request =>
        {
            var id = request.RequestUri!.AbsolutePath["/projects/".Length..];
            return CatalogFixtures.Json(id switch
            {
                "alpha" => CatalogFixtures.Project(
                    "alpha",
                    "Alpha",
                    CatalogFixtures.File(
                        "a1",
                        "1.0",
                        "alpha.jar",
                        10,
                        dependencies: "[" + CatalogFixtures.Dependency("beta") + "]")),
                "beta" => CatalogFixtures.Project(
                    "beta",
                    "Beta",
                    CatalogFixtures.File(
                        "b1",
                        "1.0",
                        "beta.jar",
                        10,
                        dependencies: "[" + CatalogFixtures.Dependency("alpha") + "]")),
                _ => throw new InvalidOperationException(id),
            });
        });
        using var http = new HttpClient(handler);
        var resolver = new HytaleModResolver(new HytaleCatalogClient(http));

        var plan = await resolver.ResolveAsync(
            "0.7.3",
            [new HytaleModSelection("modifold", "alpha")]);

        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().Contain(conflict => conflict.Kind == "cycle");
    }

    [Fact]
    public async Task RefusesTwoDifferentPinsForOneProject()
    {
        var handler = new FakeHandler(request =>
        {
            var id = request.RequestUri!.AbsolutePath["/projects/".Length..];
            return CatalogFixtures.Json(id switch
            {
                "alpha" => CatalogFixtures.Project(
                    "alpha",
                    "Alpha",
                    CatalogFixtures.File(
                        "a1",
                        "1.0",
                        "alpha.jar",
                        10,
                        dependencies: "[" + CatalogFixtures.Dependency("beta", versionId: "b2") + "]")),
                "beta" => CatalogFixtures.Project(
                    "beta",
                    "Beta",
                    CatalogFixtures.File("b1", "1.0", "beta-1.jar", 10)
                        + ","
                        + CatalogFixtures.File("b2", "2.0", "beta-2.jar", 10)),
                _ => throw new InvalidOperationException(id),
            });
        });
        using var http = new HttpClient(handler);
        var resolver = new HytaleModResolver(new HytaleCatalogClient(http));

        var plan = await resolver.ResolveAsync(
            "0.7.3",
            [
                new HytaleModSelection("modifold", "alpha"),
                new HytaleModSelection("modifold", "beta", "b1"),
            ]);

        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().Contain(conflict => conflict.Kind == "conflict");
    }

    [Fact]
    public async Task RefusesIncompatibleRelationsAndChoosesACompatibleFile()
    {
        var handler = new FakeHandler(request =>
        {
            var id = request.RequestUri!.AbsolutePath["/projects/".Length..];
            return CatalogFixtures.Json(id switch
            {
                "alpha" => CatalogFixtures.Project(
                    "alpha",
                    "Alpha",
                    CatalogFixtures.File("new", "2.0", "alpha.jar", 10,
                        gameVersions: "[\"0.8.0\"]")
                        + ","
                        + CatalogFixtures.File("old", "1.0", "alpha.jar", 10,
                            gameVersions: "[\"0.7.1\"]"),
                    gameVersions: "[\"0.8.0\",\"0.7.1\"]"),
                "beta" => CatalogFixtures.Project(
                    "beta",
                    "Beta",
                    CatalogFixtures.File(
                        "b1",
                        "1.0",
                        "beta.jar",
                        10,
                        dependencies: "[" + CatalogFixtures.Dependency("alpha", "incompatible") + "]")),
                _ => throw new InvalidOperationException(id),
            });
        });
        using var http = new HttpClient(handler);
        var resolver = new HytaleModResolver(new HytaleCatalogClient(http));

        var alpha = await resolver.ResolveAsync(
            "0.7.3",
            [new HytaleModSelection("modifold", "alpha")]);
        alpha.CanApply.Should().BeTrue();
        alpha.Packages.Should().ContainSingle().Which.File.Id.Should().Be("old");

        var beta = await resolver.ResolveAsync(
            "0.7.3",
            [new HytaleModSelection("modifold", "beta")]);
        beta.CanApply.Should().BeTrue(
            "an incompatible target that is neither installed nor selected is only a warning");
        beta.Warnings.Should().Contain(warning => warning.Contains("incompatibility"));

        var together = await resolver.ResolveAsync(
            "0.7.3",
            [new HytaleModSelection("modifold", "beta"),
                new HytaleModSelection("modifold", "alpha")]);
        together.CanApply.Should().BeFalse();
        together.Conflicts.Should().Contain(conflict => conflict.Kind == "incompatible");
    }

    [Fact]
    public async Task AnUnknownInstanceVersionDoesNotRefuse()
    {
        var handler = new FakeHandler(_ => CatalogFixtures.Json(CatalogFixtures.Project(
            "alpha",
            "Alpha",
            CatalogFixtures.File("a1", "1.0", "alpha.jar", 10,
                gameVersions: "[\"0.9.0\"]"))));
        using var http = new HttpClient(handler);
        var resolver = new HytaleModResolver(new HytaleCatalogClient(http));

        var plan = await resolver.ResolveAsync(
            null,
            [new HytaleModSelection("modifold", "alpha")]);

        plan.CanApply.Should().BeTrue();
    }

    [Fact]
    public void SelectSkipsFilesWithoutADownloadUrl()
    {
        static HytaleCatalogFile Candidate(string id, string version, DateTimeOffset created, string? url) =>
            new(id, version, url, id + ".jar", 10, created, "release", ["0.7.3"], 0, []);

        var project = new HytaleCatalogProject(
            HytaleCatalogSources.Modifold,
            "alpha",
            "alpha",
            "Alpha",
            "summary",
            null,
            0,
            null,
            [],
            ["0.7.3"],
            null,
            null,
            [],
            [
                Candidate("new", "2.0", new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), null),
                Candidate("old", "1.0", new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero),
                    "https://cdn.modifold.com/alpha.jar"),
            ]);

        var selected = HytaleModResolver.Select(project, "0.7.3", null);
        selected.Should().NotBeNull();
        selected!.Id.Should().Be("old");

        HytaleModResolver.Select(project, "0.7.3", "new").Should().BeNull();
    }
}
