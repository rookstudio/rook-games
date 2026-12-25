using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Packs;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>The desktop archive-import provider: one typed target creation turns a local Modrinth
/// mrpack, CurseForge zip or Prism/MultiMC instance export into one fresh named instance. These
/// tests cover the real composed module, offline round trips, nested roots, existing-name refusal,
/// rollback and download/CurseForge gates.</summary>
public sealed class MinecraftArchiveImportTests
{
    [Fact]
    public async Task WorkspaceAdvertisesArchiveImportFormats()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var game = fixture.Host.Games.Single();
        var status = await game.InspectAsync();
        var import = status.Capabilities.Workspace!.Import;

        import.Should().NotBeNull();
        import!.Label.Should().Contain("Modrinth").And.Contain("CurseForge").And.Contain("Prism");
        import.Extensions.Should().Equal(".mrpack", ".zip");
        import.Downloads.Should().BeTrue();
    }

    [Fact]
    public async Task PrismRoundTripImportsFreshNamedInstanceAndSelectsItOffline()
    {
        string archive;
        await using (var source = await MinecraftModuleFixture.StartAsync())
        {
            var origin = await source.CreateInstanceAsync(
                "Origin", loader: "fabric", loaderVersion: "0.15.11");
            await source.Ok(
                "minecraft", "instance", "configure", "Origin",
                "--min-memory", "1024",
                "--max-memory", "3072",
                "--width", "1280",
                "--height", "720",
                "--fullscreen",
                "--server", "example.org",
                "--port", "25566",
                "--jvm-args", "-XX:+UseZGC");
            var root = source.StorageRoot(origin);
            Write(root, "options.txt", "options");
            Write(root, "saves/MyWorld/level.dat", "level");
            Write(root, "mods/example.jar", "mod");
            Write(root, "libraries/lib.jar", "library");
            archive = Path.Combine(
                Path.GetTempPath(), $"re-import-roundtrip-{Guid.NewGuid():N}.zip");
            await source.Ok("minecraft", "instance", "export", "Origin", archive);
        }

        try
        {
            await using var fixture = await MinecraftModuleFixture.StartAsync();
            var game = fixture.Host.Games.Single();

            var created = await ((IGameTargetLifecycle)game).CreateTargetAsync(
                new GameTargetCreateRequest("Travel", GameTargetKind.Instance)
                {
                    ImportPath = archive,
                });

            created.Id.Should().Be("travel");
            created.Name.Should().Be("Travel");
            fixture.Http.Requests.Should().BeEmpty();
            var status = await game.InspectAsync();
            status.SelectedInstanceId.Should().Be("travel");
            status.Targets.Should().ContainSingle(target => target.Id == "travel");

            var descriptor = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
                new EntityRef(MinecraftInstance.ComponentId, "travel"));
            descriptor.Should().NotBeNull();
            descriptor!.GameVersion.Should().Be("1.20.1");
            descriptor.Loader.Should().Be(MinecraftLoader.Fabric("0.15.11"));
            descriptor.Launch.MinimumMemoryMiB.Should().Be(1024);
            descriptor.Launch.MaximumMemoryMiB.Should().Be(3072);
            descriptor.Launch.Width.Should().Be(1280);
            descriptor.Launch.Height.Should().Be(720);
            descriptor.Launch.Fullscreen.Should().BeTrue();
            descriptor.Launch.ServerAddress.Should().Be("example.org");
            descriptor.Launch.ExtraJvmArguments.Should().Equal("-XX:+UseZGC");

            var copyRoot = fixture.StorageRoot("travel");
            Read(copyRoot, "options.txt").Should().Be("options");
            Read(copyRoot, "saves/MyWorld/level.dat").Should().Be("level");
            Read(copyRoot, "mods/example.jar").Should().Be("mod");
            Directory.Exists(Path.Combine(copyRoot, "libraries")).Should().BeFalse();
        }
        finally
        {
            if (File.Exists(archive))
                File.Delete(archive);
        }
    }

    [Fact]
    public async Task PrismArchiveWithNestedRootImportsItsGameFiles()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var archive = Path.Combine(fixture.Paths.Data, "nested-prism.zip");
        WriteZip(archive,
            ("Exported/mmc-pack.json", MmcPack("1.20.1")),
            ("Exported/instance.cfg", "name=Ignored\nMinMemAlloc=1024\nMaxMemAlloc=2048\n"),
            ("Exported/.minecraft/options.txt", "nested-options"),
            ("Exported/.minecraft/saves/World/level.dat", "nested-level"));
        var game = fixture.Host.Games.Single();

        var created = await ((IGameTargetLifecycle)game).CreateTargetAsync(
            new GameTargetCreateRequest("Nested", GameTargetKind.Instance)
            {
                ImportPath = archive,
            });

        created.Id.Should().Be("nested");
        Read(fixture.StorageRoot("nested"), "options.txt").Should().Be("nested-options");
        Read(fixture.StorageRoot("nested"), "saves/World/level.dat").Should().Be("nested-level");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task PrismArchiveWithLegitimateTildeNamedFilesImports()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var archive = Path.Combine(fixture.Paths.Data, "tilde-prism.zip");
        WriteZip(archive,
            ("mmc-pack.json", MmcPack("1.20.1")),
            ("instance.cfg", "name=Tilde\n"),
            ("minecraft/resourcepacks/HoxLand Unique Dark/assets/appleskin/textures/~icons.png",
                "tilde-icon"),
            ("minecraft/journeymap/server/5.10/journeymap.server.minecraft~the_end.config",
                "journeymap"));
        var game = fixture.Host.Games.Single();

        var created = await ((IGameTargetLifecycle)game).CreateTargetAsync(
            new GameTargetCreateRequest("Tilde", GameTargetKind.Instance)
            {
                ImportPath = archive,
            });

        created.Id.Should().Be("tilde");
        Read(fixture.StorageRoot("tilde"),
                "resourcepacks/HoxLand Unique Dark/assets/appleskin/textures/~icons.png")
            .Should().Be("tilde-icon");
        Read(fixture.StorageRoot("tilde"),
                "journeymap/server/5.10/journeymap.server.minecraft~the_end.config")
            .Should().Be("journeymap");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ImportRefusesAnExistingInstanceWithoutTouchingItsFiles()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var existing = await fixture.CreateInstanceAsync("Home");
        var root = fixture.StorageRoot(existing);
        Write(root, "options.txt", "original");
        var archive = Path.Combine(fixture.Paths.Data, "home-copy.zip");
        WriteZip(archive,
            ("mmc-pack.json", MmcPack("1.20.1")),
            ("instance.cfg", "name=Home\n"),
            (".minecraft/options.txt", "replacement"));
        var game = fixture.Host.Games.Single();

        var refusal = await FluentActions
            .Awaiting(() => ((IGameTargetLifecycle)game).CreateTargetAsync(
                new GameTargetCreateRequest("Home", GameTargetKind.Instance)
                {
                    ImportPath = archive,
                }))
            .Should().ThrowAsync<GameTargetException>();

        refusal.Which.Code.Should().Be(GameTargetErrorCodes.CreateFailed);
        Read(root, "options.txt").Should().Be("original");
        (await game.InspectAsync()).Targets.Should().ContainSingle(target => target.Id == "home");
    }

    [Fact]
    public async Task PrismImportFailureRollsBackThePartialInstance()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var archive = Path.Combine(fixture.Paths.Data, "broken-prism.zip");
        WriteZip(archive,
            ("mmc-pack.json", """
                {
                  "formatVersion": 1,
                  "components": [
                    { "uid": "net.minecraft", "version": "1.20.1" },
                    { "uid": "local.test", "version": "1.0", "localJar": "patches/missing.jar" }
                  ]
                }
                """),
            (".minecraft/options.txt", "partial"));
        var game = fixture.Host.Games.Single();

        var refusal = await FluentActions
            .Awaiting(() => ((IGameTargetLifecycle)game).CreateTargetAsync(
                new GameTargetCreateRequest("Broken", GameTargetKind.Instance)
                {
                    ImportPath = archive,
                }))
            .Should().ThrowAsync<GameTargetException>();

        refusal.Which.Code.Should().Be(GameTargetErrorCodes.CreateFailed);
        (await game.InspectAsync()).Targets.Should().BeEmpty();
        Directory.Exists(fixture.StorageRoot("broken")).Should().BeFalse();
    }

    [Fact]
    public async Task ArchiveTraversalIsRefusedBeforeAnythingIsCreated()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var directory = Path.Combine(fixture.Paths.Data, "evil");
        Directory.CreateDirectory(directory);
        var archive = Path.Combine(directory, "traversal.zip");
        WriteZip(archive,
            ("mmc-pack.json", MmcPack("1.20.1")),
            ("../escape.txt", "escape"));
        var game = fixture.Host.Games.Single();

        var refusal = await FluentActions
            .Awaiting(() => ((IGameTargetLifecycle)game).CreateTargetAsync(
                new GameTargetCreateRequest("Evil", GameTargetKind.Instance)
                {
                    ImportPath = archive,
                }))
            .Should().ThrowAsync<GameTargetException>();

        refusal.Which.Code.Should().Be(GameTargetErrorCodes.CreateFailed);
        (await game.InspectAsync()).Targets.Should().BeEmpty();
        File.Exists(Path.Combine(directory, "escape.txt")).Should().BeFalse();
        File.Exists(Path.Combine(fixture.Paths.Data, "escape.txt")).Should().BeFalse();
    }

    [Fact]
    public async Task MrpackImportMaterializesOverridesAndRecordsOriginalDigest()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        MapMojangMetadata(fixture);
        var archive = Path.Combine(fixture.Paths.Data, "import.mrpack");
        WriteMrpack(
            archive,
            versionId: "1.0.0",
            name: "Import Pack",
            overrides:
            [
                ("scripts/hello.js", "hello"),
                ("config/import.toml", "enabled=true"),
            ]);
        var game = fixture.Host.Games.Single();

        var created = await ((IGameTargetLifecycle)game).CreateTargetAsync(
            new GameTargetCreateRequest("Packed", GameTargetKind.Instance)
            {
                ImportPath = archive,
                AllowDownload = true,
            });

        created.Id.Should().Be("packed");
        (await game.InspectAsync()).SelectedInstanceId.Should().Be("packed");
        var root = fixture.StorageRoot("packed");
        Read(root, "scripts/hello.js").Should().Be("hello");
        Read(root, "config/import.toml").Should().Be("enabled=true");
        var descriptor = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
            new EntityRef(MinecraftInstance.ComponentId, "packed"));
        descriptor!.Pack.Should().NotBeNull();
        descriptor.Pack!.Format.Should().Be("mrpack");
        descriptor.Pack.Name.Should().Be("Import Pack");
        descriptor.Pack.Version.Should().Be("1.0.0");
        descriptor.Pack.Digest.Should().Be(
            "sha256:" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(archive))));
        var state = await fixture.Host.ModuleStore.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, "packed"));
        state!.ActiveGeneration.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task NestedMrpackRootIsNormalizedAndImported()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        MapMojangMetadata(fixture);
        var archive = Path.Combine(fixture.Paths.Data, "wrapped.zip");
        WriteZip(archive,
            ("Wrapper/modrinth.index.json", MrpackIndex("1.0.0", "Wrapped Pack", [])),
            ("Wrapper/overrides/scripts/wrapped.js", "wrapped"));
        var game = fixture.Host.Games.Single();

        var created = await ((IGameTargetLifecycle)game).CreateTargetAsync(
            new GameTargetCreateRequest("Wrapped", GameTargetKind.Instance)
            {
                ImportPath = archive,
                AllowDownload = true,
            });

        created.Id.Should().Be("wrapped");
        Read(fixture.StorageRoot("wrapped"), "scripts/wrapped.js").Should().Be("wrapped");
        var descriptor = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
            new EntityRef(MinecraftInstance.ComponentId, "wrapped"));
        descriptor!.Pack!.Digest.Should().Be(
            "sha256:" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(archive))));
    }

    [Fact]
    public async Task NestedMrpackRootWithTildeOverrideIsNormalizedAndImported()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        MapMojangMetadata(fixture);
        var archive = Path.Combine(fixture.Paths.Data, "tilde-wrapped.zip");
        WriteZip(archive,
            ("Wrapper/modrinth.index.json", MrpackIndex("1.0.0", "Wrapped Tilde", [])),
            ("Wrapper/overrides/scripts/~wrapped.js", "wrapped-tilde"));
        var game = fixture.Host.Games.Single();

        var created = await ((IGameTargetLifecycle)game).CreateTargetAsync(
            new GameTargetCreateRequest("Wrapped Tilde", GameTargetKind.Instance)
            {
                ImportPath = archive,
                AllowDownload = true,
            });

        created.Id.Should().Be("wrapped-tilde");
        Read(fixture.StorageRoot("wrapped-tilde"), "scripts/~wrapped.js")
            .Should().Be("wrapped-tilde");
    }

    [Fact]
    public async Task MrpackDownloadsAreRefusedWithoutTheDownloadGrantAndLeaveNoInstance()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var archive = Path.Combine(fixture.Paths.Data, "downloads.mrpack");
        WriteMrpack(
            archive,
            versionId: "1.0.0",
            name: "Download Pack",
            files:
            [
                new
                {
                    path = "mods/example.jar",
                    hashes = new { sha512 = new string('a', 128) },
                    env = new { client = "required", server = "required" },
                    downloads = new[] { "https://cdn.modrinth.com/data/example/example.jar" },
                    fileSize = 4,
                },
            ],
            overrides: [("scripts/hello.js", "hello")]);
        var game = fixture.Host.Games.Single();

        var refusal = await FluentActions
            .Awaiting(() => ((IGameTargetLifecycle)game).CreateTargetAsync(
                new GameTargetCreateRequest("Guarded", GameTargetKind.Instance)
                {
                    ImportPath = archive,
                    AllowDownload = false,
                }))
            .Should().ThrowAsync<GameTargetException>();

        refusal.Which.Message.Should().Contain("download");
        (await game.InspectAsync()).Targets.Should().BeEmpty();
        Directory.Exists(fixture.StorageRoot("guarded")).Should().BeFalse();
        fixture.Http.Requests.Should().BeEmpty();
        var state = await fixture.Host.ModuleStore.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, "guarded"));
        state.Should().BeNull();
    }

    [Fact]
    public async Task CurseForgeArchiveIsRefusedBeforeAnyRequestWithoutItsGates()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var archive = Path.Combine(fixture.Paths.Data, "curseforge.zip");
        WriteZip(archive, ("manifest.json", """
            {
              "manifestType": "minecraftModpack",
              "manifestVersion": 1,
              "name": "CF Pack",
              "version": "1.0.0",
              "files": [],
              "minecraft": { "version": "1.20.1", "modLoaders": [] },
              "overrides": "overrides"
            }
            """));
        var game = fixture.Host.Games.Single();

        var noConsent = await FluentActions.Awaiting(() =>
                ((IGameTargetLifecycle)game).CreateTargetAsync(
                    new GameTargetCreateRequest("Curse", GameTargetKind.Instance)
                    {
                        ImportPath = archive,
                        AllowDownload = false,
                    }))
            .Should().ThrowAsync<GameTargetException>();
        noConsent.Which.Message.Should().Contain("--allow-sources");
        fixture.Http.Requests.Should().BeEmpty();

        var noKey = await FluentActions.Awaiting(() =>
                ((IGameTargetLifecycle)game).CreateTargetAsync(
                    new GameTargetCreateRequest("Curse", GameTargetKind.Instance)
                    {
                        ImportPath = archive,
                        AllowDownload = true,
                    }))
            .Should().ThrowAsync<GameTargetException>();
        noKey.Which.Message.Should().Contain("RELIB_CURSEFORGE_API_KEY");
        fixture.Http.Requests.Should().BeEmpty();
        (await game.InspectAsync()).Targets.Should().BeEmpty();
    }

    [Fact]
    public async Task CurseForgeArchiveImportResolvesItsFileAndOverridesThroughFakeHttp()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync(
            configuration: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["RELIB_CURSEFORGE_API_KEY"] = "test-key",
            },
            routeModuleReconciliationThroughTestHttp: true);
        MapMojangMetadata(fixture);
        var bytes = Encoding.UTF8.GetBytes("curse-mod-bytes");
        var sha1 = Convert.ToHexStringLower(SHA1.HashData(bytes));
        var apiKeys = new List<string?>();
        fixture.Http.Map(
            request => request.RequestUri is { } uri
                && uri.Host == "api.curseforge.com"
                && uri.AbsolutePath == "/v1/mods/238222/files/111",
            request =>
            {
                apiKeys.Add(request.Headers.TryGetValues("x-api-key", out var values)
                    ? values.Single()
                    : null);
                return Json($$"""
                    {
                      "data": {
                        "id": 111,
                        "modId": 238222,
                        "displayName": "Example Mod 1.0",
                        "fileName": "example.jar",
                        "fileDate": "2026-01-01T00:00:00Z",
                        "fileLength": {{bytes.Length}},
                        "downloadUrl": "https://edge.forgecdn.net/files/111/example.jar",
                        "gameVersions": ["1.20.1", "Fabric"],
                        "hashes": [ { "value": "{{sha1}}", "algo": 1 } ],
                        "dependencies": [],
                        "releaseType": 1
                      }
                    }
                    """);
            });
        fixture.Http.Map(
            request => request.RequestUri is { } uri
                && uri.Host == "api.curseforge.com"
                && uri.AbsolutePath == "/v1/mods/238222",
            request =>
            {
                apiKeys.Add(request.Headers.TryGetValues("x-api-key", out var values)
                    ? values.Single()
                    : null);
                return Json("""
                    {
                      "data": {
                        "id": 238222,
                        "name": "Example Mod",
                        "slug": "example-mod",
                        "summary": "Example mod",
                        "classId": 6,
                        "allowModDistribution": true,
                        "isAvailable": true
                      }
                    }
                    """);
            });
        fixture.Http.Map(
            request => request.RequestUri is { } uri
                && uri.Host == "edge.forgecdn.net"
                && uri.AbsolutePath == "/files/111/example.jar",
            _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes),
            });
        var manifest = JsonSerializer.Serialize(new
        {
            manifestType = "minecraftModpack",
            manifestVersion = 1,
            name = "CF Import",
            version = "1.0.0",
            minecraft = new { version = "1.20.1", modLoaders = Array.Empty<object>() },
            files = new[] { new { projectID = 238222, fileID = 111, required = true } },
            overrides = "overrides",
        });
        var archive = Path.Combine(fixture.Paths.Data, "cf-import.zip");
        WriteZip(archive,
            ("manifest.json", manifest),
            ("overrides/config/cf.toml", "cf=true"),
            ("overrides/scripts/cf.js", "cf-script"));
        var game = fixture.Host.Games.Single();

        var created = await ((IGameTargetLifecycle)game).CreateTargetAsync(
            new GameTargetCreateRequest("CF Import", GameTargetKind.Instance)
            {
                ImportPath = archive,
                AllowDownload = true,
            });

        created.Id.Should().Be("cf-import");
        apiKeys.Should().NotBeEmpty().And.OnlyContain(key => key == "test-key");
        fixture.Http.Requests.Should().Contain(request =>
            request.RequestUri!.Host == "edge.forgecdn.net"
            && request.RequestUri.AbsolutePath == "/files/111/example.jar");
        var root = fixture.StorageRoot("cf-import");
        ReadBytes(root, "mods/example.jar").Should().Equal(bytes);
        Read(root, "config/cf.toml").Should().Be("cf=true");
        Read(root, "scripts/cf.js").Should().Be("cf-script");
        var descriptor = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
            new EntityRef(MinecraftInstance.ComponentId, "cf-import"));
        descriptor!.Pack.Should().NotBeNull();
        descriptor.Pack!.Format.Should().Be("curseforge");
        descriptor.Pack.Name.Should().Be("CF Import");
        descriptor.Pack.Version.Should().Be("1.0.0");
        descriptor.Pack.Digest.Should().Be(
            "sha256:" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(archive))));
        var state = await fixture.Host.ModuleStore.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, "cf-import"));
        state!.ActiveGeneration.Should().NotBeNullOrEmpty();
    }

    private static string MmcPack(string version) => $$"""
        {
          "formatVersion": 1,
          "components": [
            { "uid": "net.minecraft", "version": "{{version}}" }
          ]
        }
        """;

    private static string MrpackIndex(
        string versionId,
        string name,
        object[] files,
        Dictionary<string, string>? dependencies = null) =>
        JsonSerializer.Serialize(new
        {
            formatVersion = 1,
            game = "minecraft",
            versionId,
            name,
            files,
            dependencies = dependencies ?? new Dictionary<string, string>
            {
                ["minecraft"] = "1.20.1",
            },
        });

    private static void WriteMrpack(
        string path,
        string versionId,
        string name,
        object[]? files = null,
        (string Name, string Content)[]? overrides = null)
    {
        var entries = new List<(string Name, string Content)>
        {
            ("modrinth.index.json",
                MrpackIndex(versionId, name, files ?? [])),
        };
        foreach (var (overrideName, content) in overrides ?? [])
            entries.Add(("overrides/" + overrideName, content));
        WriteZip(path, entries.ToArray());
    }

    private static void WriteZip(string path, params (string Name, string Content)[] entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = archive.CreateEntry(name);
            using var stream = entry.Open();
            var bytes = Encoding.UTF8.GetBytes(content);
            stream.Write(bytes);
        }
    }

    private static void MapMojangMetadata(MinecraftModuleFixture fixture)
    {
        var versionJson = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = "1.20.1",
            type = "release",
            mainClass = "net.minecraft.client.main.Main",
            arguments = new { game = Array.Empty<object>(), jvm = Array.Empty<object>() },
            libraries = Array.Empty<object>(),
            javaVersion = new { component = "jdk", majorVersion = 17 },
            releaseTime = "2023-06-12T00:00:00Z",
            time = "2023-06-12T00:00:00Z",
        });
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            latest = new { release = "1.20.1", snapshot = "1.20.1" },
            versions = new[]
            {
                new
                {
                    id = "1.20.1",
                    type = "release",
                    url = "https://piston-meta.mojang.com/v1/versions/1.20.1.json",
                    sha1 = Convert.ToHexStringLower(SHA1.HashData(versionJson)),
                    time = "2023-06-12T00:00:00Z",
                    releaseTime = "2023-06-12T00:00:00Z",
                },
            },
        });
        fixture.Http.Map(
            request => request.RequestUri!.AbsolutePath == "/v1/index.json"
                && request.RequestUri.Host == "meta.prismlauncher.org",
            _ => Bytes("{\"packages\":[]}"u8.ToArray()));
        fixture.Http.Map(
            request => request.RequestUri!.AbsolutePath == "/mc/game/version_manifest_v2.json",
            _ => Bytes(manifest));
        fixture.Http.Map(
            request => request.RequestUri!.AbsolutePath == "/v1/versions/1.20.1.json",
            _ => Bytes(versionJson));
    }

    private static HttpResponseMessage Bytes(byte[] body) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(body),
    };

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private static void Write(string root, string relative, string content)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string Read(string root, string relative) =>
        File.ReadAllText(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));

    private static byte[] ReadBytes(string root, string relative) =>
        File.ReadAllBytes(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
}
