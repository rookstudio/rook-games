using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Buffers.Binary;
using FluentAssertions;
using Microsoft.Data.Sqlite;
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

    [Fact]
    public async Task ReusesOneBlobRowForDuplicateHashesAndSkipsTheSecondWrite()
    {
        var root = TestRoot.New();
        try
        {
            var data = Encoding.UTF8.GetBytes("same content");
            var server = new TestContentServer([
                ("Resources/a.txt", data),
                ("Resources/b.txt", data),
            ]);
            var store = new SS14ContentStore(server.Client(), new SS14ContentOptions
            {
                Root = Path.Combine(root, "ss14"),
            });

            var install = await store.InstallAsync(server.Build(), "298.0.0", allowDownload: true);

            install.Version.FileCount.Should().Be(2);
            await AssertContentRowCountsAsync(store, versions: 1, blobs: 1, manifestRows: 2);
            (await store.VerifyAsync(deep: true)).Healthy.Should().BeTrue();
            AssertEmptyStaging(store);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Blake2bMismatchDiscardsStagingAndLeavesNoRows()
    {
        var root = TestRoot.New();
        try
        {
            var expected = Encoding.UTF8.GetBytes("expected");
            var tampered = Encoding.UTF8.GetBytes("tamperd!");
            tampered.Length.Should().Be(expected.Length);
            var server = new TestContentServer(
                [("Resources/a.txt", expected)],
                servedData: _ => tampered);
            var store = new SS14ContentStore(server.Client(), new SS14ContentOptions
            {
                Root = Path.Combine(root, "ss14"),
            });

            var action = () => store.InstallAsync(
                server.Build(), "298.0.0", allowDownload: true);

            await action.Should().ThrowAsync<SS14Exception>()
                .Where(exception => exception.Code == "ss14.content-protocol");
            await AssertContentRowCountsAsync(store, versions: 0, blobs: 0, manifestRows: 0);
            AssertEmptyStaging(store);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesMalformedAndTruncatedFramesWithoutRows()
    {
        var bodies = new Func<byte[]>[]
        {
            () => [],
            () =>
            {
                var bytes = new byte[8];
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0, 4), 0);
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4, 4), -1);
                return bytes;
            },
            () =>
            {
                var bytes = new byte[10];
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0, 4), 0);
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4, 4), 5);
                bytes[8] = 1;
                bytes[9] = 2;
                return bytes;
            },
        };
        foreach (var body in bodies)
        {
            var root = TestRoot.New();
            try
            {
                var server = new TestContentServer(
                    [("Resources/a.txt", Encoding.UTF8.GetBytes("hello"))],
                    download: _ => new MemoryStream(body(), writable: false));
                var store = new SS14ContentStore(server.Client(), new SS14ContentOptions
                {
                    Root = Path.Combine(root, "ss14"),
                });

                var action = () => store.InstallAsync(
                    server.Build(), "298.0.0", allowDownload: true);

                await action.Should().ThrowAsync<SS14Exception>()
                    .Where(exception => exception.Code == "ss14.content-protocol");
                await AssertContentRowCountsAsync(store, versions: 0, blobs: 0, manifestRows: 0);
                AssertEmptyStaging(store);
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RefusesABlobAboveTheProtocolMaxBytesBeforeReadingItsPayload()
    {
        var root = TestRoot.New();
        try
        {
            var body = new byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0, 4), 0);
            BinaryPrimitives.WriteInt32LittleEndian(
                body.AsSpan(4, 4), SS14ContentStore.MaxContentBlobBytes + 1);
            var server = new TestContentServer(
                [("Resources/a.txt", Encoding.UTF8.GetBytes("hello"))],
                download: _ => new MemoryStream(body, writable: false));
            var store = new SS14ContentStore(server.Client(), new SS14ContentOptions
            {
                Root = Path.Combine(root, "ss14"),
            });

            var action = () => store.InstallAsync(
                server.Build(), "298.0.0", allowDownload: true);

            await action.Should().ThrowAsync<SS14Exception>()
                .Where(exception => exception.Code == "ss14.content-too-large");
            await AssertContentRowCountsAsync(store, versions: 0, blobs: 0, manifestRows: 0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RetriesAfterAPartialFailedDownloadWithoutLeavingRowsOrStaging()
    {
        var root = TestRoot.New();
        try
        {
            var files = new (string Path, byte[] Data)[]
            {
                ("Resources/a.txt", Encoding.UTF8.GetBytes("alpha")),
                ("Resources/b.txt", Encoding.UTF8.GetBytes("bravo")),
            };
            var attempts = 0;
            TestContentServer? server = null;
            server = new TestContentServer(
                files,
                download: indexes =>
                {
                    if (attempts++ == 0)
                    {
                        var broken = new MemoryStream();
                        broken.Write(new byte[4]);
                        var header = new byte[4];
                        BinaryPrimitives.WriteInt32LittleEndian(header, 5);
                        broken.Write(header);
                        broken.Write("ab"u8);
                        broken.Position = 0;
                        return broken;
                    }
                    return Frames(server!.Manifest, files, indexes);
                });
            var store = new SS14ContentStore(server.Client(), new SS14ContentOptions
            {
                Root = Path.Combine(root, "ss14"),
            });

            var first = () => store.InstallAsync(
                server.Build(), "298.0.0", allowDownload: true);
            await first.Should().ThrowAsync<SS14Exception>()
                .Where(exception => exception.Code == "ss14.content-protocol");
            await AssertContentRowCountsAsync(store, versions: 0, blobs: 0, manifestRows: 0);
            AssertEmptyStaging(store);

            var install = await store.InstallAsync(
                server.Build(), "298.0.0", allowDownload: true);

            install.Downloaded.Should().BeTrue();
            attempts.Should().Be(2);
            install.Version.FileCount.Should().Be(2);
            await AssertContentRowCountsAsync(store, versions: 1, blobs: 2, manifestRows: 2);
            (await store.VerifyAsync(deep: true)).Healthy.Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static Stream Frames(
        SS14ContentManifest manifest,
        IReadOnlyList<(string Path, byte[] Data)> files,
        IReadOnlyList<int> indexes)
    {
        var stream = new MemoryStream();
        stream.Write(new byte[4]);
        foreach (var index in indexes)
        {
            var path = manifest.Entries[index].Path;
            var data = files.First(file => file.Path == path).Data;
            var header = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(header, data.Length);
            stream.Write(header);
            stream.Write(data);
        }
        stream.Position = 0;
        return stream;
    }

    private static async Task AssertContentRowCountsAsync(
        SS14ContentStore store,
        int versions,
        int blobs,
        int manifestRows)
    {
        if (!File.Exists(store.DatabasePath))
        {
            versions.Should().Be(0);
            blobs.Should().Be(0);
            manifestRows.Should().Be(0);
            return;
        }
        await using var connection = new SqliteConnection($"Data Source={store.DatabasePath}");
        await connection.OpenAsync();
        (await CountAsync(connection, "ContentVersion")).Should().Be(versions);
        (await CountAsync(connection, "Content")).Should().Be(blobs);
        (await CountAsync(connection, "ContentManifest")).Should().Be(manifestRows);
    }

    private static async Task<long> CountAsync(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table}";
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static void AssertEmptyStaging(SS14ContentStore store)
    {
        var staging = Path.Combine(store.Root, "cache", "content-staging");
        if (!Directory.Exists(staging))
            return;
        Directory.GetFiles(staging).Should().BeEmpty();
    }

    private static void Write(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), Encoding.UTF8);
        writer.Write(text);
    }
}
