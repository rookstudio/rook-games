using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Packs;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>The private editor's pack provider exchange: local source availability from real
/// configuration, provider search, and create-a-new-instance from a catalogue project. These tests
/// run the real module host and canned HTTP routes so availability gating, effects, no-target
/// routing, rollback and raw instance ids are proven end to end.</summary>
public sealed class PackExchangeTests
{
    private const string SurfaceId = "minecraft.game";

    [Fact]
    public async Task PackSourcesReflectConfigurationDeclareEffectsAndRefusesATarget()
    {
        await using (var fixture = await MinecraftModuleFixture.StartAsync())
        {
            var provider = ProviderOf(fixture);
            provider.Exchanges[EditorWire.PackSources].Should().BeEmpty();
            provider.Exchanges[EditorWire.PackSearch].Should().Equal(SurfaceFormEffects.Network);
            provider.Exchanges[EditorWire.PackAdd]
                .Should().Equal(SurfaceFormEffects.Write, SurfaceFormEffects.Network);
            provider.Exchanges.Should().ContainKey(EditorWire.Catalog);

            var result = await provider.ExchangeAsync(
                new SurfaceExchangeRequest(SurfaceId, EditorWire.PackSources));
            var sources = EditorWire.Decode<PackSource[]>(result.Output);
            sources.Should().HaveCount(2);
            sources.Single(source => source.Id == "modrinth").UnavailableReason.Should().BeNull();
            sources.Single(source => source.Id == "curseforge").UnavailableReason
                .Should().Contain("RELIB_CURSEFORGE_API_KEY");
            fixture.Http.Requests.Should().BeEmpty();

            var targeted = () => provider.ExchangeAsync(new SurfaceExchangeRequest(
                SurfaceId, EditorWire.PackSources, ItemId: "minecraft.instance-settings:demo"));
            await targeted.Should().ThrowAsync<SurfaceEditException>();

            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            var canceled = () => provider.ExchangeAsync(
                new SurfaceExchangeRequest(SurfaceId, EditorWire.PackSources), cancel.Token);
            await canceled.Should().ThrowAsync<OperationCanceledException>();
        }

        await using (var keyed = await MinecraftModuleFixture.StartAsync(
            configuration: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["RELIB_CURSEFORGE_API_KEY"] = "test-key",
            }))
        {
            var provider = ProviderOf(keyed);
            var result = await provider.ExchangeAsync(
                new SurfaceExchangeRequest(SurfaceId, EditorWire.PackSources));
            var sources = EditorWire.Decode<PackSource[]>(result.Output);
            sources.Single(source => source.Id == "curseforge").UnavailableReason.Should().BeNull();
            keyed.Http.Requests.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task PackSearchMapsProviderHitsAndRefusesUnavailableOrInvalidQueries()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync(
            configuration: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["RELIB_CURSEFORGE_API_KEY"] = "test-key",
            });
        var provider = ProviderOf(fixture);

        fixture.Http.Map(
            request => request.RequestUri is { } uri
                && uri.Host == "api.modrinth.com"
                && uri.AbsolutePath == "/v2/search",
            _ => JsonRaw("""
                {
                  "hits": [
                    {
                      "project_id": "abc",
                      "slug": "better-mc",
                      "title": "Better MC",
                      "description": "A kitchen sink pack",
                      "author": "Luna",
                      "downloads": 42
                    }
                  ]
                }
                """));
        var modrinth = await provider.ExchangeAsync(new SurfaceExchangeRequest(
            SurfaceId,
            EditorWire.PackSearch,
            Input: EditorWire.Encode(new PackQuery("modrinth", "better", "1.20.1"))));
        var hit = EditorWire.Decode<PackHit[]>(modrinth.Output).Should().ContainSingle().Subject;
        hit.Should().Be(new PackHit("abc", "Better MC", "A kitchen sink pack", 42));
        var query = fixture.Http.Requests.Last().RequestUri!.Query;
        query.Should().Contain("query=better");
        Uri.UnescapeDataString(query).Should().Contain("versions:1.20.1");

        var popular = await provider.ExchangeAsync(new SurfaceExchangeRequest(
            SurfaceId,
            EditorWire.PackSearch,
            Input: EditorWire.Encode(new PackQuery("modrinth", "   ", null))));
        EditorWire.Decode<PackHit[]>(popular.Output).Should().ContainSingle(p => p.Id == "abc");
        fixture.Http.Requests.Last().RequestUri!.Query.Should().Contain("index=downloads");
        var before = fixture.Http.Requests.Count;
        var unknown = () => provider.ExchangeAsync(new SurfaceExchangeRequest(
            SurfaceId,
            EditorWire.PackSearch,
            Input: EditorWire.Encode(new PackQuery("other", "better", null))));
        await unknown.Should().ThrowAsync<SurfaceEditException>();
        var targeted = () => provider.ExchangeAsync(new SurfaceExchangeRequest(
            SurfaceId,
            EditorWire.PackSearch,
            ItemId: "minecraft.instance-settings:demo",
            Input: EditorWire.Encode(new PackQuery("modrinth", "better", null))));
        await targeted.Should().ThrowAsync<SurfaceEditException>();
        fixture.Http.Requests.Should().HaveCount(before);

        fixture.Http.Map(
            request => request.RequestUri is { } uri
                && uri.Host == "api.curseforge.com"
                && uri.AbsolutePath == "/v1/mods/search",
            request =>
            {
                request.Headers.TryGetValues("x-api-key", out var keys).Should().BeTrue();
                keys.Should().ContainSingle().Which.Should().Be("test-key");
                return JsonRaw("""
                    {
                      "data": [
                        {
                          "id": 123,
                          "name": "CF Pack",
                          "slug": "cf-pack",
                          "summary": "A CurseForge pack",
                          "downloadCount": 99,
                          "authors": [ { "name": "A" } ],
                          "latestFilesIndexes": [
                            { "gameVersion": "1.20.1", "modLoader": 0, "fileId": 9 }
                          ]
                        }
                      ]
                    }
                    """);
            });
        var curseForge = await provider.ExchangeAsync(new SurfaceExchangeRequest(
            SurfaceId,
            EditorWire.PackSearch,
            Input: EditorWire.Encode(new PackQuery("curseforge", "pack", "1.20.1"))));
        EditorWire.Decode<PackHit[]>(curseForge.Output).Should().ContainSingle()
            .Which.Should().Be(new PackHit("123", "CF Pack", "A CurseForge pack", 99));

        await using var keyless = await MinecraftModuleFixture.StartAsync();
        var keylessProvider = ProviderOf(keyless);
        var unavailable = () => keylessProvider.ExchangeAsync(new SurfaceExchangeRequest(
            SurfaceId,
            EditorWire.PackSearch,
            Input: EditorWire.Encode(new PackQuery("curseforge", "pack", null))));
        var failure = await unavailable.Should().ThrowAsync<SurfaceEditException>();
        failure.Which.Message.Should().Contain("RELIB_CURSEFORGE_API_KEY");
        keyless.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task PackAddCreatesTheFirstInstanceFromModrinthAndSelectsTheNewestVersionByDefault()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        MapMojangMetadata(fixture);
        var provider = ProviderOf(fixture);
        var archive = Mrpack("1.2.3", "Pack One", "1.20.1", [("scripts/hello.js", "hello")]);
        MapModrinthProject(fixture, "abc", archive);

        var result = await provider.ExchangeAsync(new SurfaceExchangeRequest(
            SurfaceId,
            EditorWire.PackAdd,
            Input: EditorWire.Encode(new PackCreate("modrinth", "abc", "Packed", null, null))));
        result.Output.Should().Be("packed");
        result.Revision.Should().BeNull();

        var stored = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
            new EntityRef(MinecraftInstance.ComponentId, "packed"));
        stored.Should().NotBeNull();
        stored!.Pack.Should().NotBeNull();
        stored.Pack!.Format.Should().Be("modrinth");
        stored.Pack.ProjectId.Should().Be("abc");
        stored.Pack.Version.Should().Be("v2");
        stored.Pack.Name.Should().Be("New Pack");
        File.ReadAllText(Path.Combine(fixture.StorageRoot("packed"), "scripts", "hello.js"))
            .Should().Be("hello");
        var status = await fixture.Host.Games.Single().InspectAsync();
        status.SelectedInstanceId.Should().Be("packed");
        status.Targets.Should().ContainSingle(target => target.Id == "packed");
        var surface = await provider.ReadAsync(CancellationToken.None);
        surface.Sections.Single().Items.Should()
            .ContainSingle(item => item.TargetId == "packed");

        var requests = fixture.Http.Requests.Count;
        var duplicate = await FluentActions.Awaiting(() => provider.ExchangeAsync(
                new SurfaceExchangeRequest(
                    SurfaceId,
                    EditorWire.PackAdd,
                    Input: EditorWire.Encode(new PackCreate("modrinth", "abc", "Packed", null, null)))))
            .Should().ThrowAsync<SurfaceEditException>();
        duplicate.Which.Message.Should().Contain("already exists");
        fixture.Http.Requests.Should().HaveCount(requests);

        var old = await provider.ExchangeAsync(new SurfaceExchangeRequest(
            SurfaceId,
            EditorWire.PackAdd,
            Input: EditorWire.Encode(new PackCreate("modrinth", "abc", "Old One", null, "v1"))));
        old.Output.Should().Be("old-one");
        var oldStored = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
            new EntityRef(MinecraftInstance.ComponentId, "old-one"));
        oldStored!.Pack!.Version.Should().Be("v1");
        oldStored.Pack.Name.Should().Be("Old Pack");
        (await fixture.Host.Games.Single().InspectAsync()).SelectedInstanceId
            .Should().Be("packed");
    }

    [Fact]
    public async Task PackAddCreatesAnInstanceFromCurseForgeWithTheKeyedCatalogueAndExactFile()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync(
            configuration: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["RELIB_CURSEFORGE_API_KEY"] = "test-key",
            });
        MapMojangMetadata(fixture);
        var provider = ProviderOf(fixture);
        var archive = CurseForgeZip("CF Pack", "1.20.1");
        var sha1 = Convert.ToHexStringLower(SHA1.HashData(archive));
        var keys = new List<string?>();
        var cdnKeys = new List<string?>();
        fixture.Http.Map(
            request => request.RequestUri is { } uri
                && uri.Host == "api.curseforge.com"
                && uri.AbsolutePath == "/v1/mods/777/files/7",
            request =>
            {
                keys.Add(request.Headers.TryGetValues("x-api-key", out var values)
                    ? values.Single()
                    : null);
                return JsonRaw($$"""
                    {
                      "data": {
                        "id": 7,
                        "modId": 777,
                        "displayName": "CF Pack 1.0",
                        "fileName": "pack.zip",
                        "fileDate": "2024-01-01T00:00:00Z",
                        "fileLength": {{archive.Length}},
                        "downloadUrl": "https://edge.forgecdn.net/files/7/7/pack.zip",
                        "gameVersions": ["1.20.1"],
                        "hashes": [ { "value": "{{sha1}}", "algo": 1 } ],
                        "releaseType": 1
                      }
                    }
                    """);
            });
        fixture.Http.Map(
            request => request.RequestUri is { } uri
                && uri.Host == "edge.forgecdn.net"
                && uri.AbsolutePath == "/files/7/7/pack.zip",
            request =>
            {
                cdnKeys.Add(request.Headers.TryGetValues("x-api-key", out var values)
                    ? values.Single()
                    : null);
                return Bytes(archive);
            });

        var result = await provider.ExchangeAsync(new SurfaceExchangeRequest(
            SurfaceId,
            EditorWire.PackAdd,
            Input: EditorWire.Encode(new PackCreate("curseforge", "777", "Curse", "1.20.1", "7"))));
        result.Output.Should().Be("curse");
        keys.Should().ContainSingle().Which.Should().Be("test-key");
        cdnKeys.Should().ContainSingle().Which.Should().BeNull();
        var stored = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
            new EntityRef(MinecraftInstance.ComponentId, "curse"));
        stored!.Pack!.Format.Should().Be("curseforge");
        stored.Pack.ProjectId.Should().Be("777");
        stored.Pack.Version.Should().Be("7");
        stored.Pack.Name.Should().Be("CF Pack 1.0");
        File.ReadAllText(Path.Combine(fixture.StorageRoot("curse"), "config", "cf.toml"))
            .Should().Be("cf=true");

        fixture.Http.Map(
            request => request.RequestUri is { } uri
                && uri.Host == "api.curseforge.com"
                && uri.AbsolutePath == "/v1/mods/777/files",
            _ => JsonRaw($$"""
                {
                  "data": [
                    {
                      "id": 8,
                      "modId": 777,
                      "displayName": "CF Pack Latest",
                      "fileName": "pack-latest.zip",
                      "fileDate": "2025-01-01T00:00:00Z",
                      "fileLength": {{archive.Length}},
                      "downloadUrl": "https://edge.forgecdn.net/files/8/8/pack-latest.zip",
                      "gameVersions": ["1.20.1"],
                      "hashes": [ { "value": "{{sha1}}", "algo": 1 } ],
                      "releaseType": 1
                    }
                  ]
                }
                """));
        fixture.Http.Map(
            request => request.RequestUri is { } uri
                && uri.Host == "edge.forgecdn.net"
                && uri.AbsolutePath == "/files/8/8/pack-latest.zip",
            _ => Bytes(archive));
        var latest = await provider.ExchangeAsync(new SurfaceExchangeRequest(
            SurfaceId,
            EditorWire.PackAdd,
            Input: EditorWire.Encode(new PackCreate(
                "curseforge", "777", "Curse Latest", null, null))));
        latest.Output.Should().Be("curse-latest");
        var latestStored = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
            new EntityRef(MinecraftInstance.ComponentId, "curse-latest"));
        latestStored!.Pack!.Version.Should().Be("8");
        latestStored.Pack.Name.Should().Be("CF Pack Latest");
    }

    [Fact]
    public async Task PackAddRefusesInvalidOrUnsafeRequestsBeforeAnyRequest()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync(
            configuration: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["RELIB_CURSEFORGE_API_KEY"] = "test-key",
            });
        var provider = ProviderOf(fixture);
        var invalid = new[]
        {
            new PackCreate("modrinth", "https://example.invalid/pack.mrpack", "Bad", null, null),
            new PackCreate("modrinth", "../escape", "Bad", null, null),
            new PackCreate("modrinth", "abc", " ", null, null),
            new PackCreate("modrinth", "abc", "Bad", "1.20.1", "../v1"),
            new PackCreate("curseforge", "https://example.invalid/777", "Bad", null, null),
            new PackCreate("curseforge", "777", "Bad", null, "../7"),
            new PackCreate("unknown", "abc", "Bad", null, null),
        };
        foreach (var create in invalid)
        {
            var request = new SurfaceExchangeRequest(
                SurfaceId, EditorWire.PackAdd, Input: EditorWire.Encode(create));
            var failure = await FluentActions.Awaiting(() => provider.ExchangeAsync(request))
                .Should().ThrowAsync<SurfaceEditException>();
            failure.Which.Message.Should().NotBeNullOrWhiteSpace();
        }
        fixture.Http.Requests.Should().BeEmpty();
        (await fixture.Host.Games.Single().InspectAsync()).Targets.Should().BeEmpty();

        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel();
            var canceled = () => provider.ExchangeAsync(
                new SurfaceExchangeRequest(
                    SurfaceId,
                    EditorWire.PackAdd,
                    Input: EditorWire.Encode(new PackCreate(
                        "modrinth", "abc", "Canceled", null, null))),
                cancel.Token);
            await canceled.Should().ThrowAsync<OperationCanceledException>();
        }
        fixture.Http.Requests.Should().BeEmpty();

        fixture.Http.Map(
            request => request.RequestUri is { } uri
                && uri.Host == "api.modrinth.com"
                && uri.AbsolutePath == "/v2/project/missing/version",
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("not found"),
            });
        var missing = () => provider.ExchangeAsync(new SurfaceExchangeRequest(
            SurfaceId,
            EditorWire.PackAdd,
            Input: EditorWire.Encode(new PackCreate("modrinth", "missing", "Missing", null, null))));
        await missing.Should().ThrowAsync<SurfaceEditException>();
        (await fixture.Host.Games.Single().InspectAsync()).Targets.Should().BeEmpty();
    }

    [Fact]
    public async Task PackAddRollsBackTheNewInstanceWhenThePackDoesNotMaterialize()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync(
            routeModuleReconciliationThroughTestHttp: true);
        MapMojangMetadata(fixture);
        var provider = ProviderOf(fixture);
        var archive = MrpackWithDownload("Broken Download", "1.20.1");
        MapModrinthProject(fixture, "broken", archive);

        var failure = await FluentActions.Awaiting(() => provider.ExchangeAsync(
                new SurfaceExchangeRequest(
                    SurfaceId,
                    EditorWire.PackAdd,
                    Input: EditorWire.Encode(new PackCreate(
                        "modrinth", "broken", "Broken Download", null, null)))))
            .Should().ThrowAsync<SurfaceEditException>();
        failure.Which.Message.Should().NotBeNullOrWhiteSpace();

        (await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
            new EntityRef(MinecraftInstance.ComponentId, "broken-download"))).Should().BeNull();
        (await fixture.Host.ModuleStore.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, "broken-download"))).Should().BeNull();
        Directory.Exists(fixture.StorageRoot("broken-download")).Should().BeFalse();
        var status = await fixture.Host.Games.Single().InspectAsync();
        status.Targets.Should().BeEmpty();
        status.SelectedInstanceId.Should().BeNull();
    }

    [Fact]
    public async Task CatalogWithNoInstanceListsVersionsForFirstInstanceCreation()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        MapMojangMetadata(fixture);
        var provider = ProviderOf(fixture);

        var result = await provider.ExchangeAsync(new SurfaceExchangeRequest(
            SurfaceId,
            EditorWire.Catalog,
            ItemId: null,
            Input: EditorWire.Encode(new EditorPins("1.20.1", "vanilla", "")),
            Options: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["versions"] = "true",
            }));
        var choices = EditorWire.Decode<EditorChoices>(result.Output);
        choices.Versions.Should().Contain("1.20.1");

        var read = () => provider.ExchangeAsync(new SurfaceExchangeRequest(
            SurfaceId, EditorWire.Read, ItemId: null));
        await read.Should().ThrowAsync<SurfaceEditException>();
    }

    private static MinecraftSurfaceProvider ProviderOf(MinecraftModuleFixture fixture) =>
        fixture.Host.Services.Find<IModuleSurfaceRegistry>()!.Snapshot()
            .Select(registration => registration.Provider)
            .OfType<MinecraftSurfaceProvider>()
            .Single();

    private static void MapModrinthProject(
        MinecraftModuleFixture fixture, string projectId, byte[] archive)
    {
        var sha512 = Convert.ToHexStringLower(SHA512.HashData(archive));
        var sha1 = Convert.ToHexStringLower(SHA1.HashData(archive));
        var entries = new object[]
        {
            new
            {
                id = "v1",
                project_id = projectId,
                name = "Old Pack",
                version_number = "1.0",
                game_versions = new[] { "1.20.1" },
                loaders = new[] { "fabric" },
                date_published = "2023-01-01T00:00:00Z",
                files = new[]
                {
                    new
                    {
                        url = $"https://cdn.modrinth.com/data/{projectId}/versions/v1/pack.mrpack",
                        filename = "pack.mrpack",
                        primary = true,
                        size = archive.Length,
                        hashes = new { sha512, sha1 },
                    },
                },
            },
            new
            {
                id = "v2",
                project_id = projectId,
                name = "New Pack",
                version_number = "2.0",
                game_versions = new[] { "1.20.1" },
                loaders = new[] { "fabric" },
                date_published = "2024-06-01T00:00:00Z",
                files = new[]
                {
                    new
                    {
                        url = $"https://cdn.modrinth.com/data/{projectId}/versions/v2/pack.mrpack",
                        filename = "pack.mrpack",
                        primary = true,
                        size = archive.Length,
                        hashes = new { sha512, sha1 },
                    },
                },
            },
        };
        fixture.Http.Map(
            request => request.RequestUri is { } uri
                && uri.Host == "api.modrinth.com"
                && uri.AbsolutePath == $"/v2/project/{projectId}/version",
            _ => Json(entries));
        fixture.Http.Map(
            request => request.RequestUri is { } uri
                && uri.Host == "cdn.modrinth.com"
                && uri.AbsolutePath.EndsWith(".mrpack", StringComparison.Ordinal),
            _ => Bytes(archive));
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

    private static byte[] Mrpack(
        string versionId,
        string name,
        string minecraft,
        (string Name, string Body)[] overrides)
    {
        var index = JsonSerializer.Serialize(new
        {
            formatVersion = 1,
            game = "minecraft",
            versionId,
            name,
            files = Array.Empty<object>(),
            dependencies = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["minecraft"] = minecraft,
            },
        });
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "modrinth.index.json", index);
            foreach (var (entry, body) in overrides)
                Write(zip, "overrides/" + entry, body);
        }
        return buffer.ToArray();
    }

    private static byte[] MrpackWithDownload(string name, string minecraft)
    {
        var index = JsonSerializer.Serialize(new
        {
            formatVersion = 1,
            game = "minecraft",
            versionId = "1.0.0",
            name,
            files = new[]
            {
                new
                {
                    path = "mods/example.jar",
                    hashes = new { sha512 = new string('a', 128) },
                    env = new { client = "required", server = "required" },
                    downloads = new[] { "https://cdn.modrinth.com/data/example/example.jar" },
                    fileSize = 4,
                },
            },
            dependencies = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["minecraft"] = minecraft,
            },
        });
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            Write(zip, "modrinth.index.json", index);
        return buffer.ToArray();
    }

    private static byte[] CurseForgeZip(string name, string minecraft)
    {
        var manifest = JsonSerializer.Serialize(new
        {
            manifestType = "minecraftModpack",
            manifestVersion = 1,
            name,
            version = "1.0.0",
            minecraft = new { version = minecraft, modLoaders = Array.Empty<object>() },
            files = Array.Empty<object>(),
            overrides = "overrides",
        });
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "manifest.json", manifest);
            Write(zip, "overrides/config/cf.toml", "cf=true");
        }
        return buffer.ToArray();
    }

    private static void Write(ZipArchive archive, string name, string body)
    {
        var entry = archive.CreateEntry(name);
        using var stream = entry.Open();
        stream.Write(Encoding.UTF8.GetBytes(body));
    }

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(value), Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage JsonRaw(string value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(value, Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Bytes(byte[] body) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(body),
    };
}
