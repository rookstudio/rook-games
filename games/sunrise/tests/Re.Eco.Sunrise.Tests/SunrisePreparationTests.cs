using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;

namespace Re.Eco.Sunrise.Tests;

public sealed class SunrisePreparationTests
{
    [Fact]
    public async Task InstallsTheAdoptiumArchiveUsingItsSha256Checksum()
    {
        var archive = JavaArchive();
        var checksum = Convert.ToHexStringLower(SHA256.HashData(archive));
        var api = $$"""
            [
              {
                "binary": {
                  "package": {
                    "link": "https://example.test/jdk.tar.gz",
                    "checksum": "{{checksum}}"
                  }
                }
              }
            ]
            """;
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-java-{Guid.NewGuid():n}");
        try
        {
            using var http = new HttpClient(new AdoptiumHandler(api, archive));
            var preparation = new SunrisePreparation(
                new SunriseLayout(root), http, new TestPlatformEnvironment(), new TestJavaProbe());
            var progress = new List<SunrisePrepareProgress>();

            var home = await preparation.DownloadJavaAsync(
                25, new InlineProgress<SunrisePrepareProgress>(progress.Add), CancellationToken.None);

            home.Should().Be(Path.Combine(root, "runtime", "java-25"));
            File.Exists(Path.Combine(home, "bin", "java")).Should().BeTrue(
                "a SHA-256 checksum must accept Adoptium's archive, not reject it as SHA-1");
            progress.Should().Contain(item => item.Message.Contains("Java 25 ready"));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static byte[] JavaArchive()
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true))
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "jdk-25/bin/java")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("#!/bin/sh\n")),
            });
        }
        return buffer.ToArray();
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class AdoptiumHandler(string api, byte[] archive) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var isApi = request.RequestUri?.Host == "api.adoptium.net";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = isApi
                    ? new StringContent(api, Encoding.UTF8, "application/json")
                    : new ByteArrayContent(archive),
            });
        }
    }
}
