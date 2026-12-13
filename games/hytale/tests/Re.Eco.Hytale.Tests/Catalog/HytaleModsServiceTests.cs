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
            var reports = new List<HytaleModProgress>();
            var result = await service.InstallAsync(
                "play",
                [new HytaleModSelection("modifold", "alpha")],
                allowDownload: true,
                progress: new RecordingModProgress(reports));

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
                && mod.Sha256 == sha
                && mod.Author == "maker"
                && mod.ReleaseType == "release");
            var document = new HytaleContentState(state).Read("play");
            var entry = document.Entries.Should().ContainSingle().Subject;
            entry.FileName.Should().Be("alpha.jar");
            entry.Author.Should().Be("maker");
            entry.ReleaseType.Should().Be("release");
            var listed = new HytaleMods(game).List(instance).Should().ContainSingle().Subject;
            listed.Author.Should().Be("maker");
            listed.ReleaseType.Should().Be("release");
            reports.Should().Contain(report =>
                report.Stage == "download"
                && report.Completed == 1
                && report.Total == 1
                && report.Item == "Alpha (modifold:alpha)");
            reports.Should().Contain(report => report.Stage == "write" && report.Completed == 1);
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
    public async Task BulkToggleAndRemoveResolveSelectorsBeforeChangingAnything()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var mods = HytaleLayout.Mods(instance.UserDataDirectory);
            Directory.CreateDirectory(mods);
            await File.WriteAllBytesAsync(
                Path.Combine(mods, "alpha.jar"),
                CatalogFixtures.Archive("Test", "Alpha", "1.0", ("Test:Beta", "1.0")));
            await File.WriteAllBytesAsync(
                Path.Combine(mods, "beta.jar"),
                CatalogFixtures.Archive("Test", "Beta", "1.0"));
            var catalog = new HytaleCatalogClient(new HttpClient(
                new FakeHandler(_ => CatalogFixtures.Missing())));
            var service = new HytaleModsService(game, catalog);

            var missing = () => service.SetEnabledManyAsync("play", "missing.jar", false);
            await missing.Should().ThrowAsync<HytaleException>()
                .WithMessage("*No mod*");
            File.Exists(Path.Combine(mods, "alpha.jar")).Should().BeTrue();
            File.Exists(Path.Combine(mods, "beta.jar")).Should().BeTrue();

            var disabled = await service.SetEnabledManyAsync("play", "all", false);
            disabled.Should().OnlyContain(mod => !mod.Enabled);
            File.Exists(Path.Combine(mods, "alpha.jar.disabled")).Should().BeTrue();
            File.Exists(Path.Combine(mods, "beta.jar.disabled")).Should().BeTrue();

            var remaining = await service.RemoveManyAsync("play", "all");
            remaining.Should().BeEmpty();
            Directory.EnumerateFiles(mods).Should().BeEmpty();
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
            File.Exists(Path.Combine(mods, "alpha.jar.disabled")).Should().BeTrue();

            var enabled = await service.SetEnabledAsync("play", "alpha.jar", true);
            enabled.Enabled.Should().BeTrue();
            File.Exists(Path.Combine(mods, "alpha.jar")).Should().BeTrue();
            File.Exists(Path.Combine(mods, "alpha.jar.disabled")).Should().BeFalse();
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
            await File.WriteAllTextAsync(Path.Combine(mods, "alpha.jar.disabled"), "other");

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

    [Fact]
    public async Task ACorruptLockRefusesAMutationBeforeAnyNetworkCall()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, _) = TestTree.Instance(root);
            var lockPath = new HytaleContentState(state).PathFor("play");
            Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
            await File.WriteAllTextAsync(lockPath, "{ not json");
            var handler = new FakeHandler(_ => CatalogFixtures.Missing());
            using var http = new HttpClient(handler);
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));

            var install = () => service.InstallAsync(
                "play", [new HytaleModSelection("modifold", "alpha")], allowDownload: true);
            var exception = await install.Should().ThrowAsync<HytaleException>();

            exception.Which.Message.Should()
                .Contain(lockPath)
                .And.Contain("rl content status")
                .And.Contain("rl hytale mods list");
            handler.Calls.Should().Be(0);
            (await File.ReadAllTextAsync(lockPath)).Should().Be("{ not json");

            var toggle = () => service.SetEnabledAsync("play", "alpha.jar", false);
            await toggle.Should().ThrowAsync<HytaleException>()
                .WithMessage("*rl content status*");
            handler.Calls.Should().Be(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ADiscoveredDisabledFileEnablesBackToItsOriginalExtension()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var mods = HytaleLayout.Mods(instance.UserDataDirectory);
            Directory.CreateDirectory(mods);
            await File.WriteAllBytesAsync(
                Path.Combine(mods, "alpha.jar.disabled"),
                CatalogFixtures.Archive("Test", "Alpha", "1.0"));
            var handler = new FakeHandler(_ => throw new InvalidOperationException("network"));
            using var http = new HttpClient(handler);
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));

            var enabled = await service.SetEnabledAsync("play", "alpha.jar", true);

            enabled.Enabled.Should().BeTrue();
            enabled.FileName.Should().Be("alpha.jar");
            File.Exists(Path.Combine(mods, "alpha.jar")).Should().BeTrue();
            File.Exists(Path.Combine(mods, "alpha.jar.disabled")).Should().BeFalse();

            await service.SetEnabledAsync("play", "alpha.jar.disabled", false);
            File.Exists(Path.Combine(mods, "alpha.jar.disabled")).Should().BeTrue();
            handler.Calls.Should().Be(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ADisabledDirectoryModIsListedDisabledAndCanBeEnabled()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var mods = HytaleLayout.Mods(instance.UserDataDirectory);
            var folder = Path.Combine(mods, "Beta.disabled");
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(
                Path.Combine(folder, "manifest.json"),
                """{"Group":"Test","Name":"Beta","Version":"1.0"}""");
            using var http = new HttpClient(new FakeHandler(
                _ => throw new InvalidOperationException("network")));
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));

            var installed = service.Installed(instance);

            var beta = installed.Should().ContainSingle().Subject;
            beta.Enabled.Should().BeFalse();
            beta.FileName.Should().Be("Beta");
            beta.Managed.Should().BeFalse();

            var enabled = await service.SetEnabledAsync("play", "Beta", true);

            enabled.Enabled.Should().BeTrue();
            Directory.Exists(Path.Combine(mods, "Beta")).Should().BeTrue();
            Directory.Exists(Path.Combine(mods, "Beta.disabled")).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ADisabledDependencyIsReenabledByTheInstallPlan()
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
                            downloadUrl: "https://cdn.modifold.com/alpha.jar",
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
                            sha256: CatalogFixtures.Sha256(beta),
                            downloadUrl: "https://cdn.modifold.com/beta.jar")));
                }

                return request.RequestUri.Host == "cdn.modifold.com"
                    ? CatalogFixtures.File(path == "/alpha.jar" ? alpha : beta)
                    : CatalogFixtures.Missing();
            });
            using var http = new HttpClient(handler);
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));
            await service.InstallAsync(
                "play", [new HytaleModSelection("modifold", "beta")], allowDownload: true);
            var mods = HytaleLayout.Mods(instance.UserDataDirectory);
            await service.SetEnabledAsync("play", "beta.jar", false);
            File.Exists(Path.Combine(mods, "beta.jar.disabled")).Should().BeTrue();

            var result = await service.InstallAsync(
                "play", [new HytaleModSelection("modifold", "alpha")], allowDownload: true);

            result.Mods.Should().OnlyContain(mod => mod.Enabled);
            File.Exists(Path.Combine(mods, "beta.jar")).Should().BeTrue();
            File.Exists(Path.Combine(mods, "beta.jar.disabled")).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ARequiredDependencyThatIsOnlyDisabledBlocksWithAnEnableCommand()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var alpha = CatalogFixtures.Archive("Test", "Alpha", "1.0", ("Test:Beta", "1.0"));
            var beta = CatalogFixtures.Archive("Test", "Beta", "1.0");
            var mods = HytaleLayout.Mods(instance.UserDataDirectory);
            Directory.CreateDirectory(mods);
            await File.WriteAllBytesAsync(Path.Combine(mods, "beta.jar.disabled"), beta);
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
                            downloadUrl: "https://cdn.modifold.com/alpha.jar")));
                }

                return request.RequestUri.Host == "cdn.modifold.com"
                    ? CatalogFixtures.File(alpha)
                    : CatalogFixtures.Missing();
            });
            using var http = new HttpClient(handler);
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));

            var install = () => service.InstallAsync(
                "play", [new HytaleModSelection("modifold", "alpha")], allowDownload: true);
            var exception = await install.Should().ThrowAsync<HytaleException>();

            exception.Which.Message.Should()
                .Contain("disabled")
                .And.Contain("rl hytale mods enable beta.jar.disabled");
            File.Exists(Path.Combine(mods, "alpha.jar")).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DuplicateManifestIdsAreRefusedWithBothNames()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var alpha = CatalogFixtures.Archive("Test", "Same", "1.0");
            var beta = CatalogFixtures.Archive("Test", "Same", "1.0");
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
                            downloadUrl: "https://cdn.modifold.com/alpha.jar")));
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
                            sha256: CatalogFixtures.Sha256(beta),
                            downloadUrl: "https://cdn.modifold.com/beta.jar")));
                }

                return request.RequestUri.Host == "cdn.modifold.com"
                    ? CatalogFixtures.File(path == "/alpha.jar" ? alpha : beta)
                    : CatalogFixtures.Missing();
            });
            using var http = new HttpClient(handler);
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));

            var install = () => service.InstallAsync(
                "play",
                [
                    new HytaleModSelection("modifold", "alpha"),
                    new HytaleModSelection("modifold", "beta"),
                ],
                allowDownload: true);
            var exception = await install.Should().ThrowAsync<HytaleException>();

            exception.Which.Message.Should()
                .Contain("Test:Same")
                .And.Contain("Alpha")
                .And.Contain("Beta");
            Directory.EnumerateFiles(HytaleLayout.Mods(instance.UserDataDirectory))
                .Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AManifestIdAlreadyEnabledInTheInstanceIsRefused()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = TestTree.Instance(root);
            var alpha = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            var beta = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            var handler = new FakeHandler(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/projects/alpha")
                {
                    return CatalogFixtures.Json(CatalogFixtures.Project(
                        "alpha", "Alpha", CatalogFixtures.File(
                            "a1", "1.0", "alpha.jar", alpha.Length,
                            sha256: CatalogFixtures.Sha256(alpha),
                            downloadUrl: "https://cdn.modifold.com/alpha.jar")));
                }

                if (path == "/projects/beta")
                {
                    return CatalogFixtures.Json(CatalogFixtures.Project(
                        "beta", "Beta", CatalogFixtures.File(
                            "b1", "1.0", "beta.jar", beta.Length,
                            sha256: CatalogFixtures.Sha256(beta),
                            downloadUrl: "https://cdn.modifold.com/beta.jar")));
                }

                return request.RequestUri.Host == "cdn.modifold.com"
                    ? CatalogFixtures.File(path == "/alpha.jar" ? alpha : beta)
                    : CatalogFixtures.Missing();
            });
            using var http = new HttpClient(handler);
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));
            await service.InstallAsync(
                "play", [new HytaleModSelection("modifold", "alpha")], allowDownload: true);

            var install = () => service.InstallAsync(
                "play", [new HytaleModSelection("modifold", "beta")], allowDownload: true);
            var exception = await install.Should().ThrowAsync<HytaleException>();

            exception.Which.Message.Should()
                .Contain("Test:Alpha")
                .And.Contain("modifold:beta");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task APlanUpdateWarnsPerEntryAndStillUpdatesTheRest()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = TestTree.Instance(root);
            var alpha = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            var beta = CatalogFixtures.Archive("Test", "Beta", "1.0");
            using (var http = new HttpClient(new FakeHandler(request =>
                   {
                       var path = request.RequestUri!.AbsolutePath;
                       if (path == "/projects/alpha")
                       {
                           return CatalogFixtures.Json(CatalogFixtures.Project(
                               "alpha", "Alpha", CatalogFixtures.File(
                                   "a1", "1.0", "alpha.jar", alpha.Length,
                                   sha256: CatalogFixtures.Sha256(alpha),
                                   downloadUrl: "https://cdn.modifold.com/alpha.jar")));
                       }

                       if (path == "/projects/beta")
                       {
                           return CatalogFixtures.Json(CatalogFixtures.Project(
                               "beta", "Beta", CatalogFixtures.File(
                                   "b1", "1.0", "beta.jar", beta.Length,
                                   sha256: CatalogFixtures.Sha256(beta),
                                   downloadUrl: "https://cdn.modifold.com/beta.jar")));
                       }

                       return request.RequestUri.Host == "cdn.modifold.com"
                           ? CatalogFixtures.File(path == "/alpha.jar" ? alpha : beta)
                           : CatalogFixtures.Missing();
                   })))
            {
                var service = new HytaleModsService(game, new HytaleCatalogClient(http));
                await service.InstallAsync(
                    "play",
                    [
                        new HytaleModSelection("modifold", "alpha"),
                        new HytaleModSelection("modifold", "beta"),
                    ],
                    allowDownload: true);
            }

            var betaTwo = CatalogFixtures.Archive("Test", "Beta", "2.0");
            var published = new FakeHandler(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                return path switch
                {
                    "/projects/alpha" => CatalogFixtures.Json(
                        "{}", HttpStatusCode.InternalServerError),
                    "/projects/beta" => CatalogFixtures.Json(CatalogFixtures.Project(
                        "beta", "Beta", CatalogFixtures.File(
                            "b2", "2.0", "beta.jar", betaTwo.Length,
                            createdAt: "2026-03-01T00:00:00Z",
                            sha256: CatalogFixtures.Sha256(betaTwo),
                            downloadUrl: "https://cdn.modifold.com/beta-2.jar"))),
                    _ => CatalogFixtures.Missing(),
                };
            });
            using var outage = new HttpClient(published);
            var updating = new HytaleModsService(game, new HytaleCatalogClient(outage));

            var plan = await updating.PlanUpdateAsync("play");

            plan.Changes.Should().ContainSingle().Which.Name.Should().Be("Beta");
            plan.Warnings.Should().Contain(warning => warning.Contains("Alpha"))
                .And.Contain(warning => warning.Contains("HTTP 500"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task UpdateSkipsANewerFileWithoutADownloadUrl()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = TestTree.Instance(root);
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
            using var published = new HttpClient(new FakeHandler(request =>
            {
                if (request.RequestUri!.AbsolutePath != "/projects/alpha")
                    return CatalogFixtures.Missing();
                return CatalogFixtures.Json(CatalogFixtures.Project(
                    "alpha",
                    "Alpha",
                    CatalogFixtures.File(
                        "a2", "2.0", "alpha.jar", second.Length,
                        createdAt: "2026-03-01T00:00:00Z",
                        sha256: CatalogFixtures.Sha256(second),
                        downloadUrl: "")
                    + ","
                    + CatalogFixtures.File(
                        "a1", "1.0", "alpha.jar", first.Length,
                        sha256: CatalogFixtures.Sha256(first),
                        downloadUrl: "https://cdn.modifold.com/alpha-1.jar")));
            }));
            var updating = new HytaleModsService(game, new HytaleCatalogClient(published));

            var plan = await updating.PlanUpdateAsync("play");

            plan.Changes.Should().BeEmpty();
            plan.Selections.Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ACurseForgeSha1IsVerifiedAndTheLockRecordsSha256()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, instance) = TestTree.Instance(root);
            var bytes = CatalogFixtures.Archive("Test", "Voice", "1.0");
            var sha1 = Convert.ToHexStringLower(
                System.Security.Cryptography.SHA1.HashData(bytes));
            var handler = new FakeHandler(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/v1/mods/42")
                {
                    return CatalogFixtures.Json("""
                    {
                      "data": {
                        "id": 42,
                        "slug": "voice",
                        "name": "Voice",
                        "summary": "Talks",
                        "downloadCount": 1,
                        "gameVersions": ["0.7.3"]
                      }
                    }
                    """);
                }

                if (path == "/v1/mods/42/files")
                {
                    return CatalogFixtures.Json($$"""
                    {
                      "data": [{
                        "id": 1234567,
                        "displayName": "Voice 1.0",
                        "fileName": "voice.jar",
                        "fileLength": {{bytes.Length}},
                        "fileDate": "2026-03-01T00:00:00Z",
                        "releaseType": 1,
                        "downloadCount": 3,
                        "gameVersions": ["0.7.3"],
                        "downloadUrl": "https://cdn.curseforge.com/voice.jar",
                        "hashes": [{"algo": 1, "value": "{{sha1}}"},
                                   {"algo": 2, "value": "DEADBEEF"}],
                        "dependencies": []
                      }],
                      "pagination": {
                        "index": 0, "pageSize": 50, "resultCount": 1, "totalCount": 1
                      }
                    }
                    """);
                }

                return path == "/voice.jar"
                    ? CatalogFixtures.File(bytes)
                    : CatalogFixtures.Missing();
            });
            using var http = new HttpClient(handler);
            var service = new HytaleModsService(
                game, new HytaleCatalogClient(http, "secret"));

            await service.InstallAsync(
                "play", [new HytaleModSelection("curseforge", "42")],
                allowDownload: true);

            var file = Path.Combine(
                HytaleLayout.Mods(instance.UserDataDirectory), "voice.jar");
            (await File.ReadAllBytesAsync(file)).Should().Equal(bytes);
            new HytaleContentState(state).Read("play").Entries
                .Should().ContainSingle()
                .Which.Sha256.Should().Be(CatalogFixtures.Sha256(bytes));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ARenamedUpdateIsRemovedByTheDeploymentJournal()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, instance) = TestTree.Instance(root);
            var first = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            var second = CatalogFixtures.Archive("Test", "Alpha", "2.0");
            using var http = new HttpClient(RenameHandler(first, second));
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));
            await service.InstallAsync(
                "play",
                [new HytaleModSelection("modifold", "alpha", "a1")],
                allowDownload: true);

            var result = await service.InstallAsync(
                "play",
                [new HytaleModSelection("modifold", "alpha", "a2")],
                allowDownload: true);

            var mods = HytaleLayout.Mods(instance.UserDataDirectory);
            File.Exists(Path.Combine(mods, "alpha.jar")).Should().BeFalse(
                "the engine owns the old target and unlinks it inside its journal");
            File.Exists(Path.Combine(mods, "alpha-2.jar")).Should().BeTrue();
            result.Warnings.Should().NotContain(warning => warning.Contains("left in"));
            new HytaleContentState(state).Read("play").Entries
                .Should().ContainSingle().Which.FileId.Should().Be("a2");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AnOldFileTheJournalDoesNotOwnIsLeftAndReported()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, instance) = TestTree.Instance(root);
            var old = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            var modsDirectory = HytaleLayout.Mods(instance.UserDataDirectory);
            Directory.CreateDirectory(modsDirectory);
            await File.WriteAllBytesAsync(Path.Combine(modsDirectory, "alpha.jar"), old);
            new HytaleContentState(state).Write("play", new HytaleContentLock(
                HytaleContentState.SchemaVersion,
                [
                    new HytaleContentEntry(
                        "modifold",
                        "alpha",
                        "a1",
                        "Alpha",
                        "1.0",
                        "alpha.jar",
                        true,
                        CatalogFixtures.Sha256(old),
                        old.Length,
                        [],
                        DateTimeOffset.UnixEpoch),
                ]));

            var updated = CatalogFixtures.Archive("Test", "Alpha", "2.0");
            using var http = new HttpClient(RenameHandler(old, updated));
            var service = new HytaleModsService(game, new HytaleCatalogClient(http));

            var result = await service.InstallAsync(
                "play",
                [new HytaleModSelection("modifold", "alpha", "a2")],
                allowDownload: true);

            File.Exists(Path.Combine(modsDirectory, "alpha.jar")).Should().BeTrue(
                "no deployment record owns the old name, so the adapter must not delete it");
            File.Exists(Path.Combine(modsDirectory, "alpha-2.jar")).Should().BeTrue();
            result.Warnings.Should().Contain(warning =>
                warning.Contains("alpha.jar") && warning.Contains("left in"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static FakeHandler RenameHandler(byte[] first, byte[] second) =>
        new(request =>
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
                        "a2", "2.0", "alpha-2.jar", second.Length,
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

    private sealed class RecordingModProgress(List<HytaleModProgress> reports)
        : IProgress<HytaleModProgress>
    {
        public void Report(HytaleModProgress value) => reports.Add(value);
    }
}
