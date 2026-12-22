using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Re.Eco.Hytale;
using Re.Eco.Hytale.Tests;
using Re.GameKit;
using Re.Module.Hytale;
using Re.Module.Testing;
using Re.Product;
using Re.Testing;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleDifferentialUpdateTests
{
    [Fact]
    public async Task AppliesTheOfficialPatchChainAndRecordsEveryStep()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = TestTree.NewRoot();
        try
        {
            var (installer, game, handler, sessions) = Host(root);
            await using var ownedSessions = sessions;
            await InstallAsync(installer, root);
            await SetMarkerAsync(installer, version: "A", build: 70);
            var update = Update(game, installer);

            var result = await update.ApplyAsync(new GameUpdateRequest(
                Confirmed: true, AllowDownload: true));

            result.Updated.Should().BeTrue();
            result.FromVersion.Should().Be("A");
            result.ToVersion.Should().Be("C");
            result.Steps.Should().ContainInOrder("resolved", "downloaded", "patch 70->71", "patch 71->72", "recorded");
            handler.PatchDownloads.Should().Be(2);

            var marker = HytaleClientMarker.TryRead(installer.MarkerPath("release"));
            marker.Should().NotBeNull();
            marker!.Build.Should().Be(72);
            marker.Version.Should().Be("C");
            marker.PendingBuild.Should().BeNull();
            marker.PendingVersion.Should().BeNull();
            marker.Source.Should().Be("official");
            marker.Files.Should().Contain(file => file.Path == "patched.txt");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ResumesAPendingUpdateFromTheLastRecordedBuild()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = TestTree.NewRoot();
        try
        {
            var (installer, game, handler, sessions) = Host(root);
            await using var ownedSessions = sessions;
            await InstallAsync(installer, root);
            await SetMarkerAsync(
                installer,
                version: "B",
                build: 71,
                pendingBuild: 72,
                pendingVersion: "C");
            var update = Update(game, installer);

            var check = await update.CheckAsync(null);
            check.Available.Should().BeTrue();
            check.Detail.Should().Contain("interrupted");
            check.Summary.Should().Contain("71");

            var verify = await new HytaleClientVerify(game, installer).VerifyAsync(null);
            verify.Complete.Should().BeFalse();
            verify.ChecksKind.Should().Be("update-pending");

            var result = await update.ApplyAsync(new GameUpdateRequest(
                Confirmed: true, AllowDownload: true));

            result.Steps.Should().Contain("patch 71->72");
            result.Steps.Should().NotContain("patch 70->71");
            handler.PatchDownloads.Should().Be(1);
            HytaleClientMarker.TryRead(installer.MarkerPath("release"))!.Build.Should().Be(72);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RecoversTheInstalledBuildFromTheDisplayVersion()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = TestTree.NewRoot();
        try
        {
            var (installer, game, handler, sessions) = Host(root);
            await using var ownedSessions = sessions;
            await InstallAsync(installer, root);
            await SetMarkerAsync(installer, version: "B", build: null);
            var update = Update(game, installer);

            var result = await update.ApplyAsync(new GameUpdateRequest(
                Confirmed: true, AllowDownload: true));

            result.Updated.Should().BeTrue();
            result.ToVersion.Should().Be("C");
            handler.PatchDownloads.Should().Be(1);
            var marker = HytaleClientMarker.TryRead(installer.MarkerPath("release"))!;
            marker.Build.Should().Be(72);
            marker.Version.Should().Be("C");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task FallsBackToTheFullArchiveWhenThePatchEndpointFails()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (installer, game, handler, sessions) = Host(root, failPatchEndpoint: true);
            await using var ownedSessions = sessions;
            await InstallAsync(installer, root);
            await SetMarkerAsync(installer, version: "A", build: 70);
            var update = Update(game, installer);

            var result = await update.ApplyAsync(new GameUpdateRequest(
                Confirmed: true, AllowDownload: true));

            result.Updated.Should().BeTrue();
            result.ToVersion.Should().Be("2026.12.04-test");
            result.Warnings.Should().Contain(note => note.Contains("full archive", StringComparison.OrdinalIgnoreCase));
            handler.PatchDownloads.Should().Be(0);
            handler.ArchiveDownloads.Should().Be(1);

            var marker = HytaleClientMarker.TryRead(installer.MarkerPath("release"))!;
            marker.Version.Should().Be("2026.12.04-test");
            marker.Build.Should().BeNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesToContinueAPatchChainOverAModifiedTree()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = TestTree.NewRoot();
        try
        {
            var (installer, game, handler, sessions) = Host(root);
            await using var ownedSessions = sessions;
            await InstallAsync(installer, root);
            await SetMarkerAsync(installer, version: "A", build: 70);
            var client = HytaleLayout.ClientExecutable(installer.GameDirectory("release"));
            File.AppendAllText(client, "manual edit");
            var update = Update(game, installer);

            var apply = async () => await update.ApplyAsync(new GameUpdateRequest(
                Confirmed: true, AllowDownload: true));

            var exception = (await apply.Should().ThrowAsync<GameUpdateException>()).Which;
            exception.Code.Should().Be(GameUpdateErrorCodes.ApplyFailed);
            exception.Message.Should().Contain("no longer matches");
            handler.PatchDownloads.Should().Be(0);
            HytaleClientMarker.TryRead(installer.MarkerPath("release"))!
                .PendingBuild.Should().BeNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CheckReportsAPendingUpdateWithoutANetworkCall()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = TestTree.NewRoot();
        try
        {
            var (installer, game, handler, sessions) = Host(root);
            await using var ownedSessions = sessions;
            await InstallAsync(installer, root);
            await SetMarkerAsync(
                installer,
                version: "B",
                build: 71,
                pendingBuild: 72,
                pendingVersion: "C");
            handler.Reset();
            var update = Update(game, installer);

            var check = await update.CheckAsync(null);

            check.Available.Should().BeTrue();
            check.Source.Should().Be("local");
            check.Detail.Should().Contain("interrupted");
            handler.Requests.Should().Be(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InstallRecordsANumericArchiveNameAsTheBuild()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (installer, _, _, sessions) = Host(root);
            await using var ownedSessions = sessions;
            var archive = Path.Combine(root, "70.zip");
            WriteArchive(archive, "Client/HytaleClient", "client", "Assets.zip", "assets");

            var result = await installer.InstallAsync(
                new HytaleInstallRequest(ArchivePath: archive));

            result.Build.Should().Be(70);
            HytaleClientMarker.TryRead(installer.MarkerPath("release"))!.Build.Should().Be(70);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TheOfficialPatchRouteIsAlsoAnArtifactPatchPlan()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (installer, _, handler, sessions) = Host(root);
            await using var ownedSessions = sessions;
            var source = new HytaleOfficialPatchSource(installer, "release");

            var plan = await source.ResolvePatchPlanAsync("70", "72");

            plan.BaselineVersion.Should().Be("70");
            plan.TargetVersion.Should().Be("72");
            plan.Steps.Select(step => (step.From, step.To)).Should().Equal(
                ("70", "71"), ("71", "72"));
            plan.Steps.Select(step => step.Url.ToString()).Should().Equal(
                "https://data.test/patch/70-71.pwr",
                "https://data.test/patch/71-72.pwr");
            FluentActions.Invoking(() => ArtifactPolicy.ValidatePatchPlan(plan))
                .Should().NotThrow();

            var resolved = await new ArtifactPatchResolver([source])
                .ResolveAsync("70", "72");
            resolved.Steps.Should().HaveCount(2);
            handler.PatchDownloads.Should().Be(0,
                "planning reads metadata only and applies no patch");

            var limited = async () => await source.ResolvePatchPlanAsync("70", "73");
            var noTarget = await limited.Should().ThrowAsync<HytalePatchException>();
            noTarget.Which.Message.Should().Contain("does not end at");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task APatchOnlyMirrorUpdatesWithoutAFullBuild()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = TestTree.NewRoot();
        try
        {
            var (installer, game, handler, sessions) = Host(root, failPatchEndpoint: true);
            await using var ownedSessions = sessions;
            await InstallAsync(installer, root);
            await SetMarkerAsync(installer, version: "A", build: 70);
            var mirrors = new HytaleMirrors(new InMemoryStore());
            await mirrors.AddAsync("Community", "fixture", """
                {
                  "SourceType": "pattern",
                  "Priority": 100,
                  "Pattern": {
                    "BaseUrl": "https://mirror.test",
                    "DiffPatchUrl": "{base}/patch/{from}-{to}.pwr",
                    "DiffBasedBranches": [ "release" ],
                    "VersionDiscovery": {
                      "Method": "static-list",
                      "StaticVersions": [ 70, 71, 72 ]
                    }
                  }
                }
                """);
            var update = new HytaleClientUpdate(game, installer, mirrors);

            var check = await update.CheckAsync(null);
            check.Available.Should().BeTrue();
            check.Source.Should().Be("mirror");
            check.AvailableVersion.Should().Be("72");
            check.Changes.Should().Contain(change =>
                change.Contains("differential patch", StringComparison.OrdinalIgnoreCase));
            check.Changes.Should().NotContain(change =>
                change.Contains("full archive", StringComparison.OrdinalIgnoreCase));

            var result = await update.ApplyAsync(new GameUpdateRequest(
                Confirmed: true, AllowDownload: true));

            result.Updated.Should().BeTrue(result.Summary);
            result.FromVersion.Should().Be("A");
            result.ToVersion.Should().Be("72");
            result.Steps.Should().ContainInOrder(
                "resolved", "downloaded", "patch 70->71", "patch 71->72", "recorded");
            handler.PatchDownloads.Should().Be(2);
            handler.ArchiveDownloads.Should().Be(0);
            var marker = HytaleClientMarker.TryRead(installer.MarkerPath("release"))!;
            marker.Build.Should().Be(72);
            marker.Version.Should().Be("72");
            marker.Source.Should().Be("mirror");
            marker.PendingBuild.Should().BeNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static HytaleClientUpdate Update(HytaleGame game, HytaleInstaller installer) =>
        new(game, installer, new HytaleMirrors(new InMemoryStore()));

    private static async Task InstallAsync(HytaleInstaller installer, string root)
    {
        var archive = Path.Combine(root, "client.zip");
        WriteArchive(
            archive,
            "Client/HytaleClient", "client",
            "Assets.zip", "assets",
            "Server/HytaleServer.jar", "server");
        await installer.InstallAsync(new HytaleInstallRequest(ArchivePath: archive));
    }

    private static Task SetMarkerAsync(
        HytaleInstaller installer,
        string version,
        int? build,
        int? pendingBuild = null,
        string? pendingVersion = null)
    {
        var path = installer.MarkerPath("release");
        var marker = HytaleClientMarker.TryRead(path)
            ?? throw new InvalidOperationException("The install wrote no marker.");
        return HytaleClientMarker.WriteAsync(path, marker with
        {
            Version = version,
            Build = build,
            PendingBuild = pendingBuild,
            PendingVersion = pendingVersion,
            Source = "official",
        });
    }

    private static (HytaleInstaller Installer, HytaleGame Game, PatchHandler Handler,
        TestProcessSessions Sessions) Host(
        string root,
        bool failPatchEndpoint = false)
    {
        var officialRoot = Path.Combine(root, "Hytale");
        var archive = ArchiveBytes(
            "Client/HytaleClient", "patched-client",
            "Assets.zip", "assets",
            "Server/HytaleServer.jar", "server");
        var handler = new PatchHandler(archive, failPatchEndpoint);
        var http = new HttpClient(handler);
        var sessions = new TestProcessSessions(Path.Combine(root, "sessions"));
        var installer = new HytaleInstaller(
            http,
            officialRoot,
            "https://auth.test",
            "https://data.test",
            static (_, _) => Task.CompletedTask,
            http,
            processSessions: sessions)
        {
            AccessToken = _ => Task.FromResult<string?>("access-token"),
        };
        var game = new HytaleGame(
            new HytaleState(new InMemoryStore(), Path.Combine(root, "rook")),
            new HytaleDiscovery(new HytaleDiscoveryOptions(
                Root: officialRoot,
                Home: root,
                XdgDataHome: Path.Combine(root, "xdg"))),
            TestTree.Probe(),
            () => false);
        WriteButler(officialRoot);
        return (installer, game, handler, sessions);
    }

    private static void WriteButler(string officialRoot)
    {
        var path = Path.Combine(officialRoot, "butler", "butler");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """
            #!/bin/sh
            if [ "$1" = "version" ]; then echo "butler 1.0"; exit 0; fi
            for last in "$@"; do target="$last"; done
            patch="$4"
            printf patched > "$target/patched.txt"
            cp "$patch" "$target/applied.patch"
            """);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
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

    private sealed class PatchHandler(byte[] archive, bool failPatchEndpoint) : HttpMessageHandler
    {
        private static readonly string Os = OperatingSystem.IsWindows()
            ? "windows"
            : OperatingSystem.IsMacOS()
                ? "darwin"
                : "linux";
        private static readonly string Arch = RuntimeInformation.OSArchitecture == Architecture.Arm64
            ? "arm64"
            : "amd64";

        public int PatchDownloads { get; private set; }

        public int ArchiveDownloads { get; private set; }

        public int Requests { get; private set; }

        public void Reset()
        {
            PatchDownloads = 0;
            ArchiveDownloads = 0;
            Requests = 0;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct)
        {
            Requests++;
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/version/release/launcher.json")
                return Json("""{"version":"9.9.9"}""");
            if (path.StartsWith("/patches/", StringComparison.Ordinal))
            {
                if (failPatchEndpoint)
                    return Status(HttpStatusCode.InternalServerError);
                var prefix = $"/patches/{Os}/{Arch}/release/";
                if (!path.StartsWith(prefix, StringComparison.Ordinal))
                    return Status(HttpStatusCode.NotFound);
                return path[prefix.Length..] switch
                {
                    "0" => Json("""
                        {"steps":[{"from":0,"to":72,"pwr":"https://data.test/patch/full.pwr","versionName":"C"}]}
                        """),
                    "1" => Json("""
                        {"steps":[
                          {"from":1,"to":70,"pwr":"https://data.test/patch/1-70.pwr","versionName":"A"},
                          {"from":70,"to":71,"pwr":"https://data.test/patch/70-71.pwr","versionName":"B"},
                          {"from":71,"to":72,"pwr":"https://data.test/patch/71-72.pwr","versionName":"C"}
                        ]}
                        """),
                    "70" => Json("""
                        {"steps":[
                          {"from":70,"to":71,"pwr":"https://data.test/patch/70-71.pwr","versionName":"B"},
                          {"from":71,"to":72,"pwr":"https://data.test/patch/71-72.pwr","versionName":"C"}
                        ]}
                        """),
                    "71" => Json("""
                        {"steps":[{"from":71,"to":72,"pwr":"https://data.test/patch/71-72.pwr","versionName":"C"}]}
                        """),
                    _ => Status(HttpStatusCode.NotFound),
                };
            }

            if (path.StartsWith("/patch/", StringComparison.Ordinal))
            {
                PatchDownloads++;
                return Bytes("patch"u8.ToArray(), "application/octet-stream");
            }

            if (path == "/game-assets/version/release.json")
                return Json("""{"url":"https://data.test/manifest.json"}""");
            if (path == "/manifest.json")
            {
                var hash = Convert.ToHexStringLower(SHA256.HashData(archive));
                return Json($$"""
                    {"version":"2026.12.04-test",
                     "download_url":"patches/game.zip",
                     "sha256":"{{hash}}"}
                    """);
            }

            if (path == "/game-assets/patches/game.zip")
                return Json("""{"url":"https://cdn.test/game.zip"}""");
            if (path == "/game.zip")
            {
                ArchiveDownloads++;
                return Bytes(archive, "application/zip");
            }

            return Status(HttpStatusCode.NotFound);
        }

        private static Task<HttpResponseMessage> Json(string body) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body),
            });

        private static Task<HttpResponseMessage> Bytes(byte[] body, string mediaType)
        {
            var content = new ByteArrayContent(body);
            content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content,
            });
        }

        private static Task<HttpResponseMessage> Status(HttpStatusCode status) =>
            Task.FromResult(new HttpResponseMessage(status));
    }
}
