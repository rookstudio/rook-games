using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Re.GameKit;
using Re.Module.Hytale;
using Re.Module.Testing;
using Re.Product;
using Re.Testing;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleClientUpdateTests
{
    [Fact]
    public async Task InstallWritesAMarkerBesideTheClientTree()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "client.zip");
            WriteArchive(
                archive,
                "Client/HytaleClient", "client",
                "Assets.zip", "assets",
                "Server/HytaleServer.jar", "server");
            var (installer, _, _) = Host(root);

            var result = await installer.InstallAsync(
                new HytaleInstallRequest(ArchivePath: archive));

            var markerPath = installer.MarkerPath("release");
            Path.GetDirectoryName(markerPath).Should().Be(
                Path.GetDirectoryName(result.GameDirectory));
            File.Exists(markerPath).Should().BeTrue();

            var marker = HytaleClientMarker.TryRead(markerPath);
            marker.Should().NotBeNull();
            marker!.Version.Should().Be("client");
            marker.Patchline.Should().Be("release");
            marker.Source.Should().Be("archive");
            marker.Sha256.Should().Be(
                Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(archive))));
            marker.InstalledAt.Should().BeCloseTo(
                DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
            var clientPath = HytaleLayout.ClientExecutable(result.GameDirectory);
            var clientHash = AtomicFile.Sha256File(clientPath);
            var clientBytes = new FileInfo(clientPath).Length;
            marker.Files.Should().Contain(file =>
                file.Path == "Client/HytaleClient"
                && file.Bytes == clientBytes
                && file.Hashed
                && file.Sha256 == clientHash);

            var reread = HytaleClientMarker.TryReadFor(result.GameDirectory);
            reread.Should().NotBeNull();
            reread!.Files.Select(file => file.Path)
                .Should().BeInAscendingOrder(StringComparer.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void TolerantReaderTreatsMissingAndMalformedMarkersAsUnknown()
    {
        var root = TestTree.NewRoot();
        try
        {
            HytaleClientMarker.TryRead(Path.Combine(root, "absent.json")).Should().BeNull();

            var malformed = Path.Combine(root, "malformed.json");
            File.WriteAllText(malformed, "not json");
            HytaleClientMarker.TryRead(malformed).Should().BeNull();

            var incomplete = Path.Combine(root, "incomplete.json");
            File.WriteAllText(incomplete, """{"version":"1","patchline":"release"}""");
            HytaleClientMarker.TryRead(incomplete).Should().BeNull();

            var unsafePath = Path.Combine(root, "unsafe.json");
            File.WriteAllText(unsafePath, """
                {"version":"1","patchline":"release","source":"archive",
                 "installedAt":"2026-01-01T00:00:00Z",
                 "files":[{"path":"../escape","bytes":1,"sha256":null,"hashed":false}]}
                """);
            HytaleClientMarker.TryRead(unsafePath).Should().BeNull();

            var client = Path.Combine(root, "game");
            Directory.CreateDirectory(client);
            File.WriteAllText(Path.Combine(client, "Client.bin"), "client");
            var written = HytaleClientMarker.CreateAsync(
                client, "2026.12.11-test", "release", null, "archive").GetAwaiter().GetResult();
            var valid = Path.Combine(root, "valid.json");
            HytaleClientMarker.WriteAsync(valid, written).GetAwaiter().GetResult();

            var read = HytaleClientMarker.TryRead(valid);
            read.Should().NotBeNull();
            read!.Version.Should().Be("2026.12.11-test");
            read.Files.Should().ContainSingle()
                .Which.Path.Should().Be("Client.bin");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task VerifyReportsMissingAndMismatchedBaselineFiles()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "client.zip");
            WriteArchive(
                archive,
                "Client/HytaleClient", "client",
                "Assets.zip", "assets");
            var (installer, game, _) = Host(root);
            var result = await installer.InstallAsync(
                new HytaleInstallRequest(ArchivePath: archive));
            var verify = new HytaleClientVerify(game, installer);

            var clean = await verify.VerifyAsync(null);
            clean.Complete.Should().BeTrue(clean.Summary);
            clean.Checked.Should().Be(2);

            File.Delete(HytaleLayout.ClientExecutable(result.GameDirectory));
            File.WriteAllText(Path.Combine(result.GameDirectory, "Assets.zip"), "changed");

            var damaged = await verify.VerifyAsync(null);
            damaged.Complete.Should().BeFalse();
            damaged.Missing.Should().Be(1);
            damaged.Findings.Should().Contain(finding =>
                finding.Kind == "missing" && finding.Path == "Client/HytaleClient");
            damaged.Findings.Should().Contain(finding =>
                finding.Kind == "mismatch" && finding.Path == "Assets.zip");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RepairRefusesToMoveTheRecordedVersionWithoutItsCachedArchive()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "client.zip");
            WriteArchive(
                archive,
                "Client/HytaleClient", "client",
                "Assets.zip", "assets");
            var (installer, game, _) = Host(root);
            var result = await installer.InstallAsync(
                new HytaleInstallRequest(ArchivePath: archive));
            File.Delete(HytaleLayout.ClientExecutable(result.GameDirectory));
            var verify = new HytaleClientVerify(game, installer);

            var repair = async () => await verify.RepairAsync(
                new GameRepairRequest(Confirmed: true, AllowDownload: true));

            var exception = (await repair.Should().ThrowAsync<GameUpdateException>()).Which;
            exception.Code.Should().Be(GameUpdateErrorCodes.VerifyFailed);
            exception.Message.Should().Contain(
                "rl game update apply --game eco:hytale --yes --allow-download");
            exception.Message.Should().Contain("must not move the version");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RepairRestoresTheRecordedVersionFromTheCachedArchive()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "client.zip");
            WriteArchive(
                archive,
                "Client/HytaleClient", "client",
                "Assets.zip", "assets");
            var (installer, game, _) = Host(root);
            var result = await installer.InstallAsync(
                new HytaleInstallRequest(ArchivePath: archive));
            var cache = Path.Combine(installer.OfficialRoot, "downloads");
            Directory.CreateDirectory(cache);
            File.Copy(archive, Path.Combine(cache, "release-client.zip"));
            File.Delete(HytaleLayout.ClientExecutable(result.GameDirectory));
            var verify = new HytaleClientVerify(game, installer);

            var repaired = await verify.RepairAsync(
                new GameRepairRequest(Confirmed: true, AllowDownload: true));

            repaired.Complete.Should().BeTrue(repaired.Summary);
            repaired.Repaired.Should().BeGreaterThan(0);
            repaired.Findings.Should().Contain(finding =>
                finding.Kind == "missing" && finding.Repaired);
            File.Exists(HytaleLayout.ClientExecutable(result.GameDirectory)).Should().BeTrue();
            HytaleClientMarker.TryRead(installer.MarkerPath("release"))!
                .Version.Should().Be("client");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ResolveLatestReadsTheOfficialManifestWithoutDownloading()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "client.zip");
            WriteArchive(
                archive,
                "Client/HytaleClient", "client",
                "Assets.zip", "assets");
            var officialRoot = Path.Combine(root, "Hytale");
            var handler = new ManifestHandler();
            var http = new HttpClient(handler);
            var installer = new HytaleInstaller(
                http,
                officialRoot,
                "https://auth.test",
                "https://data.test",
                static (_, _) => Task.CompletedTask,
                http)
            {
                AccessToken = _ => Task.FromResult<string?>("access-token"),
            };
            await installer.InstallAsync(new HytaleInstallRequest(ArchivePath: archive));

            var release = await installer.ResolveLatestAsync("release");

            release.Version.Should().Be("2026.12.04-test");
            release.Sha256.Should().Be(ManifestHandler.Digest);
            release.DownloadUri.ToString().Should().Be("https://cdn.test/game.zip");
            release.Source.Should().Be("official");
            handler.DownloadRequested.Should().BeFalse(
                "resolution must not fetch the package");

            var update = new HytaleClientUpdate(
                Host(root, installer).Game,
                installer,
                new HytaleMirrors(new InMemoryStore()));
            var check = await update.CheckAsync(null);
            check.InstalledVersion.Should().Be("client");
            check.AvailableVersion.Should().Be("2026.12.04-test");
            check.Source.Should().Be("official");
            check.Available.Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CheckWithoutADownloaderSessionIsCheckFailed()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "client.zip");
            WriteArchive(
                archive,
                "Client/HytaleClient", "client",
                "Assets.zip", "assets");
            var (installer, game, _) = Host(root);
            await installer.InstallAsync(new HytaleInstallRequest(ArchivePath: archive));
            var update = new HytaleClientUpdate(
                game, installer, new HytaleMirrors(new InMemoryStore()));

            var check = async () => await update.CheckAsync(null);

            var exception = (await check.Should().ThrowAsync<GameUpdateException>()).Which;
            exception.Code.Should().Be(GameUpdateErrorCodes.CheckFailed);
            exception.Message.Should().Contain("rl hytale install --allow-download");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CheckComparesTheMarkerWithAStoredMirrorBuild()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "client.zip");
            WriteArchive(
                archive,
                "Client/HytaleClient", "client",
                "Assets.zip", "assets");
            var (installer, game, _) = Host(root);
            await installer.InstallAsync(new HytaleInstallRequest(ArchivePath: archive));
            const string descriptor = """
                {
                  "SourceType": "pattern",
                  "Pattern": {
                    "BaseUrl": "https://mirror.test",
                    "FullBuildUrl": "{base}/builds/{version}.pwr",
                    "VersionDiscovery": { "Method": "static-list", "StaticVersions": [3, 7] }
                  }
                }
                """;
            var mirrors = new HytaleMirrors(new InMemoryStore());
            await mirrors.AddAsync("Community", "fixture", descriptor);
            var update = new HytaleClientUpdate(game, installer, mirrors);

            var check = await update.CheckAsync(null);

            check.InstalledVersion.Should().Be("client");
            check.AvailableVersion.Should().Be("7");
            check.Available.Should().BeTrue();
            check.Mandatory.Should().BeFalse();
            check.Source.Should().Be("mirror");
            check.Detail.Should().Contain("different formats");
            check.Changes.Should().Contain(note => note.Contains("not a differential patch"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TheContributionCarriesBothClientCapabilities()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "client.zip");
            WriteArchive(
                archive,
                "Client/HytaleClient", "client",
                "Assets.zip", "assets");
            var (installer, game, _) = Host(root);
            await installer.InstallAsync(new HytaleInstallRequest(ArchivePath: archive));
            var update = new HytaleClientUpdate(
                game, installer, new HytaleMirrors(new InMemoryStore()));
            var verify = new HytaleClientVerify(game, installer);
            var status = new HytaleGameStatus(
                game, gameUpdate: update, gameVerify: verify);

            status.Should().BeAssignableTo<IGameUpdate>();
            status.Should().BeAssignableTo<IGameVerify>();
            ((IGameUpdate)status).GameId.Should().Be("eco:hytale");
            ((IGameVerify)status).GameId.Should().Be("eco:hytale");

            var verified = await ((IGameVerify)status).VerifyAsync(null);
            verified.Complete.Should().BeTrue(verified.Summary);

            var check = async () => await ((IGameUpdate)status).CheckAsync(null);
            var exception = (await check.Should().ThrowAsync<GameUpdateException>()).Which;
            exception.Code.Should().Be(GameUpdateErrorCodes.CheckFailed);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task VerifyReportsTheChecksKindItRan()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "client.zip");
            WriteArchive(
                archive,
                "Client/HytaleClient", "client",
                "Assets.zip", "assets");
            var (installer, game, _) = Host(root);
            var result = await installer.InstallAsync(
                new HytaleInstallRequest(ArchivePath: archive));
            var verify = new HytaleClientVerify(game, installer);

            var baseline = await verify.VerifyAsync(null);
            baseline.ChecksKind.Should().Be("files");

            File.Delete(HytaleClientMarker.PathFor(result.GameDirectory));
            var presence = await verify.VerifyAsync(null);
            presence.ChecksKind.Should().Be("presence");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RepairDownloadsTheRecordedVersionWhenTheCacheIsGone()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "7.zip");
            WriteArchive(
                archive,
                "Client/HytaleClient", "client",
                "Assets.zip", "assets");
            var bytes = File.ReadAllBytes(archive);
            var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var handler = new ByteRouteHandler("/builds/7.pwr", bytes);
            var installer = MirrorInstaller(root, handler);
            var result = await installer.InstallAsync(
                new HytaleInstallRequest(ArchivePath: archive));
            var mirrors = new HytaleMirrors(new InMemoryStore());
            await mirrors.AddAsync("Community", "fixture", MirrorDescriptor(sha256));
            File.Delete(HytaleLayout.ClientExecutable(result.GameDirectory));
            var verify = new HytaleClientVerify(Host(root, installer).Game, installer, mirrors);

            var repaired = await verify.RepairAsync(
                new GameRepairRequest(Confirmed: true, AllowDownload: true));

            repaired.Complete.Should().BeTrue(repaired.Summary);
            repaired.Repaired.Should().BeGreaterThan(0);
            HytaleClientMarker.TryRead(installer.MarkerPath("release"))!
                .Version.Should().Be("7");
            handler.Downloads.Should().Be(1);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RepairRefusesToMoveToANewerVersionAndNamesBoth()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "client.zip");
            WriteArchive(
                archive,
                "Client/HytaleClient", "client",
                "Assets.zip", "assets");
            var sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(archive)));
            var installer = MirrorInstaller(root, new ByteRouteHandler("/builds/7.pwr", []));
            var result = await installer.InstallAsync(
                new HytaleInstallRequest(ArchivePath: archive));
            var mirrors = new HytaleMirrors(new InMemoryStore());
            await mirrors.AddAsync("Community", "fixture", MirrorDescriptor(sha256));
            File.Delete(HytaleLayout.ClientExecutable(result.GameDirectory));
            var verify = new HytaleClientVerify(Host(root, installer).Game, installer, mirrors);

            var repair = async () => await verify.RepairAsync(
                new GameRepairRequest(Confirmed: true, AllowDownload: true));

            var exception = (await repair.Should().ThrowAsync<GameUpdateException>()).Which;
            exception.Code.Should().Be(GameUpdateErrorCodes.VerifyFailed);
            exception.Message.Should().Contain("client");
            exception.Message.Should().Contain("7");
            exception.Message.Should().Contain("--install-version 7");
            exception.Message.Should().Contain("must not move the version");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyRefusesAVersionNoSourceCanServe()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "client.zip");
            WriteArchive(
                archive,
                "Client/HytaleClient", "client",
                "Assets.zip", "assets");
            var (installer, game, _) = Host(root);
            await installer.InstallAsync(new HytaleInstallRequest(ArchivePath: archive));
            var update = new HytaleClientUpdate(
                game, installer, new HytaleMirrors(new InMemoryStore()));

            var apply = async () => await update.ApplyAsync(new GameUpdateRequest(
                Confirmed: true,
                AllowDownload: true)
            {
                Version = "1999.01.01-test",
            });

            var exception = (await apply.Should().ThrowAsync<GameUpdateException>()).Which;
            exception.Code.Should().Be(GameUpdateErrorCodes.VersionUnsupported);
            exception.Message.Should().Contain("1999.01.01-test");
            exception.Message.Should().Contain("rl game versions list --game eco:hytale");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task VersionListNamesTheSourceOfEveryRow()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "client.zip");
            WriteArchive(
                archive,
                "Client/HytaleClient", "client",
                "Assets.zip", "assets");
            var officialRoot = Path.Combine(root, "Hytale");
            var handler = new ManifestHandler();
            var http = new HttpClient(handler);
            var installer = new HytaleInstaller(
                http,
                officialRoot,
                "https://auth.test",
                "https://data.test",
                static (_, _) => Task.CompletedTask,
                http)
            {
                AccessToken = _ => Task.FromResult<string?>("access-token"),
            };
            await installer.InstallAsync(new HytaleInstallRequest(ArchivePath: archive));
            var mirrors = new HytaleMirrors(new InMemoryStore());
            await mirrors.AddAsync("Community", "fixture", MirrorDescriptor(new string('a', 64)));
            var versions = new HytaleClientVersions(
                Host(root, installer).Game, installer, mirrors);

            var rows = await versions.ListAsync(null);

            rows.Should().Contain(row => row.Version == "client"
                && row.Installed
                && row.Source == "installed");
            rows.Should().Contain(row => row.Version == "2026.12.04-test"
                && !row.Installed
                && row.Source == "official");
            rows.Should().Contain(row => row.Version == "7" && row.Source == "mirror");
            rows.Should().Contain(row => row.Version == "3" && row.Source == "mirror");
            rows.Should().OnlyContain(row => !string.IsNullOrWhiteSpace(row.Source));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static HytaleInstaller MirrorInstaller(string root, HttpMessageHandler handler) =>
        new(
            new HttpClient(new EmptyHandler()),
            Path.Combine(root, "Hytale"),
            "https://auth.test",
            "https://data.test",
            static (_, _) => Task.CompletedTask,
            new HttpClient(handler));

    private static string MirrorDescriptor(string sha256) => $$"""
        {
          "SourceType": "pattern",
          "Pattern": {
            "BaseUrl": "https://mirror.test",
            "FullBuildUrl": "{base}/builds/{version}.pwr",
            "Sha256": "{{sha256}}",
            "VersionDiscovery": { "Method": "static-list", "StaticVersions": [3, 7] }
          }
        }
        """;

    private sealed class ByteRouteHandler(string path, byte[] bytes) : HttpMessageHandler
    {
        public int Downloads { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (!string.Equals(request.RequestUri!.AbsolutePath, path, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Unexpected URL {request.RequestUri}");
            }

            if (request.Method == HttpMethod.Get)
                Downloads++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes),
            });
        }
    }

    private static (HytaleInstaller Installer, HytaleGame Game, string OfficialRoot) Host(
        string root) =>
        Host(root, new HytaleInstaller(
            new HttpClient(new EmptyHandler()), Path.Combine(root, "Hytale")));

    private static (HytaleInstaller Installer, HytaleGame Game, string OfficialRoot) Host(
        string root,
        HytaleInstaller installer)
    {
        var officialRoot = installer.OfficialRoot;
        var game = new HytaleGame(
            new HytaleState(new InMemoryStore(), Path.Combine(root, "rook")),
            new HytaleDiscovery(new HytaleDiscoveryOptions(
                Root: officialRoot,
                Home: root,
                XdgDataHome: Path.Combine(root, "xdg"))),
            TestTree.Probe(),
            () => false);
        return (installer, game, officialRoot);
    }

    private static void WriteArchive(string path, params string[] pairs) =>
        File.WriteAllBytes(path, ArchiveBytes(pairs));

    private static byte[] ArchiveBytes(params string[] pairs)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var index = 0; index < pairs.Length; index += 2)
            {
                var entry = zip.CreateEntry(pairs[index]);
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                writer.Write(pairs[index + 1]);
            }
        }

        return stream.ToArray();
    }

    private sealed class ManifestHandler : HttpMessageHandler
    {
        public const string Digest =
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        public bool DownloadRequested { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/game.zip")
                DownloadRequested = true;
            if (path.StartsWith("/patches/", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            var body = path switch
            {
                "/game-assets/version/release.json" =>
                    """{"url":"https://data.test/manifest.json"}""",
                "/manifest.json" => $$"""
                    {"version":"2026.12.04-test",
                     "download_url":"patches/game.zip",
                     "sha256":"{{Digest}}"}
                    """,
                "/game-assets/patches/game.zip" =>
                    """{"url":"https://cdn.test/game.zip"}""",
                _ => throw new InvalidOperationException(
                    $"Unexpected URL {request.RequestUri}"),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body),
            });
        }
    }

    private sealed class EmptyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException($"No network was expected: {request.RequestUri}");
    }
}
