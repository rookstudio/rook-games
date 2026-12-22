using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;
using Re.Accounts;
using Re.Eco.SS14;

namespace Re.Eco.SS14.Tests;

internal sealed class TestSS14AccountProvider : IAccountProvider
{
    public string Id => SS14Accounts.ProviderId;

    public string DisplayName => "Space Station 14";

    public IReadOnlyCollection<string> Capabilities => [SS14Accounts.Capability];

    public Task<AccountLoginResult> LoginAsync(
        AccountLoginRequest request,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<AccountLoginResult> RefreshAsync(
        Account account,
        AccountCredential current,
        CancellationToken ct = default) => throw new NotSupportedException();

    public static AccountLoginResult Result(
        string username,
        string userId,
        string token = "token") => new(
        new AccountDraft(
            userId,
            username,
            userId,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ss14:user-id"] = userId,
                ["ss14:name"] = username,
            },
            DateTimeOffset.UtcNow.AddDays(10)),
        new AccountCredential { AccessToken = token });
}

internal static class TestRoot
{
    public static string New()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-ss14-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        return root;
    }
}

internal sealed class FakeHandler(
    Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return await handler(request).ConfigureAwait(false);
    }

    public static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                Encoding.UTF8,
                "application/json"),
        };

    public static HttpResponseMessage Bytes(byte[] value) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(value),
    };
}

internal sealed class TestKeyPair
{
    public required string PublicPem { get; init; }
    public required Ed25519PrivateKeyParameters Private { get; init; }

    public static TestKeyPair Create()
    {
        var random = new SecureRandom();
        var privateKey = new Ed25519PrivateKeyParameters(random);
        var publicKey = privateKey.GeneratePublicKey();
        var info = SubjectPublicKeyInfoFactory.CreateSubjectPublicKeyInfo(publicKey);
        var pem = "-----BEGIN PUBLIC KEY-----\n"
            + Convert.ToBase64String(info.GetDerEncoded())
            + "\n-----END PUBLIC KEY-----\n";
        return new TestKeyPair { PublicPem = pem, Private = privateKey };
    }

    public string Sign(byte[] data)
    {
        var signer = new Ed25519Signer();
        signer.Init(true, Private);
        signer.BlockUpdate(data, 0, data.Length);
        return Convert.ToHexString(signer.GenerateSignature());
    }
}

/// <summary>A tiny upstream content server for manifest and blob-protocol tests.</summary>
internal sealed class TestContentServer
{
    private readonly Dictionary<string, byte[]> _blobs;
    private readonly byte[] _manifest;
    private readonly Func<IReadOnlyList<int>, Stream>? _download;
    private readonly Func<string, byte[]>? _servedData;

    public TestContentServer(
        IReadOnlyList<(string Path, byte[] Data)> files,
        Func<IReadOnlyList<int>, Stream>? download = null,
        Func<string, byte[]>? servedData = null)
    {
        Files = files;
        _download = download;
        _servedData = servedData;
        _blobs = files.ToDictionary(file => file.Path, file => file.Data);
        var entries = files
            .Select(file => new SS14ContentEntry(file.Path, SS14ContentManifests.Blake2b256(file.Data)))
            .ToArray();
        Manifest = SS14ContentManifests.Generate(entries);
        _manifest = Encoding.UTF8.GetBytes(
            SS14ContentManifests.Header + "\n"
            + string.Concat(Manifest.Entries.Select(entry =>
                entry.Hex + " " + entry.Path + "\n")));
    }

    public IReadOnlyList<(string Path, byte[] Data)> Files { get; }
    public SS14ContentManifest Manifest { get; }

    public SS14ServerBuild Build(string engineVersion = "298.0.0") => new()
    {
        EngineVersion = engineVersion,
        Version = "test-version",
        ForkId = "test-fork",
        ManifestUrl = "https://test/manifest",
        ManifestDownloadUrl = "https://test/download",
        ManifestHash = Manifest.HashHex,
    };

    public HttpClient Client() => new(new FakeHandler(HandleAsync))
    {
        BaseAddress = new Uri("https://test/"),
    };

    private async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/manifest")
            return FakeHandler.Bytes(_manifest);
        if (path == "/download" && request.Method == HttpMethod.Options)
        {
            var response = new HttpResponseMessage(HttpStatusCode.NoContent);
            response.Headers.TryAddWithoutValidation("X-Robust-Download-Min-Protocol", "1");
            response.Headers.TryAddWithoutValidation("X-Robust-Download-Max-Protocol", "1");
            return response;
        }
        if (path == "/download" && request.Method == HttpMethod.Post)
        {
            var body = await request.Content!.ReadAsByteArrayAsync();
            var indexes = new List<int>();
            for (var offset = 0; offset + 4 <= body.Length; offset += 4)
                indexes.Add(BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(offset, 4)));
            if (_download is not null)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(_download(indexes))
                    {
                        Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") },
                    },
                };
            }
            var stream = new MemoryStream();
            stream.Write(new byte[4]);
            foreach (var index in indexes)
            {
                var entryPath = Manifest.Entries[index].Path;
                var data = _servedData is null ? _blobs[entryPath] : _servedData(entryPath);
                var header = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(header, data.Length);
                stream.Write(header);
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
