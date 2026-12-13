using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Re.Eco.SS14;

namespace Re.Eco.SS14.Tests;

public sealed class SS14ContentTests
{
    [Fact]
    public async Task InstallsManifestBlobsDeduplicatesAndVerifies()
    {
        var root = TestRoot.New();
        try
        {
            var files = new[]
            {
                ("Resources/Prototypes/a.yml", Encoding.UTF8.GetBytes("a")),
                ("Resources/Prototypes/b.yml", Encoding.UTF8.GetBytes("b")),
            };
            var server = new TestContentServer(files);
            var store = new SS14ContentStore(server.Client(), new SS14ContentOptions
            {
                Root = Path.Combine(root, "ss14"),
            });
            var first = await store.InstallAsync(server.Build(), "298.0.0", allowDownload: true);
            first.Downloaded.Should().BeTrue();
            first.Version.FileCount.Should().Be(2);
            first.Version.EngineVersion.Should().Be("298.0.0");

            var second = await store.InstallAsync(server.Build(), "298.0.0", allowDownload: true);
            second.Downloaded.Should().BeFalse();
            second.Version.Id.Should().Be(first.Version.Id);

            var verification = await store.VerifyAsync(deep: true);
            verification.Healthy.Should().BeTrue(string.Join("; ", verification.Problems));
            verification.Files.Should().Be(2);

            var pages = await store.PathsAsync(first.Version.Id);
            pages.Should().BeEquivalentTo("Resources/Prototypes/a.yml", "Resources/Prototypes/b.yml");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ReadsManifestYmlModulesFromManifestContent()
    {
        var root = TestRoot.New();
        try
        {
            var files = new[]
            {
                ("manifest.yml", Encoding.UTF8.GetBytes(
                    "modules:\n  - Robust.Client.WebView\n")),
                ("Resources/one.txt", Encoding.UTF8.GetBytes("one")),
            };
            var server = new TestContentServer(files);
            var store = new SS14ContentStore(server.Client(), new SS14ContentOptions
            {
                Root = Path.Combine(root, "ss14"),
            });
            var install = await store.InstallAsync(server.Build(), "298.0.0", allowDownload: true);
            var deps = await store.DependenciesAsync(install.Version.Id);
            deps.Modules.Should().ContainSingle().Which.Should().Be("Robust.Client.WebView");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesManifestContentWithoutConsent()
    {
        var root = TestRoot.New();
        try
        {
            var server = new TestContentServer([("a", new byte[] { 1 })]);
            var store = new SS14ContentStore(server.Client(), new SS14ContentOptions
            {
                Root = Path.Combine(root, "ss14"),
            });
            var action = () => store.InstallAsync(server.Build(), "298.0.0", allowDownload: false);
            await action.Should().ThrowAsync<SS14Exception>()
                .Where(exception => exception.Code == "ss14.content-download-consent");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task IngestsLegacyZipAndReadsModuleDependencies()
    {
        var root = TestRoot.New();
        try
        {
            var zipPath = Path.Combine(root, "client.zip");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                Write(zip, "Resources/one.txt", "one");
                Write(zip, "manifest.yml", "modules:\n  - Robust.Client.WebView\n");
            }
            var hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(zipPath)));
            var handler = new FakeHandler(request =>
            {
                if (request.RequestUri!.AbsolutePath == "/client.zip")
                    return Task.FromResult(FakeHandler.Bytes(File.ReadAllBytes(zipPath)));
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
            });
            var store = new SS14ContentStore(new HttpClient(handler), new SS14ContentOptions
            {
                Root = Path.Combine(root, "ss14"),
                AllowLocalSources = true,
            });
            var build = new SS14ServerBuild
            {
                EngineVersion = "298.0.0",
                ForkId = "legacy",
                Version = "v1",
                DownloadUrl = "https://test/client.zip",
                Hash = hash,
            };
            var install = await store.InstallAsync(build, "298.0.0", allowDownload: true);
            install.Version.FileCount.Should().Be(2);
            var deps = await store.DependenciesAsync(install.Version.Id);
            deps.EngineVersion.Should().Be("298.0.0");
            deps.Modules.Should().ContainSingle().Which.Should().Be("Robust.Client.WebView");
            var again = await store.InstallAsync(build, "298.0.0", allowDownload: true);
            again.Downloaded.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InspectsAndPreparesAFullContentBundle()
    {
        var root = TestRoot.New();
        try
        {
            var path = Path.Combine(root, "bundle.zip");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                Write(zip, SS14Bundles.MetadataEntry, """
                    {"server_gc":true,"engine_version":"298.0.0"}
                    """);
                Write(zip, "Resources/overlay.txt", "overlay");
            }
            var inspection = await SS14Bundles.InspectAsync(path);
            inspection.HasManifest.Should().BeFalse();
            inspection.Metadata.EngineVersion.Should().Be("298.0.0");
            inspection.Metadata.ServerGc.Should().BeTrue();

            var store = new SS14ContentStore(new HttpClient(new FakeHandler(_ =>
                Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)))),
                new SS14ContentOptions { Root = Path.Combine(root, "ss14") });
            var prepared = await SS14Bundles.PrepareAsync(
                inspection, store, allowDownload: false);
            prepared.EngineVersion.Should().Be("298.0.0");
            prepared.OverlayZip.Should().BeNull();
            prepared.Version.FileCount.Should().Be(2);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task UsesTheBaseBuildOverlayForAReplay()
    {
        var root = TestRoot.New();
        try
        {
            var server = new TestContentServer([
                ("Resources/base.txt", Encoding.UTF8.GetBytes("base")),
            ]);
            var baseBuild = server.Build("298.0.0");
            var bundlePath = Path.Combine(root, "replay.zip");
            using (var zip = ZipFile.Open(bundlePath, ZipArchiveMode.Create))
            {
                Write(zip, SS14Bundles.MetadataEntry, System.Text.Json.JsonSerializer.Serialize(new
                {
                    server_gc = false,
                    engine_version = "298.0.0",
                    base_build = new
                    {
                        fork_id = baseBuild.ForkId,
                        version = baseBuild.Version,
                        manifest_url = baseBuild.ManifestUrl,
                        manifest_download_url = baseBuild.ManifestDownloadUrl,
                        manifest_hash = baseBuild.ManifestHash,
                    },
                }));
                Write(zip, "Resources/overlay.txt", "overlay");
            }
            var store = new SS14ContentStore(server.Client(), new SS14ContentOptions
            {
                Root = Path.Combine(root, "ss14"),
            });
            var inspection = await SS14Bundles.InspectAsync(bundlePath);
            var prepared = await SS14Bundles.PrepareAsync(
                inspection, store, allowDownload: true);
            prepared.OverlayZip.Should().Be(bundlePath);
            prepared.Version.FileCount.Should().Be(1);
            (await store.PathsAsync(prepared.Version.Id))
                .Should().ContainSingle().Which.Should().Be("Resources/base.txt");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CleansOldVersionsButKeepsRunningOnes()
    {
        var root = TestRoot.New();
        try
        {
            var files = new[] { ("a", new byte[] { 1 }) };
            var server = new TestContentServer(files);
            var store = new SS14ContentStore(server.Client(), new SS14ContentOptions
            {
                Root = Path.Combine(root, "ss14"),
                RunningProbe = (_, _) => true,
            });
            var install = await store.InstallAsync(server.Build(), "298.0.0", allowDownload: true);
            await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                $"Data Source={store.DatabasePath}"))
            {
                await connection.OpenAsync();
                using var command = connection.CreateCommand();
                command.CommandText = "INSERT OR REPLACE INTO RunningClient VALUES (42, 'test', @V)";
                command.Parameters.AddWithValue("@V", install.Version.Id);
                await command.ExecuteNonQueryAsync();
            }
            var cleanup = await store.CleanAsync(keep: 0);
            cleanup.VersionsRemoved.Should().Be(0);
            cleanup.ProtectedVersions.Should().Contain(install.Version.Id);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ListsRunningSessionsAndRepairsCorruptContent()
    {
        var root = TestRoot.New();
        try
        {
            var files = new[] { ("Resources/one.txt", Encoding.UTF8.GetBytes("one")) };
            var server = new TestContentServer(files);
            var store = new SS14ContentStore(server.Client(), new SS14ContentOptions
            {
                Root = Path.Combine(root, "ss14"),
                RunningProbe = (_, _) => true,
            });
            var install = await store.InstallAsync(server.Build(), "298.0.0", allowDownload: true);
            await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                $"Data Source={store.DatabasePath}"))
            {
                await connection.OpenAsync();
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "INSERT OR REPLACE INTO RunningClient VALUES (42, 'test', @V)";
                    command.Parameters.AddWithValue("@V", install.Version.Id);
                    await command.ExecuteNonQueryAsync();
                }
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "UPDATE Content SET Data=@Data";
                    command.Parameters.AddWithValue("@Data", new byte[] { 9, 9, 9 });
                    await command.ExecuteNonQueryAsync();
                }
            }
            var sessions = await store.RunningClientsAsync();
            sessions.Should().ContainSingle().Which.ProcessId.Should().Be(42);
            var repair = await store.RepairAsync(deep: true);
            repair.Healthy.Should().BeTrue();
            repair.VersionsRemoved.Should().BeGreaterThan(0);
            (await store.VerifyAsync(deep: true)).Healthy.Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task VerifiesOnlyTheRequestedContentVersion()
    {
        var root = TestRoot.New();
        try
        {
            var data = Path.Combine(root, "ss14");
            var first = new TestContentServer(
                [("Resources/first.txt", Encoding.UTF8.GetBytes("first"))]);
            var second = new TestContentServer(
                [("Resources/second.txt", Encoding.UTF8.GetBytes("second"))]);
            var olderStore = new SS14ContentStore(first.Client(), new SS14ContentOptions
            {
                Root = data,
            });
            var older = await olderStore.InstallAsync(
                first.Build(), "298.0.0", allowDownload: true);
            var store = new SS14ContentStore(second.Client(), new SS14ContentOptions
            {
                Root = data,
            });
            var newer = await store.InstallAsync(
                second.Build() with { Version = "test-version-2" },
                "298.0.0",
                allowDownload: true);
            await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                $"Data Source={store.DatabasePath}"))
            {
                await connection.OpenAsync();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    UPDATE Content SET Data=@Data
                    WHERE Id IN (SELECT ContentId FROM ContentManifest WHERE VersionId=@Version)
                    """;
                command.Parameters.AddWithValue("@Data", new byte[] { 9, 9, 9 });
                command.Parameters.AddWithValue("@Version", newer.Version.Id);
                await command.ExecuteNonQueryAsync();
            }

            var newerResult = await store.VerifyVersionAsync(newer.Version.Id, deep: true);
            newerResult.Healthy.Should().BeFalse();
            newerResult.CorruptBlobs.Should().Be(1);
            newerResult.Files.Should().Be(1);

            var olderResult = await store.VerifyVersionAsync(older.Version.Id, deep: true);
            olderResult.Healthy.Should().BeTrue(string.Join("; ", olderResult.Problems));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void Write(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), Encoding.UTF8);
        writer.Write(text);
    }
}
