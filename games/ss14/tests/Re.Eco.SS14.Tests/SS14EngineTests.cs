using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Eco.SS14;

namespace Re.Eco.SS14.Tests;

public sealed class SS14EngineTests
{
    [Fact]
    public void VerifiesAnEd25519Signature()
    {
        var keys = TestKeyPair.Create();
        var data = Encoding.UTF8.GetBytes("engine archive");
        SS14Signatures.VerifyBytes(data, keys.Sign(data), keys.PublicPem).Should().BeTrue();
        SS14Signatures.VerifyBytes(data, keys.Sign([1, 2, 3]), keys.PublicPem).Should().BeFalse();
    }

    [Fact]
    public async Task ResolvesRedirectsAndInstallsAVerifiedEngine()
    {
        var root = TestRoot.New();
        try
        {
            var keys = TestKeyPair.Create();
            var archive = Encoding.UTF8.GetBytes("fake engine zip");
            var hash = Convert.ToHexString(SHA256.HashData(archive));
            var signature = keys.Sign(archive);
            var manifest = new Dictionary<string, object>
            {
                ["1.0.0"] = new
                {
                    insecure = false,
                    redirect = "2.0.0",
                    platforms = new Dictionary<string, object>(),
                },
                ["2.0.0"] = new
                {
                    insecure = false,
                    platforms = new Dictionary<string, object>
                    {
                        ["linux-x64"] = new
                        {
                            url = "https://test/engine.zip",
                            sha256 = hash,
                            sig = signature,
                        },
                    },
                },
            };
            var handler = new FakeHandler(request => Task.FromResult(
                request.RequestUri!.AbsolutePath == "/manifest.json"
                    ? FakeHandler.Bytes(JsonSerializer.SerializeToUtf8Bytes(manifest))
                    : request.RequestUri.AbsolutePath == "/engine.zip"
                        ? FakeHandler.Bytes(archive)
                        : new HttpResponseMessage(HttpStatusCode.NotFound)));
            var catalog = new SS14EngineCatalog(new HttpClient(handler), new SS14EngineOptions
            {
                Root = Path.Combine(root, "ss14"),
                PublicKey = keys.PublicPem,
                Rid = "linux-x64",
                ManifestUrl = "https://test/manifest.json",
                ModulesUrl = "https://test/modules.json",
            });
            var resolved = await catalog.ResolveAsync("1.0.0");
            resolved.Version.Should().Be("2.0.0");
            resolved.Rid.Should().Be("linux-x64");

            var install = await catalog.EnsureEngineAsync("1.0.0", allowDownload: true);
            install.Version.Should().Be("2.0.0");
            install.Present.Should().BeTrue();
            File.Exists(install.Path).Should().BeTrue();
            catalog.ListInstalled().Should().ContainSingle();
            (await catalog.VerifyEngineAsync(install)).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ResolvesAndInstallsAnEngineModuleForTheEngineVersion()
    {
        var root = TestRoot.New();
        try
        {
            var keys = TestKeyPair.Create();
            byte[] archive;
            using (var buffer = new MemoryStream())
            {
                using (var zip = new System.IO.Compression.ZipArchive(
                    buffer, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
                {
                    using var writer = new StreamWriter(
                        zip.CreateEntry("Robust.Client.WebView.dll").Open());
                    writer.Write("module");
                }
                archive = buffer.ToArray();
            }
            var hash = Convert.ToHexString(SHA256.HashData(archive));
            var signature = keys.Sign(archive);
            var engineManifest = new Dictionary<string, object>
            {
                ["298.0.0"] = new
                {
                    insecure = false,
                    platforms = new Dictionary<string, object>
                    {
                        ["linux-x64"] = new
                        {
                            url = "https://test/engine.zip",
                            sha256 = hash,
                            sig = signature,
                        },
                    },
                },
            };
            var moduleManifest = new
            {
                modules = new Dictionary<string, object>
                {
                    ["Robust.Client.WebView"] = new
                    {
                        versions = new Dictionary<string, object>
                        {
                            ["1.0.0"] = new
                            {
                                platforms = new Dictionary<string, object>
                                {
                                    ["linux-x64"] = new
                                    {
                                        url = "https://test/module.zip",
                                        sha256 = hash,
                                        sig = signature,
                                    },
                                },
                            },
                        },
                    },
                },
            };
            var handler = new FakeHandler(request => Task.FromResult(
                request.RequestUri!.AbsolutePath switch
                {
                    "/manifest.json" => FakeHandler.Bytes(JsonSerializer.SerializeToUtf8Bytes(engineManifest)),
                    "/modules.json" => FakeHandler.Bytes(JsonSerializer.SerializeToUtf8Bytes(moduleManifest)),
                    "/module.zip" => FakeHandler.Bytes(archive),
                    _ => new HttpResponseMessage(HttpStatusCode.NotFound),
                }));
            var catalog = new SS14EngineCatalog(new HttpClient(handler), new SS14EngineOptions
            {
                Root = Path.Combine(root, "ss14"),
                PublicKey = keys.PublicPem,
                Rid = "linux-x64",
                ManifestUrl = "https://test/manifest.json",
                ModulesUrl = "https://test/modules.json",
            });
            var module = await catalog.ResolveModuleAsync("Robust.Client.WebView", "298.0.0");
            module.Version.Should().Be("1.0.0");
            // An older installed module is not a substitute for the version the live manifest
            // recommends; with download consent the manifest must win.
            var stale = catalog.ModuleDirectory("Robust.Client.WebView", "0.9.0");
            Directory.CreateDirectory(stale);
            File.WriteAllText(Path.Combine(stale, ".installed.json"), "{}");
            var installed = await catalog.EnsureModulesAsync(
                "298.0.0", ["Robust.Client.WebView"], allowDownload: true);
            installed.Should().ContainSingle();
            installed[0].Name.Should().Be("Robust.Client.WebView");
            installed[0].Version.Should().Be("1.0.0");
            Directory.Exists(catalog.ModuleDirectory("Robust.Client.WebView", "1.0.0"))
                .Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesAnInsecureOrUnsignedEngine()
    {
        var root = TestRoot.New();
        try
        {
            var manifest = new Dictionary<string, object>
            {
                ["1.0.0"] = new
                {
                    insecure = true,
                    platforms = new Dictionary<string, object>
                    {
                        ["linux-x64"] = new { url = "https://test/e.zip", sha256 = new string('A', 64) },
                    },
                },
            };
            var handler = new FakeHandler(_ => Task.FromResult(FakeHandler.Bytes(
                JsonSerializer.SerializeToUtf8Bytes(manifest))));
            var catalog = new SS14EngineCatalog(new HttpClient(handler), new SS14EngineOptions
            {
                Root = Path.Combine(root, "ss14"),
                Rid = "linux-x64",
                ManifestUrl = "https://test/manifest.json",
                ModulesUrl = "https://test/modules.json",
            });
            var action = () => catalog.ResolveAsync("1.0.0");
            await action.Should().ThrowAsync<SS14Exception>()
                .Where(exception => exception.Code == "ss14.engine-insecure");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

public sealed class SS14ConfiguredSourceTests
{
    [Fact]
    public async Task ConfiguredForkNeverFallsBackToTheOfficialCdn()
    {
        var root = TestRoot.New();
        try
        {
            var handler = new FakeHandler(request => Task.FromResult(
                request.RequestUri!.Host == "fork.test"
                    ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : FakeHandler.Json(new Dictionary<string, object>
                    {
                        ["9.9.9"] = new
                        {
                            insecure = false,
                            platforms = new Dictionary<string, object>
                            {
                                ["linux-x64"] = new { url = "https://fork.test/engine.zip" },
                            },
                        },
                    })));
            var catalog = new SS14EngineCatalog(new HttpClient(handler), new SS14EngineOptions
            {
                Root = Path.Combine(root, "ss14"),
                Rid = "linux-x64",
                ManifestUrl = "https://fork.test/manifest.json",
                ManifestFallbackUrl = null,
                ModulesUrl = "https://fork.test/modules.json",
                ModulesFallbackUrl = null,
            });

            var action = () => catalog.BuildsAsync();
            await action.Should().ThrowAsync<SS14Exception>()
                .Where(exception => exception.Code == "ss14.manifest-unreachable"
                    && exception.Message.Contains("fork.test", StringComparison.Ordinal));
            handler.Requests.Should().ContainSingle();
            handler.Requests.Should().OnlyContain(request =>
                request.RequestUri!.Host == "fork.test");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AConfiguredForkNeverReadsACachedOfficialManifest()
    {
        var root = TestRoot.New();
        try
        {
            var data = Path.Combine(root, "ss14");
            var cache = Path.Combine(data, "cache");
            Directory.CreateDirectory(cache);
            var official = new Dictionary<string, SS14EngineVersion>
            {
                ["1.0.0"] = new()
                {
                    Platforms = new Dictionary<string, SS14BuildPlatform>
                    {
                        ["linux-x64"] = new() { Url = "https://official.test/engine.zip" },
                    },
                },
            };
            await Re.GameKit.AtomicFile.WriteJsonAsync(
                Path.Combine(cache, "manifest.json"),
                new SS14CachedDocument<Dictionary<string, SS14EngineVersion>>(
                    official,
                    DateTimeOffset.UtcNow,
                    SS14EngineOptions.OfficialManifestUrl));
            var handler = new FakeHandler(_ => Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.NotFound)));
            var catalog = new SS14EngineCatalog(new HttpClient(handler), new SS14EngineOptions
            {
                Root = data,
                Rid = "linux-x64",
                ManifestUrl = "https://fork.test/manifest.json",
                ManifestFallbackUrl = null,
                ModulesUrl = "https://fork.test/modules.json",
                ModulesFallbackUrl = null,
            });

            var action = () => catalog.BuildsAsync();
            await action.Should().ThrowAsync<SS14Exception>()
                .Where(exception => exception.Code == "ss14.manifest-unreachable");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AConfiguredForkReusesItsOwnStaleCache()
    {
        var root = TestRoot.New();
        try
        {
            var data = Path.Combine(root, "ss14");
            var cache = Path.Combine(data, "cache");
            Directory.CreateDirectory(cache);
            var fork = new Dictionary<string, SS14EngineVersion> { ["2.0.0"] = new() };
            await Re.GameKit.AtomicFile.WriteJsonAsync(
                Path.Combine(cache, "manifest.json"),
                new SS14CachedDocument<Dictionary<string, SS14EngineVersion>>(
                    fork,
                    DateTimeOffset.UtcNow,
                    "https://fork.test/manifest.json"));
            var handler = new FakeHandler(_ => Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.NotFound)));
            var catalog = new SS14EngineCatalog(new HttpClient(handler), new SS14EngineOptions
            {
                Root = data,
                Rid = "linux-x64",
                ManifestUrl = "https://fork.test/manifest.json",
                ManifestFallbackUrl = null,
                ModulesUrl = "https://fork.test/modules.json",
                ModulesFallbackUrl = null,
            });

            var builds = await catalog.BuildsAsync(refresh: true);
            builds.Keys.Should().Equal("2.0.0");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
