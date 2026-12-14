using System.Formats.Tar;
using System.IO.Compression;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Re.Platform;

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
                "version": {"semver": "25.0.2"},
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
            var probe = new TestJavaProbe
            {
                OnInspect = (executable, minimum) => new JavaRuntimeInfo(
                    executable, true, 25 >= minimum, 25, "Java 25"),
            };
            var preparation = new SunrisePreparation(
                new SunriseLayout(root), http,
                new TestPlatformEnvironment(isLinux: false), probe);
            var progress = new List<SunrisePrepareProgress>();

            var home = await preparation.EnsureJavaAsync(
                25, null, new InlineProgress<SunrisePrepareProgress>(progress.Add),
                CancellationToken.None);

            home.Should().Be(Path.Combine(root, "runtime", "25.0.2"));
            File.Exists(Path.Combine(home, "bin", "java")).Should().BeTrue(
                "a SHA-256 checksum must accept Adoptium's archive, not reject it as SHA-1");
            progress.Should().Contain(item => item.Message.Contains("Downloading Java 25"));
            progress.Should().Contain(item => item.Message == "Downloading Java runtime");
            progress.Should().Contain(item => item.Message.Contains("Java 25 ready"));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CancellingPreparationKillsThePrepareProcess()
    {
        if (!OperatingSystem.IsLinux())
            return; // The fake prepare tool is a POSIX shell script.

        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-cancel-{Guid.NewGuid():n}");
        var versionDir = Path.Combine(root, "versions", "v-test");
        var pidPath = Path.Combine(versionDir, "prepare.pid");
        Directory.CreateDirectory(versionDir);
        var minecraft = "26.3";
        var client = Encoding.UTF8.GetBytes("client-jar");
        var server = Encoding.UTF8.GetBytes("server-jar");
        var index = Encoding.UTF8.GetBytes("{\"objects\":{}}");
        var versionJson = $$"""
            {
              "downloads": {
                "client": {"url": "https://mojang.test/client.jar", "sha1": "{{SunriseModuleFixtureSha1(client)}}"},
                "server": {"url": "https://mojang.test/server.jar", "sha1": "{{SunriseModuleFixtureSha1(server)}}"}
              },
              "libraries": [],
              "assetIndex": {"id": "26", "url": "https://mojang.test/index.json", "sha1": "{{SunriseModuleFixtureSha1(index)}}"}
            }
            """;
        var manifest = SunriseModuleFixtureSha1(Encoding.UTF8.GetBytes(versionJson));
        File.WriteAllText(Path.Combine(versionDir, ".installed"), string.Empty);
        File.WriteAllText(
            Path.Combine(versionDir, "research-lock.json"),
            $"{{\"minecraft\":{{\"version\":\"{minecraft}\",\"java_major\":25,"
            + $"\"accepted_manifest_sha1\":[\"{manifest}\"]}}}}");
        var script = Path.Combine(versionDir, "sunrise-prepare");
        File.WriteAllText(script, $"#!/bin/sh\necho $$ > '{pidPath}'\nsleep 60\n");
        File.SetUnixFileMode(
            script,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var javaHome = Path.Combine(root, "java-25");
        Directory.CreateDirectory(Path.Combine(javaHome, "bin"));
        File.WriteAllText(Path.Combine(javaHome, "bin", "java"), string.Empty);
        File.WriteAllText(Path.Combine(javaHome, "release"), "JAVA_VERSION=\"25\"\n");

        try
        {
            using var http = new HttpClient(new MojangHandler(versionJson, client, server, index));
            var preparation = new SunrisePreparation(
                new SunriseLayout(root), http, new TestPlatformEnvironment(), new TestJavaProbe());
            using var cancellation = new CancellationTokenSource();

            var task = preparation.PrepareAsync(
                "v-test", javaHome, null, cancellation.Token);
            await WaitUntilAsync(() => File.Exists(pidPath), TimeSpan.FromSeconds(20));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);

            var pid = int.Parse(File.ReadAllText(pidPath).Trim());
            await WaitUntilAsync(() => !IsRunning(pid), TimeSpan.FromSeconds(10));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static string SunriseModuleFixtureSha1(byte[] bytes) =>
        Convert.ToHexStringLower(SHA1.HashData(bytes));

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return;
            await Task.Delay(25);
        }
        throw new Xunit.Sdk.XunitException("The condition did not hold before the timeout.");
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private sealed class MojangHandler(
        string versionJson,
        byte[] client,
        byte[] server,
        byte[] index) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            HttpContent content = path switch
            {
                _ when path.StartsWith("/v1/packages/", StringComparison.Ordinal) =>
                    new StringContent(versionJson),
                "/client.jar" => new ByteArrayContent(client),
                "/server.jar" => new ByteArrayContent(server),
                "/index.json" => new ByteArrayContent(index),
                _ => new StringContent("not found"),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content,
            });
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
