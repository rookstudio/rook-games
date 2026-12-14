using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Re.GameKit;

namespace Re.Eco.Sunrise.Tests;

public sealed class SunriseInstallerTests
{
    private static readonly byte[] TestPrivateKeySeed = Convert.FromHexString(
        "9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60");

    private static readonly string TestPublicKey = Convert.ToBase64String(
        new Ed25519PrivateKeyParameters(TestPrivateKeySeed, 0)
            .GeneratePublicKey()
            .GetEncoded());

    [Fact]
    public async Task DiscoversOnlyGameBuildsFromThePublicFeed()
    {
        const string feed = """
            <?xml version="1.0" encoding="utf-8"?>
            <feed xmlns="http://www.w3.org/2005/Atom">
              <entry>
                <id>tag:github.com,2008:Repository/1/sdk-f8aa80e</id>
                <title>Mod SDK f8aa80e</title>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/v1.4.1</id>
                <title>Sunrise v1.4.1</title>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/launcher@1.4.1</id>
                <title>Sunrise Launcher 1.4.1</title>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/mod-tool</id>
                <title>Mod tool</title>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/nightly-source/2026-11-20-9425651</id>
                <title>Nightly source</title>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/nightly</id>
                <title>Nightly 2026-11-20</title>
                <updated>2026-11-20T18:00:00Z</updated>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/nightly-2026-11-20-9425651</id>
                <title>Nightly 2026-11-20 · 9425651</title>
                <updated>2026-11-20T19:00:00Z</updated>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/26.3-0.1.0</id>
                <title>Sunrise 26.3-0.1.0</title>
                <updated>2026-11-21T18:00:00Z</updated>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/dev-2026-11-24-f8aa80e</id>
                <title>Dev 2026-11-24</title>
                <updated>2026-11-24T18:00:00Z</updated>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/dev-2026-11-24-3d34bbe</id>
                <title>Dev 2026-11-24</title>
              </entry>
            </feed>
            """;
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-installer-{Guid.NewGuid():n}");
        try
        {
            using var http = new HttpClient(new FeedHandler(feed));
            var installer = new SunriseInstaller(new SunriseLayout(root), http, [TestPublicKey]);

            var releases = await installer.ReleasesAsync(CancellationToken.None);

            releases.Select(release => release.Tag).Should().Equal(
                "nightly",
                "nightly-2026-11-20-9425651",
                "26.3-0.1.0",
                "dev-2026-11-24-f8aa80e",
                "dev-2026-11-24-3d34bbe");
            releases.Select(release => release.Prerelease)
                .Should().Equal(true, true, false, true, true);
            releases[2].Published.Should().Be("2026-11-21");
            releases.Should().OnlyContain(release =>
                release.AssetUrl!.EndsWith("/" + SunriseInstaller.GameAsset(), StringComparison.Ordinal)
                && release.SumsUrl!.EndsWith("/SHA256SUMS", StringComparison.Ordinal));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task InstallsADevBuildAfterVerifyingItsV2SignatureAndArchiveDigest()
    {
        const string tag = "dev-2026-12-02-814d486";
        var archive = FakeArchive();
        var asset = SunriseInstaller.GameAsset();
        var baseUrl =
            $"https://github.com/sunrise-org/sunrise/releases/download/{Uri.EscapeDataString(tag)}";
        var sums = $"{Convert.ToHexStringLower(SHA256.HashData(archive))}  {asset}\n";
        using var http = new HttpClient(new RouteHandler()
            .MapText($"{baseUrl}/SHA256SUMS", sums)
            .MapText($"{baseUrl}/SHA256SUMS.v2.sig", Sign(tag, sums))
            .MapBytes($"{baseUrl}/{asset}", archive));
        var root = TempRoot();
        try
        {
            var layout = new SunriseLayout(root);
            var installer = new SunriseInstaller(layout, http, [TestPublicKey]);

            var result = await installer.InstallAsync(tag, null, CancellationToken.None);

            result.Tag.Should().Be(tag);
            result.Minecraft.Should().Be("26.3");
            var version = Path.Combine(layout.Versions, tag);
            File.Exists(Path.Combine(version, ".installed")).Should().BeTrue();
            File.ReadAllText(Path.Combine(layout.Versions, "selected")).Should().Be(tag);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task RefusesAChannelSignatureForADevBuildBeforeDownloadingTheArchive()
    {
        const string tag = "dev-2026-12-02-814d486";
        var asset = SunriseInstaller.GameAsset();
        var baseUrl =
            $"https://github.com/sunrise-org/sunrise/releases/download/{Uri.EscapeDataString(tag)}";
        var sums = $"{new string('0', 64)}  {asset}\n";
        var handler = new RouteHandler()
            .MapText($"{baseUrl}/SHA256SUMS", sums)
            .MapText($"{baseUrl}/SHA256SUMS.sig", Sign("dev", sums));
        using var http = new HttpClient(handler);
        var root = TempRoot();
        try
        {
            var layout = new SunriseLayout(root);
            var installer = new SunriseInstaller(layout, http, [TestPublicKey]);

            var action = () => installer.InstallAsync(tag, null, CancellationToken.None);

            await action.Should().ThrowAsync<SunriseGameException>()
                .WithMessage("*SHA256SUMS.v2.sig*");
            handler.Requests.Should().NotContain(uri => uri.EndsWith("/" + asset));
            Directory.Exists(Path.Combine(layout.Versions, tag)).Should().BeFalse();
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task ResolvesANightlyBuildsV2IdentityFromTheReleaseTitle()
    {
        const string tag = "nightly";
        const string build = "nightly-2026-11-20-9425651";
        var archive = FakeArchive();
        var asset = SunriseInstaller.GameAsset();
        var baseUrl =
            $"https://github.com/sunrise-org/sunrise/releases/download/{Uri.EscapeDataString(tag)}";
        var sums = $"{Convert.ToHexStringLower(SHA256.HashData(archive))}  {asset}\n";
        const string feed = $"""
            <feed xmlns="http://www.w3.org/2005/Atom">
              <entry>
                <id>tag:github.com,2008:Repository/1/nightly</id>
                <title>Nightly 2026-11-20 · 9425651</title>
                <updated>2026-11-20T18:00:00Z</updated>
              </entry>
            </feed>
            """;
        var handler = new RouteHandler()
            .MapText("https://github.com/sunrise-org/sunrise/releases.atom", feed)
            .MapText($"{baseUrl}/SHA256SUMS", sums)
            .MapText($"{baseUrl}/SHA256SUMS.v2.sig", Sign(build, sums))
            .MapBytes($"{baseUrl}/{asset}", archive);
        using var http = new HttpClient(handler);
        var root = TempRoot();
        try
        {
            var layout = new SunriseLayout(root);
            var installer = new SunriseInstaller(layout, http, [TestPublicKey]);

            var result = await installer.InstallAsync(tag, null, CancellationToken.None);

            result.Tag.Should().Be(tag);
            File.Exists(Path.Combine(layout.Versions, tag, ".installed")).Should().BeTrue();
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task RefusesTamperedChecksumsBeforeDownloadingTheArchive()
    {
        const string tag = "26.3-0.1.0";
        var archive = FakeArchive();
        var asset = SunriseInstaller.GameAsset();
        var baseUrl =
            $"https://github.com/sunrise-org/sunrise/releases/download/{Uri.EscapeDataString(tag)}";
        var original = $"{Convert.ToHexStringLower(SHA256.HashData(archive))}  {asset}\n";
        var tampered = $"{new string('0', 64)}  {asset}\n";
        var handler = new RouteHandler()
            .MapText($"{baseUrl}/SHA256SUMS", tampered)
            .MapText($"{baseUrl}/SHA256SUMS.sig", Sign(tag, original))
            .MapBytes($"{baseUrl}/{asset}", archive);
        using var http = new HttpClient(handler);
        var root = TempRoot();
        try
        {
            var layout = new SunriseLayout(root);
            var installer = new SunriseInstaller(layout, http, [TestPublicKey]);

            var action = () => installer.InstallAsync(tag, null, CancellationToken.None);

            await action.Should().ThrowAsync<SunriseGameException>()
                .WithMessage("*does not match*release key*");
            handler.Requests.Should().NotContain(uri => uri.EndsWith("/" + asset));
            Directory.Exists(Path.Combine(layout.Versions, tag)).Should().BeFalse();
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task RefusesAMissingChecksumSignatureBeforeDownloadingTheArchive()
    {
        const string tag = "26.3-0.1.0";
        var archive = FakeArchive();
        var asset = SunriseInstaller.GameAsset();
        var baseUrl =
            $"https://github.com/sunrise-org/sunrise/releases/download/{Uri.EscapeDataString(tag)}";
        var sums = $"{Convert.ToHexStringLower(SHA256.HashData(archive))}  {asset}\n";
        var handler = new RouteHandler()
            .MapText($"{baseUrl}/SHA256SUMS", sums)
            .MapBytes($"{baseUrl}/{asset}", archive);
        using var http = new HttpClient(handler);
        var root = TempRoot();
        try
        {
            var layout = new SunriseLayout(root);
            var installer = new SunriseInstaller(layout, http, [TestPublicKey]);

            var action = () => installer.InstallAsync(tag, null, CancellationToken.None);

            await action.Should().ThrowAsync<SunriseGameException>()
                .WithMessage("*SHA256SUMS.sig*");
            handler.Requests.Should().NotContain(uri => uri.EndsWith("/" + asset));
            Directory.Exists(Path.Combine(layout.Versions, tag)).Should().BeFalse();
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task RefusesAMalformedChecksumSignatureBeforeDownloadingTheArchive()
    {
        const string tag = "26.3-0.1.0";
        var archive = FakeArchive();
        var asset = SunriseInstaller.GameAsset();
        var baseUrl =
            $"https://github.com/sunrise-org/sunrise/releases/download/{Uri.EscapeDataString(tag)}";
        var sums = $"{Convert.ToHexStringLower(SHA256.HashData(archive))}  {asset}\n";
        var handler = new RouteHandler()
            .MapText($"{baseUrl}/SHA256SUMS", sums)
            .MapText($"{baseUrl}/SHA256SUMS.sig", "not-a-signature\n")
            .MapBytes($"{baseUrl}/{asset}", archive);
        using var http = new HttpClient(handler);
        var root = TempRoot();
        try
        {
            var layout = new SunriseLayout(root);
            var installer = new SunriseInstaller(layout, http, [TestPublicKey]);

            var action = () => installer.InstallAsync(tag, null, CancellationToken.None);

            await action.Should().ThrowAsync<SunriseGameException>()
                .WithMessage("*malformed*");
            handler.Requests.Should().NotContain(uri => uri.EndsWith("/" + asset));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task StillRejectsAnArchiveThatDoesNotMatchItsSignedChecksum()
    {
        const string tag = "26.3-0.1.0";
        var archive = FakeArchive();
        var asset = SunriseInstaller.GameAsset();
        var baseUrl =
            $"https://github.com/sunrise-org/sunrise/releases/download/{Uri.EscapeDataString(tag)}";
        var sums = $"{new string('0', 64)}  {asset}\n";
        var handler = new RouteHandler()
            .MapText($"{baseUrl}/SHA256SUMS", sums)
            .MapText($"{baseUrl}/SHA256SUMS.sig", Sign(tag, sums))
            .MapBytes($"{baseUrl}/{asset}", archive);
        using var http = new HttpClient(handler);
        var root = TempRoot();
        try
        {
            var layout = new SunriseLayout(root);
            var installer = new SunriseInstaller(layout, http, [TestPublicKey]);

            Func<Task> action = async () =>
                await installer.InstallAsync(tag, null, CancellationToken.None);

            var failure = await action.Should().ThrowAsync<ContentException>();
            failure.Which.Code.Should().Be("content.checksum-mismatch");
            handler.Requests.Should().Contain(uri => uri.EndsWith("/" + asset));
            Directory.Exists(Path.Combine(layout.Versions, tag)).Should().BeFalse();
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void VerifiesPublishedSunriseSignaturesWithThePinnedOfficialKey()
    {
        const string publishedSums =
            "9514a8751acdb34dcffd4447116b03fb527cd7071302e9dbd08bb78a2071a67f  sunrise-linux-x86_64.tar.gz\n"
            + "dffcada7e4b7d5f188cee542d10e416e7d2f92ef79b28aeed0626566f20bed3d  sunrise-windows-x64.zip\n"
            + "438c2a0a9854b2709828aa4f9b9265520c5ef6233a8777544ab7292dff896e6f  sdk.json\n"
            + "85c8029b3b7b2bb5696423744ba0f317123960ffe947ea58c25d3b6db03eb830  sunrise-macos-arm64.zip\n"
            + "1de613c0066a83efa5e2201226bde28270e478b808ea77680a4e165b2184e2e8  sunrise-server-linux-x86_64.tar.gz\n"
            + "c815caeab19acd1585a7214fc1fb97607a5735e851c8b9baf6056f1a2eacd308  sunrise-source.tar.gz\n"
            + "0addc74a90b051a943cdc80642d01421a1f21f8806330be969b6c1fd135fe859  sunrise-release.json\n";
        const string channelSignature =
            "6CaQM0egd5kD4Dut8P0HO2KEto385xBpdKdaD8BnlwlBP5obxM1MAyBvOWEo4VWWEioXD+w3CPnKjv/cYF0TDA==\n";
        const string buildSignature =
            "3vHPCZUQI3uElf0l/7pefkrPB/7naazpMLigfQeIzrfRdlbdBU6M9RITWzHoa9WoNtrTrDMr2E9Gde6I57zaDw==\n";
        var verifier = new SignedManifestVerifier(SunriseInstaller.OfficialReleaseKeys);
        var sums = Encoding.UTF8.GetBytes(publishedSums);

        verifier.Verify(sums, "horizon release", "dev", channelSignature).Should().BeTrue();
        verifier.Verify(
            sums, "horizon release", "dev-2026-12-02-814d486", buildSignature).Should().BeTrue();
        verifier.Verify(
            sums, "horizon release", "dev-2026-11-26-ba1f24e", buildSignature).Should().BeFalse();
        var tampered = (byte[])sums.Clone();
        tampered[0] ^= 1;
        verifier.Verify(tampered, "horizon release", "dev", channelSignature).Should().BeFalse();
    }

    private static string Sign(string identity, string sums)
    {
        var message = SignedManifestVerifier.Message(
            "horizon release", identity, Encoding.UTF8.GetBytes(sums));
        var signer = new Ed25519Signer();
        signer.Init(true, new Ed25519PrivateKeyParameters(TestPrivateKeySeed, 0));
        signer.BlockUpdate(message, 0, message.Length);
        return Convert.ToBase64String(signer.GenerateSignature()) + "\n";
    }

    private static string TempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-installer-{Guid.NewGuid():n}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Delete(string root)
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    private static byte[] FakeArchive()
    {
        var entries = new (string Name, byte[] Data)[]
        {
            ("sunrise/sunrise-client", Encoding.UTF8.GetBytes("#!/bin/sh\nexit 0\n")),
            ("sunrise/sunrise-client.exe", Encoding.UTF8.GetBytes("MZ")),
            ("sunrise/sunrise-prepare", Encoding.UTF8.GetBytes("#!/bin/sh\nexit 0\n")),
            ("sunrise/sunrise-prepare.exe", Encoding.UTF8.GetBytes("MZ")),
            (
                "sunrise/research-lock.json",
                Encoding.UTF8.GetBytes(
                    """{"minecraft":{"version":"26.3","java_major":25}}""")),
        };
        var asset = SunriseInstaller.GameAsset();
        return asset.EndsWith(".zip", StringComparison.Ordinal)
            ? Zip(entries)
            : TarGz(entries);
    }

    private static byte[] TarGz((string Name, byte[] Data)[] entries)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        using (var writer = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                var entry = new PaxTarEntry(TarEntryType.RegularFile, name)
                {
                    DataStream = new MemoryStream(data),
                };
                writer.WriteEntry(entry);
            }
        }
        return output.ToArray();
    }

    private static byte[] Zip((string Name, byte[] Data)[] entries)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var stream = entry.Open();
                stream.Write(data);
            }
        }
        return output.ToArray();
    }

    private sealed class FeedHandler(string feed) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(feed),
            });
    }

    private sealed class RouteHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> _routes =
            new(StringComparer.Ordinal);

        public List<string> Requests { get; } = [];

        public RouteHandler MapText(string url, string content) =>
            Map(url, () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content),
            });

        public RouteHandler MapBytes(string url, byte[] content) =>
            Map(url, () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(content),
            });

        private RouteHandler Map(string url, Func<HttpResponseMessage> response)
        {
            _routes[url] = response;
            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var url = request.RequestUri!.ToString();
            Requests.Add(url);
            if (_routes.TryGetValue(url, out var response))
                return Task.FromResult(response());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("no test route for " + url),
            });
        }
    }
}
