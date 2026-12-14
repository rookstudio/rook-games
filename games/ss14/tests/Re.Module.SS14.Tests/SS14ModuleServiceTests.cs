using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;
using Re.Application.Operations;
using Re.Eco.SS14;
using Re.Module.Testing;
using Re.Testing;

namespace Re.Module.SS14.Tests;

/// <summary>Direct tests for the module's daemon handler and the ecosystem seams the command
/// surface delegates to.</summary>
public sealed class SS14ModuleServiceTests
{
    [Fact]
    public async Task DaemonInstallRefusesWithoutSourceConsentBeforeResolving()
    {
        await using var fixture = await Ecosystem.CreateAsync();

        var resolution = await SS14Daemon.InstallAsync(
            fixture.Game,
            new DaemonRequest(
                DaemonProtocol.Submit,
                Kind: "ss14.install",
                Target: "ss14://play.example:1212"),
            CancellationToken.None);

        resolution.Spec.Should().BeNull();
        resolution.Error.Should().Contain("allow-sources");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task DaemonInstallRefusesMissingAndMalformedTargets()
    {
        await using var fixture = await Ecosystem.CreateAsync();

        var missing = await SS14Daemon.InstallAsync(
            fixture.Game,
            new DaemonRequest(DaemonProtocol.Submit, Kind: "ss14.install"),
            CancellationToken.None);
        missing.Spec.Should().BeNull();
        missing.Error.Should().Contain("server address");

        var malformed = await SS14Daemon.InstallAsync(
            fixture.Game,
            new DaemonRequest(
                DaemonProtocol.Submit,
                Kind: "ss14.install",
                Target: "https://not-an-ss14-address",
                AllowSources: "all"),
            CancellationToken.None);
        malformed.Spec.Should().BeNull();
        malformed.Error.Should().Contain("not an ss14");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public void ModuleDirectoriesRefuseTraversalNames()
    {
        var root = NewRoot();
        try
        {
            var catalog = new SS14EngineCatalog(
                new HttpClient(new TestHttpHandler()),
                new SS14EngineOptions
                {
                    Root = root,
                    Rid = "linux-x64",
                    ManifestUrl = "https://build.test/manifest.json",
                    ManifestFallbackUrl = null,
                    ModulesUrl = "https://build.test/modules.json",
                    ModulesFallbackUrl = null,
                });

            Action escaped = () => catalog.ModuleDirectory("..", "1.0.0");
            escaped.Should().Throw<SS14Exception>()
                .Where(exception => exception.Code == "ss14.path-invalid");
            catalog.ModuleDirectory("Safe.Module", "1.0.0")
                .Should().StartWith(Path.Combine(root, "modules"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task EnvironmentReportsWhatThisRunActuallyFetched()
    {
        var keys = KeyPair.Create();
        await using var fixture = await Ecosystem.CreateAsync(keys.PublicPem);
        var content = new ContentServer([("Resources/one.txt", "one"u8.ToArray())]);
        var engineArchive = "cached engine"u8.ToArray();
        var engineHash = Convert.ToHexString(SHA256.HashData(engineArchive));
        var engineSignature = keys.Sign(engineArchive);
        fixture.Http.Map(
            request => request.RequestUri!.Host == "build.test",
            request => request.RequestUri!.AbsolutePath switch
            {
                "/manifest.json" => Json(new Dictionary<string, object>
                {
                    ["298.0.0"] = new
                    {
                        insecure = false,
                        platforms = new Dictionary<string, object>
                        {
                            ["linux-x64"] = new
                            {
                                url = "https://build.test/engine.zip",
                                sha256 = engineHash,
                                sig = engineSignature,
                            },
                        },
                    },
                }),
                "/engine.zip" => Bytes(engineArchive),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            });
        fixture.Http.Map(
            request => request.RequestUri!.Host == "content.test",
            content.Handle);

        await fixture.Game.Engines.EnsureEngineAsync("298.0.0", allowDownload: true);

        var info = new SS14ServerInfo
        {
            Address = "ss14://play.example:1212",
            Build = content.Build("298.0.0"),
        };
        var environment = await fixture.Game.EnsureServerEnvironmentAsync(
            info, allowDownload: true);

        environment.EngineVersion.Should().Be("298.0.0");
        environment.EngineDownloaded.Should().BeFalse(
            "the engine was already cached before this environment");
        environment.ContentDownloaded.Should().BeTrue();
    }

    private static string NewRoot()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-ss14-ecosystem-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(value), Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Bytes(byte[] value) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(value),
    };

    private sealed class Ecosystem : IAsyncDisposable
    {
        private readonly string _root;

        private Ecosystem(string root, TestHttpHandler http, SS14Game game)
        {
            _root = root;
            Http = http;
            Game = game;
        }

        public TestHttpHandler Http { get; }
        public SS14Game Game { get; }

        public static Task<Ecosystem> CreateAsync(string? publicKey = null)
        {
            var root = NewRoot();
            var data = Path.Combine(root, "ss14");
            Directory.CreateDirectory(data);
            var http = new TestHttpHandler();
            var client = () => http.CreateClient();
            var hubs = new SS14HubClient(client(), new SS14HubOptions
            {
                CacheDirectory = Path.Combine(data, "cache"),
                DisableOfficialHub = true,
            });
            var resolver = new SS14ServerResolver(client(), hubs);
            var engines = new SS14EngineCatalog(client(), new SS14EngineOptions
            {
                Root = data,
                Rid = "linux-x64",
                PublicKey = publicKey ?? SS14Signatures.OfficialPublicKeyPem,
                ManifestUrl = "https://build.test/manifest.json",
                ManifestFallbackUrl = null,
                ModulesUrl = "https://build.test/modules.json",
                ModulesFallbackUrl = null,
            });
            var content = new SS14ContentStore(client(), new SS14ContentOptions
            {
                Root = data,
                RunningProbe = (_, _) => false,
            });
            var auth = new SS14AuthClient(client(), new SS14AuthOptions
            {
                Url = "https://auth.test/",
                FallbackUrl = null,
            });
            var host = new SS14ClientHost(new SS14ClientOptions { Root = data });
            var game = new SS14Game(
                data,
                new SS14State(new InMemoryStore(), data),
                hubs,
                resolver,
                engines,
                content,
                accounts: null,
                auth,
                host);
            return Task.FromResult(new Ecosystem(root, http, game));
        }

        public ValueTask DisposeAsync()
        {
            try
            {
                if (Directory.Exists(_root))
                    Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ContentServer(IReadOnlyList<(string Path, byte[] Data)> files)
    {
        private readonly Dictionary<string, byte[]> _blobs =
            files.ToDictionary(file => file.Path, file => file.Data);

        public SS14ContentManifest Manifest { get; } = SS14ContentManifests.Generate(
            files.Select(file => new SS14ContentEntry(
                file.Path, SS14ContentManifests.Blake2b256(file.Data))).ToArray());

        private byte[] ManifestBytes => Encoding.UTF8.GetBytes(
            SS14ContentManifests.Header + "\n"
            + string.Concat(Manifest.Entries.Select(entry => entry.Hex + " " + entry.Path + "\n")));

        public SS14ServerBuild Build(string engineVersion) => new()
        {
            EngineVersion = engineVersion,
            Version = "content-1",
            ForkId = "test-fork",
            ManifestUrl = "https://content.test/manifest",
            ManifestDownloadUrl = "https://content.test/download",
            ManifestHash = Manifest.HashHex,
        };

        public HttpResponseMessage Handle(HttpRequestMessage request)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/manifest")
                return Bytes(ManifestBytes);
            if (path == "/download" && request.Method == HttpMethod.Options)
            {
                var response = new HttpResponseMessage(HttpStatusCode.NoContent);
                response.Headers.TryAddWithoutValidation("X-Robust-Download-Min-Protocol", "1");
                response.Headers.TryAddWithoutValidation("X-Robust-Download-Max-Protocol", "1");
                return response;
            }
            if (path == "/download" && request.Method == HttpMethod.Post)
            {
                using var body = request.Content!.ReadAsStream();
                var indexes = new List<int>();
                var buffer = new byte[4];
                while (body.Read(buffer, 0, 4) == 4)
                    indexes.Add(BinaryPrimitives.ReadInt32LittleEndian(buffer));
                var stream = new MemoryStream();
                stream.Write(new byte[4]);
                foreach (var index in indexes)
                {
                    var data = _blobs[Manifest.Entries[index].Path];
                    var length = new byte[4];
                    BinaryPrimitives.WriteInt32LittleEndian(length, data.Length);
                    stream.Write(length);
                    stream.Write(data);
                }
                stream.Position = 0;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(stream)
                    {
                        Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") },
                    },
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private sealed class KeyPair
    {
        public required string PublicPem { get; init; }
        public required Ed25519PrivateKeyParameters Private { get; init; }

        public static KeyPair Create()
        {
            var privateKey = new Ed25519PrivateKeyParameters(new SecureRandom());
            var publicKey = privateKey.GeneratePublicKey();
            var info = SubjectPublicKeyInfoFactory.CreateSubjectPublicKeyInfo(publicKey);
            var pem = "-----BEGIN PUBLIC KEY-----\n"
                + Convert.ToBase64String(info.GetDerEncoded())
                + "\n-----END PUBLIC KEY-----\n";
            return new KeyPair { PublicPem = pem, Private = privateKey };
        }

        public string Sign(byte[] data)
        {
            var signer = new Ed25519Signer();
            signer.Init(true, Private);
            signer.BlockUpdate(data, 0, data.Length);
            return Convert.ToHexString(signer.GenerateSignature());
        }
    }
}
