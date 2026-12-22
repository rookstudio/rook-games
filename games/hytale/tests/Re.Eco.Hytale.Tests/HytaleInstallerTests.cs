using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Re.Module.Testing;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleInstallerTests
{
    [Fact]
    public async Task InstallsAnOfficialArchiveIntoTheOfficialLayout()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            var archive = Path.Combine(root, "hytale-package.zip");
            WriteArchive(archive, "Client/HytaleClient", "client", "Assets.zip", "assets");
            var installer = new HytaleInstaller(
                new HttpClient(new EmptyHandler()),
                Path.Combine(data, "Hytale"));

            var result = await installer.InstallAsync(new HytaleInstallRequest(ArchivePath: archive));

            var game = Path.Combine(data, "Hytale", "install", "release", "package", "game", "latest");
            result.GameDirectory.Should().Be(game);
            result.ClientExecutable.Should().Be(HytaleLayout.ClientExecutable(game));
            result.HasAssets.Should().BeTrue();
            File.Exists(result.ClientExecutable).Should().BeTrue();
            if (!OperatingSystem.IsWindows())
            {
                File.GetUnixFileMode(result.ClientExecutable)
                    .Should().HaveFlag(UnixFileMode.UserExecute);
            }

            var discovered = new HytaleDiscovery(new HytaleDiscoveryOptions(
                Home: root,
                XdgDataHome: data)).Discover();
            discovered.Preferred!.GameDirectory.Should().Be(game);
            discovered.Preferred.Installed.Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesToReplaceAnInstallWithoutForce()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "package.zip");
            WriteArchive(archive, "Client/HytaleClient", "client", "Assets.zip", "assets");
            var installer = new HytaleInstaller(
                new HttpClient(new EmptyHandler()),
                Path.Combine(root, "Hytale"));
            await installer.InstallAsync(new HytaleInstallRequest(ArchivePath: archive));

            var again = async () => await installer.InstallAsync(
                new HytaleInstallRequest(ArchivePath: archive));
            await again.Should().ThrowAsync<HytaleInstallException>()
                .WithMessage("*already installed*--force*");

            var replaced = await installer.InstallAsync(
                new HytaleInstallRequest(ArchivePath: archive, Force: true));
            File.Exists(replaced.ClientExecutable).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesAZipEntryThatEscapesTheStagingDirectory()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "unsafe.zip");
            WriteArchive(
                archive,
                "Client/HytaleClient", "client",
                "Assets.zip", "assets",
                "../escaped.txt", "no");
            var installer = new HytaleInstaller(
                new HttpClient(new EmptyHandler()),
                Path.Combine(root, "Hytale"));

            var install = async () => await installer.InstallAsync(
                new HytaleInstallRequest(ArchivePath: archive));
            await install.Should().ThrowAsync<HytaleInstallException>()
                .WithMessage("*unsafe path*");
            File.Exists(Path.Combine(root, "Hytale", "escaped.txt")).Should().BeFalse();
            Directory.Exists(Path.Combine(root, "Hytale", "install", "release", "package", "game", "latest"))
                .Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadsWithTheOfficialDeviceFlowAndVerifiesTheManifestHash()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = ArchiveBytes("Client/HytaleClient", "client", "Assets.zip", "assets");
            var hash = Convert.ToHexString(SHA256.HashData(archive)).ToLowerInvariant();
            var handler = new DeviceFlowHandler(archive, hash);
            var http = new HttpClient(handler);
            var installer = new HytaleInstaller(
                http,
                Path.Combine(root, "Hytale"),
                "https://auth.test",
                "https://data.test",
                static (_, _) => Task.CompletedTask,
                http);
            HytaleSignIn? shown = null;

            var result = await installer.InstallAsync(
                new HytaleInstallRequest("release"),
                signIn =>
                {
                    shown = signIn;
                    return Task.CompletedTask;
                });

            shown.Should().NotBeNull();
            shown!.UserCode.Should().Be("ABCD-EFGH");
            shown.VerificationUriComplete.Should().Contain("ABCD-EFGH");
            result.Version.Should().Be("2026.12.04-test");
            File.Exists(result.ClientExecutable).Should().BeTrue();
            handler.AuthorizationHeaders.Should().OnlyContain(
                value => value.Scheme == "Bearer" && value.Parameter == "access-token");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InstallsAPwrFullBuildThroughButlerAndPromotesItAtomically()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = TestTree.NewRoot();
        try
        {
            var officialRoot = Path.Combine(root, "Hytale");
            var butler = Path.Combine(officialRoot, "butler", "butler");
            Directory.CreateDirectory(Path.GetDirectoryName(butler)!);
            File.WriteAllText(butler, """
                #!/bin/sh
                for last in "$@"; do :; done
                mkdir -p "$last/Client"
                printf client > "$last/Client/HytaleClient"
                printf assets > "$last/Assets.zip"
                """);
            File.SetUnixFileMode(
                butler,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var pwrHash = Convert.ToHexString(SHA256.HashData("PWR"u8.ToArray())).ToLowerInvariant();
            var http = new HttpClient(new PwrHandler());
            await using var sessions = new TestProcessSessions(Path.Combine(root, "sessions"));
            var installer = new HytaleInstaller(
                http,
                officialRoot,
                "https://auth.test",
                "https://data.test",
                static (_, _) => Task.CompletedTask,
                http,
                processSessions: sessions);
            var descriptor = $$"""
                {
                  "SourceType": "pattern",
                  "Pattern": {
                    "BaseUrl": "https://mirror.test",
                    "FullBuildUrl": "https://mirror.test/build.pwr",
                    "Sha256": "{{pwrHash}}",
                    "VersionDiscovery": { "Method": "static-list", "StaticVersions": [3] }
                  }
                }
                """;
            var mirror = new HytaleMirror(
                "pwr", "PWR", "fixture", descriptor, DateTimeOffset.UtcNow);

            var result = await installer.InstallFromMirrorAsync(
                mirror,
                patchline: "release",
                version: null,
                force: false,
                progress: null);

            result.ArchivePath.Should().EndWith(".pwr");
            File.Exists(result.ClientExecutable).Should().BeTrue();
            File.Exists(Path.Combine(result.GameDirectory, "Assets.zip")).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InstallsAJsonIndexBuildWithItsExplicitDigest()
    {
        var root = TestTree.NewRoot();
        try
        {
            var zip = ArchiveBytes(
                "Client/HytaleClient", "client",
                "Assets.zip", "assets");
            var hash = Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant();
            var handler = new JsonIndexHandler(zip);
            var http = new HttpClient(handler);
            var installer = new HytaleInstaller(
                http,
                Path.Combine(root, "Hytale"),
                "https://auth.test",
                "https://data.test",
                static (_, _) => Task.CompletedTask,
                http);
            var descriptor = $$"""
                {
                  "SchemaVersion": 1,
                  "SourceType": "json-index",
                  "JsonIndex": {
                    "ApiUrl": "https://mirror.test/index.json",
                    "FileNamePattern": { "Full": "v{version}-{os}-{arch}.zip" },
                    "Sha256": "{{hash}}"
                  }
                }
                """;
            var mirror = new HytaleMirror(
                "index", "Index", "fixture", descriptor, DateTimeOffset.UtcNow);

            var result = await installer.InstallFromMirrorAsync(
                mirror, "release", version: null, force: false, progress: null);

            result.Version.Should().Be("9");
            result.Build.Should().Be(9);
            File.Exists(result.ClientExecutable).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesAMirrorBuildWithoutChecksum()
    {
        var root = TestTree.NewRoot();
        try
        {
            var http = new HttpClient(new PwrHandler());
            var installer = new HytaleInstaller(
                http,
                Path.Combine(root, "Hytale"),
                "https://auth.test",
                "https://data.test",
                static (_, _) => Task.CompletedTask,
                http);
            const string descriptor = """
                {
                  "SourceType": "pattern",
                  "Pattern": {
                    "BaseUrl": "https://mirror.test",
                    "FullBuildUrl": "https://mirror.test/build.pwr",
                    "VersionDiscovery": { "Method": "static-list", "StaticVersions": [3] }
                  }
                }
                """;
            var mirror = new HytaleMirror(
                "pwr", "PWR", "fixture", descriptor, DateTimeOffset.UtcNow);

            var install = async () => await installer.InstallFromMirrorAsync(
                mirror, "release", version: null, force: false, progress: null);

            await install.Should().ThrowAsync<HytaleInstallException>()
                .WithMessage("*Pattern.Sha256*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InstallsAZipFullBuildFromAUserMirror()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = ArchiveBytes("Client/HytaleClient", "client", "Assets.zip", "assets");
            var zipHash = Convert.ToHexString(SHA256.HashData(archive)).ToLowerInvariant();
            var http = new HttpClient(new ZipHandler(archive));
            var installer = new HytaleInstaller(
                http,
                Path.Combine(root, "Hytale"),
                "https://auth.test",
                "https://data.test",
                static (_, _) => Task.CompletedTask,
                http);
            var descriptor = $$"""
                {
                  "SourceType": "pattern",
                  "Pattern": {
                    "BaseUrl": "https://mirror.test",
                    "FullBuildUrl": "https://mirror.test/builds/{version}.zip",
                    "Sha256": "{{zipHash}}",
                    "VersionDiscovery": {
                      "Method": "static-list",
                      "StaticVersions": [4, 9]
                    }
                  }
                }
                """;
            var mirror = new HytaleMirror(
                "community", "Community", "fixture", descriptor, DateTimeOffset.UtcNow);

            var result = await installer.InstallFromMirrorAsync(
                mirror,
                patchline: "release",
                version: null,
                force: false,
                progress: null);

            result.Version.Should().Be("9");
            result.ArchivePath.Should().EndWith(".zip");
            File.Exists(result.ClientExecutable).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task FallsBackToTheNextEnabledMirrorWhenADownloadFails()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = ArchiveBytes("Client/HytaleClient", "client", "Assets.zip", "assets");
            var hash = Convert.ToHexString(SHA256.HashData(archive)).ToLowerInvariant();
            var handler = new FallbackMirrorHandler(archive);
            var http = new HttpClient(handler);
            var installer = new HytaleInstaller(
                http,
                Path.Combine(root, "Hytale"),
                "https://auth.test",
                "https://data.test",
                static (_, _) => Task.CompletedTask,
                http);
            var broken = new HytaleMirror(
                "broken",
                "Broken",
                "fixture",
                $$"""
                {
                  "Priority": 100,
                  "Pattern": {
                    "BaseUrl": "https://broken.test",
                    "FullBuildUrl": "https://broken.test/build.zip",
                    "Sha256": "{{hash}}",
                    "VersionDiscovery": { "Method": "static-list", "StaticVersions": [9] }
                  }
                }
                """,
                DateTimeOffset.UtcNow);
            var healthy = new HytaleMirror(
                "healthy",
                "Healthy",
                "fixture",
                $$"""
                {
                  "Pattern": {
                    "BaseUrl": "https://healthy.test",
                    "FullBuildUrl": "https://healthy.test/build.zip",
                    "Sha256": "{{hash}}",
                    "VersionDiscovery": { "Method": "static-list", "StaticVersions": [9] }
                  }
                }
                """,
                DateTimeOffset.UtcNow);

            var choice = await installer.InstallFromMirrorsAsync(
                [broken, healthy],
                patchline: "release",
                version: null,
                force: false,
                progress: null);

            choice.Mirror.Id.Should().Be("healthy");
            choice.Result.Version.Should().Be("9");
            choice.Skipped.Should().ContainSingle().Which.Should().Contain("Broken");
            File.Exists(choice.Result.ClientExecutable).Should().BeTrue();
            handler.Paths.Should().Contain(path => path.Contains("broken.test"));
            handler.Paths.Should().Contain(path => path.Contains("healthy.test"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AutomaticMirrorSelectionSkipsDisabledAndOrdersByPriority()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = ArchiveBytes("Client/HytaleClient", "client", "Assets.zip", "assets");
            var hash = Convert.ToHexString(SHA256.HashData(archive)).ToLowerInvariant();
            var handler = new FallbackMirrorHandler(archive);
            var http = new HttpClient(handler);
            var installer = new HytaleInstaller(
                http,
                Path.Combine(root, "Hytale"),
                "https://auth.test",
                "https://data.test",
                static (_, _) => Task.CompletedTask,
                http);
            var disabled = new HytaleMirror(
                "disabled",
                "Disabled",
                "fixture",
                $$"""
                {
                  "Priority": 1000,
                  "Enabled": false,
                  "Pattern": {
                    "BaseUrl": "https://disabled.test",
                    "FullBuildUrl": "https://disabled.test/build.zip",
                    "Sha256": "{{hash}}",
                    "VersionDiscovery": { "Method": "static-list", "StaticVersions": [9] }
                  }
                }
                """,
                DateTimeOffset.UtcNow);
            var first = new HytaleMirror(
                "first",
                "First",
                "fixture",
                $$"""
                {
                  "Priority": 10,
                  "Pattern": {
                    "BaseUrl": "https://first.test",
                    "FullBuildUrl": "https://first.test/build.zip",
                    "Sha256": "{{hash}}",
                    "VersionDiscovery": { "Method": "static-list", "StaticVersions": [9] }
                  }
                }
                """,
                DateTimeOffset.UtcNow);
            var second = new HytaleMirror(
                "second",
                "Second",
                "fixture",
                $$"""
                {
                  "Priority": 1,
                  "Pattern": {
                    "BaseUrl": "https://second.test",
                    "FullBuildUrl": "https://second.test/build.zip",
                    "Sha256": "{{hash}}",
                    "VersionDiscovery": { "Method": "static-list", "StaticVersions": [9] }
                  }
                }
                """,
                DateTimeOffset.UtcNow);

            var choice = await installer.InstallFromMirrorsAsync(
                [second, disabled, first],
                patchline: "release",
                version: null,
                force: false,
                progress: null);

            choice.Mirror.Id.Should().Be("first");
            handler.Paths.Should().NotContain(path => path.Contains("disabled.test"));
            handler.Paths.Should().Contain(path => path.Contains("first.test"));
            handler.Paths.Should().NotContain(path => path.Contains("second.test"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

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

    private static void WriteArchive(string path, params string[] pairs) =>
        File.WriteAllBytes(path, ArchiveBytes(pairs));

    private sealed class JsonIndexHandler(byte[] archive) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/index.json")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $$"""
                        {
                          "hytale": {
                            "release": {
                              "linux": {
                                "v9-linux-amd64.zip": "https://mirror.test/files/v9-linux-amd64.zip"
                              }
                            }
                          }
                        }
                        """),
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(archive),
            });
        }
    }

    private sealed class PwrHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent("PWR"u8.ToArray()),
            });
    }

    private sealed class FallbackMirrorHandler(byte[] archive) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Paths.Add(uri.Host + uri.AbsolutePath);
            if (uri.Host == "broken.test")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(archive),
            });
        }
    }

    private sealed class ZipHandler(byte[] archive) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(archive),
            });
    }

    private sealed class EmptyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No network was expected.");
    }

    private sealed class DeviceFlowHandler(byte[] archive, string hash) : HttpMessageHandler
    {
        public List<AuthenticationHeaderValue> AuthorizationHeaders { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization is { } authorization)
                AuthorizationHeaders.Add(authorization);
            var path = request.RequestUri!.AbsolutePath;
            if (path.StartsWith("/patches/", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            var body = path switch
            {
                "/oauth2/device/auth" => """
                    {"device_code":"device","user_code":"ABCD-EFGH",
                     "verification_uri":"https://auth.test/verify",
                     "verification_uri_complete":"https://auth.test/verify?user_code=ABCD-EFGH",
                     "expires_in":600,"interval":5}
                    """,
                "/oauth2/token" => """{"access_token":"access-token"}""",
                "/game-assets/version/release.json" =>
                    """{"url":"https://data.test/manifest.json"}""",
                "/manifest.json" => $$"""
                    {"version":"2026.12.04-test",
                     "download_url":"patches/game.zip",
                     "sha256":"{{hash}}"}
                    """,
                "/game-assets/patches/game.zip" =>
                    """{"url":"https://cdn.test/game.zip"}""",
                "/game.zip" => null,
                _ => throw new InvalidOperationException($"Unexpected URL {request.RequestUri}"),
            };
            if (body is null)
            {
                var content = new ByteArrayContent(archive);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = content,
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body),
            });
        }
    }

    [Fact]
    public async Task RefusesADifferentialPwrImportBeforeRunningButler()
    {
        var root = TestTree.NewRoot();
        try
        {
            var archive = Path.Combine(root, "70_to_72.pwr");
            await File.WriteAllTextAsync(archive, "PWR");
            var http = new HttpClient(new EmptyHandler());
            var installer = new HytaleInstaller(
                http,
                Path.Combine(root, "Hytale"),
                "https://auth.test",
                "https://data.test",
                static (_, _) => Task.CompletedTask,
                http);

            var install = async () => await installer.InstallAsync(
                new HytaleInstallRequest(ArchivePath: archive));

            await install.Should().ThrowAsync<HytaleInstallException>()
                .WithMessage("*differential patch*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesASecondInstallWhileTheRootLockIsHeld()
    {
        var root = TestTree.NewRoot();
        try
        {
            var officialRoot = Path.Combine(root, "Hytale");
            Directory.CreateDirectory(officialRoot);
            var archive = Path.Combine(root, "client.zip");
            WriteArchive(
                archive,
                "Client/HytaleClient", "client",
                "Assets.zip", "assets");
            using var held = new FileStream(
                Path.Combine(officialRoot, ".install.lock"),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
            var http = new HttpClient(new EmptyHandler());
            var installer = new HytaleInstaller(
                http,
                officialRoot,
                "https://auth.test",
                "https://data.test",
                static (_, _) => Task.CompletedTask,
                http);

            var install = async () => await installer.InstallAsync(
                new HytaleInstallRequest(ArchivePath: archive));

            await install.Should().ThrowAsync<HytaleInstallException>()
                .WithMessage("*Another Hytale install*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ParsesEveryPublishedFullBuildNameShape()
    {
        HytaleInstaller.NumericBuild("0_to_72.pwr").Should().Be(72);
        HytaleInstaller.NumericBuild("v72-linux-amd64.pwr").Should().Be(72);
        HytaleInstaller.NumericBuild("72").Should().Be(72);
        HytaleInstaller.NumericBuild("release-0.9").Should().BeNull();
        HytaleInstaller.NumericBuild(null).Should().BeNull();
    }
}
