using System.Net;
using FluentAssertions;

namespace Re.Eco.Hytale.Tests.Catalog;

public sealed class HytaleModsServiceTests
{
    [Fact]
    public async Task InstallsOneBatchAndWritesTheLock()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, instance) = TestTree.Instance(root);
            var bytes = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            var sha = CatalogFixtures.Sha256(bytes);
            var handler = CatalogFixtures.HandlerWithProject(
                "alpha",
                "Alpha",
                ("a1", "1.0", "alpha.jar", bytes, sha),
                dependencies: "[]");
            using var http = new HttpClient(handler);
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));

            var result = await service.InstallAsync(
                "play",
                [new HytaleModSelection("modifold", "alpha")],
                allowDownload: true);

            var mods = HytaleLayout.Mods(instance.UserDataDirectory);
            var installed = Path.Combine(mods, "alpha.jar");
            File.Exists(installed).Should().BeTrue();
            (await File.ReadAllBytesAsync(installed)).Should().Equal(bytes);
            result.Changes.Should().ContainSingle().Which.Action.Should().Be("added");
            result.Mods.Should().ContainSingle().Which.Should().Match<HytaleInstalledMod>(mod =>
                mod.Managed
                && mod.Enabled
                && mod.Source == "modifold"
                && mod.FileId == "a1"
                && mod.Sha256 == sha);
            var document = new HytaleContentState(state).Read("play");
            document.Entries.Should().ContainSingle().Which.FileName.Should().Be("alpha.jar");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesWithoutConsentBeforeAnyNetworkCall()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = TestTree.Instance(root);
            var handler = new FakeHandler(_ => CatalogFixtures.Missing());
            using var http = new HttpClient(handler);
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));

            var action = () => service.InstallAsync(
                "play",
                [new HytaleModSelection("modifold", "alpha")],
                allowDownload: false);

            var exception = await action.Should().ThrowAsync<HytaleException>();
            exception.Which.Message.Should().Contain("--allow-download");
            handler.Calls.Should().Be(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AChecksumMismatchLeavesNoFileAndNoLock()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, instance) = TestTree.Instance(root);
            var bytes = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            var handler = CatalogFixtures.HandlerWithProject(
                "alpha",
                "Alpha",
                ("a1", "1.0", "alpha.jar", bytes, "bad-digest"),
                dependencies: "[]");
            using var http = new HttpClient(handler);
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));

            var action = () => service.InstallAsync(
                "play",
                [new HytaleModSelection("modifold", "alpha")],
                allowDownload: true);

            var exception = await action.Should().ThrowAsync<HytaleException>();
            exception.Which.Message.Should().Contain("SHA-256");
            var mods = HytaleLayout.Mods(instance.UserDataDirectory);
            Directory.EnumerateFiles(mods).Should().BeEmpty();
            new HytaleContentState(state).Read("play").Entries.Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ObservedDownloadRecordsTheHashWhenTheCatalogOmitsIt()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, _) = TestTree.Instance(root);
            var bytes = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            var handler = CatalogFixtures.HandlerWithProject(
                "alpha",
                "Alpha",
                ("a1", "1.0", "alpha.jar", bytes, null!),
                dependencies: "[]");
            using var http = new HttpClient(handler);
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));

            await service.InstallAsync(
                "play",
                [new HytaleModSelection("modifold", "alpha")],
                allowDownload: true);

            var entry = new HytaleContentState(state).Read("play").Entries
                .Should().ContainSingle().Subject;
            entry.Sha256.Should().Be(CatalogFixtures.Sha256(bytes));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AnUnsafeFileNameIsRefusedBeforeDownload()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var bytes = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            var handler = CatalogFixtures.HandlerWithProject(
                "alpha",
                "Alpha",
                ("a1", "1.0", "../evil.jar", bytes, CatalogFixtures.Sha256(bytes)),
                dependencies: "[]");
            using var http = new HttpClient(handler);
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));

            var action = () => service.InstallAsync(
                "play",
                [new HytaleModSelection("modifold", "alpha")],
                allowDownload: true);

            var exception = await action.Should().ThrowAsync<HytaleException>();
            exception.Which.Message.Should().Contain("unsafe");
            Directory.EnumerateFiles(HytaleLayout.Mods(instance.UserDataDirectory))
                .Should().BeEmpty();
            handler.Urls.Should().NotContain(url => url.Contains("evil.jar"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DisablesAndRestoresTheExactFileName()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var bytes = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            var handler = CatalogFixtures.HandlerWithProject(
                "alpha",
                "Alpha",
                ("a1", "1.0", "alpha.jar", bytes, CatalogFixtures.Sha256(bytes)),
                dependencies: "[]");
            using var http = new HttpClient(handler);
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));
            await service.InstallAsync(
                "play",
                [new HytaleModSelection("modifold", "alpha")],
                allowDownload: true);
            var mods = HytaleLayout.Mods(instance.UserDataDirectory);

            var disabled = await service.SetEnabledAsync("play", "alpha.jar", false);

            disabled.Enabled.Should().BeFalse();
            disabled.FileName.Should().Be("alpha.jar");
            File.Exists(Path.Combine(mods, "alpha.jar")).Should().BeFalse();
            File.Exists(Path.Combine(mods, "alpha.disabled")).Should().BeTrue();

            var enabled = await service.SetEnabledAsync("play", "alpha.jar", true);
            enabled.Enabled.Should().BeTrue();
            File.Exists(Path.Combine(mods, "alpha.jar")).Should().BeTrue();
            File.Exists(Path.Combine(mods, "alpha.disabled")).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DisableRefusesWhenTheDisabledNameExists()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var bytes = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            var handler = CatalogFixtures.HandlerWithProject(
                "alpha",
                "Alpha",
                ("a1", "1.0", "alpha.jar", bytes, CatalogFixtures.Sha256(bytes)),
                dependencies: "[]");
            using var http = new HttpClient(handler);
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));
            await service.InstallAsync(
                "play",
                [new HytaleModSelection("modifold", "alpha")],
                allowDownload: true);
            var mods = HytaleLayout.Mods(instance.UserDataDirectory);
            await File.WriteAllTextAsync(Path.Combine(mods, "alpha.disabled"), "other");

            var action = () => service.SetEnabledAsync("play", "alpha.jar", false);

            await action.Should().ThrowAsync<HytaleException>();
            File.Exists(Path.Combine(mods, "alpha.jar")).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RemoveRefusesARequiredDependency()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var alpha = CatalogFixtures.Archive("Test", "Alpha", "1.0", ("Test:Beta", "1.0"));
            var beta = CatalogFixtures.Archive("Test", "Beta", "1.0");
            var handler = new FakeHandler(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/projects/alpha")
                {
                    return CatalogFixtures.Json(CatalogFixtures.Project(
                        "alpha",
                        "Alpha",
                        CatalogFixtures.File(
                            "a1",
                            "1.0",
                            "alpha.jar",
                            alpha.Length,
                            sha256: CatalogFixtures.Sha256(alpha),
                            dependencies: "[" + CatalogFixtures.Dependency("beta") + "]")));
                }

                if (path == "/projects/beta")
                {
                    return CatalogFixtures.Json(CatalogFixtures.Project(
                        "beta",
                        "Beta",
                        CatalogFixtures.File(
                            "b1",
                            "1.0",
                            "beta.jar",
                            beta.Length,
                            sha256: CatalogFixtures.Sha256(beta))));
                }

                return request.RequestUri.Host == "cdn.modifold.com"
                    ? CatalogFixtures.File(
                        Path.GetFileNameWithoutExtension(path) == "alpha" ? alpha : beta)
                    : CatalogFixtures.Missing();
            });
            using var http = new HttpClient(handler);
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));
            await service.InstallAsync(
                "play",
                [new HytaleModSelection("modifold", "alpha")],
                allowDownload: true);

            var refused = () => service.RemoveAsync("play", "beta.jar");
            var exception = await refused.Should().ThrowAsync<HytaleException>();
            exception.Which.Message.Should().Contain("requires");

            (await service.RemoveAsync("play", "alpha.jar")).Should().BeTrue();
            (await service.RemoveAsync("play", "beta.jar")).Should().BeTrue();
            Directory.EnumerateFiles(HytaleLayout.Mods(instance.UserDataDirectory))
                .Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task UpdatesAManagedEntryToTheNewestCompatibleFile()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, instance) = TestTree.Instance(root);
            var first = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            var second = CatalogFixtures.Archive("Test", "Alpha", "2.0");
            var handler = new FakeHandler(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/projects/alpha")
                {
                    return CatalogFixtures.Json($$"""
                    {
                      "id": "alpha",
                      "slug": "alpha",
                      "title": "Alpha",
                      "summary": "summary",
                      "downloads": 1,
                      "versions": [
                        {{CatalogFixtures.File(
                            "a1", "1.0", "alpha.jar", first.Length,
                            sha256: CatalogFixtures.Sha256(first),
                            downloadUrl: "https://cdn.modifold.com/alpha-1.jar")}},
                        {{CatalogFixtures.File(
                            "a2", "2.0", "alpha.jar", second.Length,
                            createdAt: "2026-03-01T00:00:00Z",
                            sha256: CatalogFixtures.Sha256(second),
                            downloadUrl: "https://cdn.modifold.com/alpha-2.jar")}}
                      ]
                    }
                    """);
                }

                return path == "/alpha-1.jar"
                    ? CatalogFixtures.File(first)
                    : path == "/alpha-2.jar"
                        ? CatalogFixtures.File(second)
                        : CatalogFixtures.Missing();
            });
            using var http = new HttpClient(handler);
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));
            await service.InstallAsync(
                "play",
                [new HytaleModSelection("modifold", "alpha", "a1")],
                allowDownload: true);

            var result = await service.UpdateAsync("play", allowDownload: true);

            result.Changes.Should().ContainSingle().Which.Action.Should().Be("updated");
            var file = Path.Combine(
                HytaleLayout.Mods(instance.UserDataDirectory), "alpha.jar");
            (await File.ReadAllBytesAsync(file)).Should().Equal(second);
            new HytaleContentState(state).Read("play").Entries
                .Should().ContainSingle().Which.FileId.Should().Be("a2");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PlansAnUpdateWithoutDownloadingOrWriting()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, instance) = TestTree.Instance(root);
            var first = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            using (var http = new HttpClient(CatalogFixtures.HandlerWithProject(
                       "alpha", "Alpha",
                       ("a1", "1.0", "alpha.jar", first, CatalogFixtures.Sha256(first)),
                       dependencies: "[]")))
            {
                var service = new HytaleModsService(game, new HytaleCatalogClient(http));
                await service.InstallAsync(
                    "play", [new HytaleModSelection("modifold", "alpha")], allowDownload: true);
            }

            var second = CatalogFixtures.Archive("Test", "Alpha", "2.0");
            using var published = new HttpClient(CatalogFixtures.HandlerWithProject(
                "alpha", "Alpha",
                ("a2", "2.0", "alpha.jar", second, CatalogFixtures.Sha256(second)),
                dependencies: "[]"));
            var updating = new HytaleModsService(game, new HytaleCatalogClient(published));

            var plan = await updating.PlanUpdateAsync("play");

            plan.InstanceId.Should().Be("play");
            plan.Changes.Should().ContainSingle();
            plan.Changes[0].FromFileId.Should().Be("a1");
            plan.Changes[0].ToFileId.Should().Be("a2");
            plan.Selections.Should().ContainSingle()
                .Which.FileId.Should().Be("a2");

            // The check is read-only: the installed bytes and the lock still name the old file.
            var installed = Path.Combine(
                HytaleLayout.Mods(instance.UserDataDirectory), "alpha.jar");
            (await File.ReadAllBytesAsync(installed)).Should().Equal(first);
            new HytaleContentState(state).Read("play").Entries.Should().ContainSingle()
                .Which.FileId.Should().Be("a1");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
