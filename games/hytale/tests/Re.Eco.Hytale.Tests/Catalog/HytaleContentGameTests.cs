using FluentAssertions;
using Re.Eco.Hytale;
using Re.Eco.Hytale.Tests.Catalog;
using Re.Module.Hytale;
using Re.Product;

namespace Re.Eco.Hytale.Tests.Catalog;

/// <summary>The game-level content query must carry source, page and the instance's version to the
/// provider, then filter results the provider did not filter itself.</summary>
public sealed class HytaleContentGameTests
{
    [Fact]
    public async Task SearchPassesPageAndFiltersIncompatibleGameVersions()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = RuntimeTestSupport.Game(root);
            var handler = new FakeHandler(request =>
            {
                request.RequestUri!.AbsolutePath.Should().Be("/projects");
                request.RequestUri.Query.Should().Contain("page=2").And.Contain("limit=5");
                return CatalogFixtures.Json($$"""
                {
                  "projects": [
                    {{CatalogFixtures.Project(
                        "alpha", "Alpha",
                        CatalogFixtures.File("f1", "1.0.0", "alpha.jar", 10),
                        gameVersions: "[\"2026.9\"]")}},
                    {{CatalogFixtures.Project(
                        "beta", "Beta",
                        CatalogFixtures.File("f2", "1.0.0", "beta.jar", 10),
                        gameVersions: "[\"0.7.3\"]")}}
                  ],
                  "pagination": {"current_page": 2, "total_pages": 2}
                }
                """);
            });
            using var http = new HttpClient(handler);
            var catalog = new HytaleCatalogClient(http);
            var content = new HytaleContentGame(
                game,
                new HytaleModsService(game, catalog),
                catalog);

            var packages = await content.SearchAsync(new ContentQuery(
                instance.Id, "voice", Limit: 5)
            {
                Source = "modifold",
                Page = 2,
            });

            packages.Should().ContainSingle(package => package.Id == "modifold:alpha");
            packages[0].Facts["page"].Should().Be("2");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task UnknownSourceIsATypedRefusal()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = RuntimeTestSupport.Game(root);
            using var http = new HttpClient(new UnexpectedHandler());
            var catalog = new HytaleCatalogClient(http);
            var content = new HytaleContentGame(
                game,
                new HytaleModsService(game, catalog),
                catalog);

            var search = () => content.SearchAsync(new ContentQuery(instance.Id)
            {
                Source = "not-a-catalog",
            });

            var error = await search.Should().ThrowAsync<ContentCapabilityException>();
            error.Which.Code.Should().Be(ContentErrorCodes.Unresolvable);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyInstallsTheResolvedClosureOnce()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var bytes = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            var sha = CatalogFixtures.Sha256(bytes);
            var handler = CatalogFixtures.HandlerWithProject(
                "alpha",
                "Alpha",
                ("a1", "1.0", "alpha.jar", bytes, sha));
            using var http = new HttpClient(handler);
            var catalog = new HytaleCatalogClient(http);
            var content = new HytaleContentGame(
                game,
                new HytaleModsService(game, catalog),
                catalog);
            var progress = new CaptureProgress();

            var result = await content.ApplyAsync(
                new ContentApplyRequest(
                    instance.Id,
                    [new ContentSelection("modifold:alpha")],
                    AllowDownload: true,
                    Confirmed: true),
                progress);

            result.Applied.Should().BeTrue();
            var package = result.Packages.Should().ContainSingle().Subject;
            package.Id.Should().Be("modifold:alpha");
            package.Version.Should().Be("1.0");
            package.Facts["fileId"].Should().Be("a1");
            package.Facts["author"].Should().Be("maker");
            package.Facts["releaseType"].Should().Be("release");
            result.NextCommand.Should().NotBeNull();
            result.NextCommand!.ToCommandLine().Should().Be("rl hytale mods list");
            progress.Values.Should().Contain(value =>
                value.Stage == ContentApplyStages.Download
                && value.Done == 1
                && value.Total == 1);
            progress.Values.Should().Contain(value =>
                value.Stage == ContentApplyStages.Write
                && value.Done == 1
                && value.Total == 1);
            File.Exists(Path.Combine(
                HytaleLayout.Mods(instance.UserDataDirectory), "alpha.jar")).Should().BeTrue();
            progress.Values.Should().Contain(entry => entry.Stage == ContentApplyStages.Complete);
            handler.Calls.Should().BeGreaterThan(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyRefusesWithoutConsentBeforeAnyEffect()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var handler = new FakeHandler(_ => CatalogFixtures.Missing());
            using var http = new HttpClient(handler);
            var catalog = new HytaleCatalogClient(http);
            var content = new HytaleContentGame(
                game,
                new HytaleModsService(game, catalog),
                catalog);

            var noConfirmation = () => content.ApplyAsync(
                new ContentApplyRequest(
                    instance.Id,
                    [new ContentSelection("modifold:alpha")],
                    AllowDownload: true),
                progress: null);
            var refused = await noConfirmation.Should()
                .ThrowAsync<ContentCapabilityException>();
            refused.Which.Code.Should().Be(ContentErrorCodes.ConsentRequired);

            var noDownload = () => content.ApplyAsync(
                new ContentApplyRequest(
                    instance.Id,
                    [new ContentSelection("modifold:alpha")],
                    Confirmed: true),
                progress: null);
            var network = await noDownload.Should()
                .ThrowAsync<ContentCapabilityException>();
            network.Which.Code.Should().Be(ContentErrorCodes.DownloadNotAllowed);
            handler.Calls.Should().Be(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DependencyKindsReachTheNeutralPackage()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = RuntimeTestSupport.Game(root);
            var handler = new FakeHandler(request =>
            {
                request.RequestUri!.AbsolutePath.Should().Be("/projects");
                var file = CatalogFixtures.File(
                    "f1", "1.0.0", "alpha.jar", 10,
                    dependencies: "["
                        + CatalogFixtures.Dependency("beta")
                        + ","
                        + CatalogFixtures.Dependency("gamma", "optional")
                        + "]");
                return CatalogFixtures.Json($$"""
                {
                  "projects": [{{CatalogFixtures.Project(
                      "alpha", "Alpha", file, gameVersions: "[\"2026.9\"]")}}]
                }
                """);
            });
            using var http = new HttpClient(handler);
            var catalog = new HytaleCatalogClient(http);
            var content = new HytaleContentGame(
                game,
                new HytaleModsService(game, catalog),
                catalog);

            var packages = await content.SearchAsync(
                new ContentQuery(instance.Id, "alpha", Limit: 10));

            var dependencies = packages.Should().ContainSingle().Subject.Dependencies;
            dependencies.Should().HaveCount(2);
            dependencies[0].Id.Should().Be("modifold:beta");
            dependencies[0].Kind.Should().Be("required");
            dependencies[1].Id.Should().Be("modifold:gamma");
            dependencies[1].Kind.Should().Be("optional");
            dependencies[1].Required.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class CaptureProgress : IProgress<ContentApplyProgress>
    {
        public List<ContentApplyProgress> Values { get; } = [];

        public void Report(ContentApplyProgress value) => Values.Add(value);
    }
}
