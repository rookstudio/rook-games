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

    [Fact]
    public async Task PreparationRunsTheShippedToolThroughInjectedProcessSessions()
    {
        using var scenario = new PrepareScenario();
        var sessions = new FakeProcessSessions();
        sessions.Session.Output =
            "{\"message\":\"Checking Minecraft files\"}\n"
            + "{\"fraction\":0.5}\n"
            + "plain tool line\n";
        sessions.Session.OnWait = scenario.WritePreparedManifest;
        var progress = new List<SunrisePrepareProgress>();
        var preparation = scenario.CreatePreparation(sessions);

        var result = await preparation.PrepareAsync(
            "v-test", scenario.JavaHome,
            new InlineProgress<SunrisePrepareProgress>(progress.Add),
            CancellationToken.None);

        result.Version.Should().Be("v-test");
        result.Minecraft.Should().Be("26.3");
        result.ResourcesDirectory.Should().Be(
            Path.Combine(scenario.VersionDir, ".local", "sunrise-client", "26.3"));

        var spec = sessions.Starts.Should().ContainSingle().Subject;
        spec.Executable.Should().Be(scenario.PreparePath);
        spec.WorkingDirectory.Should().Be(scenario.VersionDir);
        spec.Environment.Should().BeEmpty();
        var cache = Path.Combine(scenario.Layout.Cache, "minecraft", "26.3");
        spec.Arguments.Should().Equal(
            "--prepare",
            "--server-jar", Path.Combine(cache, "server.jar"),
            "--version-json", Path.Combine(cache, "version-26.3.json"),
            "--client-jar", Path.Combine(cache, "client.jar"),
            "--libraries-dir", Path.Combine(cache, "libraries"),
            "--assets-dir", Path.Combine(cache, "assets"),
            "--java-home", scenario.JavaHome,
            "--root", scenario.VersionDir,
            "--complete",
            "--progress", "json");
        progress.Should().Contain(item =>
            item.Message == "Checking Minecraft files"
            && Math.Abs(item.Fraction - 0.86) < 1e-9);
        progress.Should().Contain(item =>
            item.Message == "Preparing Sunrise resources"
            && Math.Abs(item.Fraction - 0.93) < 1e-9);
        progress.Should().Contain(item =>
            item.Message == "plain tool line"
            && Math.Abs(item.Fraction - 0.86) < 1e-9);
        sessions.Session.WaitCalls.Should().Be(1);
        sessions.Session.DisposeCalls.Should().Be(1);
    }

    [Fact]
    public async Task PreparationUsesAHostProbedJavaHomeThatDoesNotExistLocally()
    {
        using var scenario = new PrepareScenario();
        var requested = Path.Combine(scenario.Root, "host-jdk-25");
        Directory.Exists(requested).Should().BeFalse();
        var probe = new TestHostJavaProbe
        {
            OnInspectHome = (home, minimum) => new JavaRuntimeInfo(
                Path.Combine(home, "bin", "java"), true, minimum <= 25, 25, "Java 25"),
        };
        var sessions = new FakeProcessSessions();
        sessions.Session.OnWait = scenario.WritePreparedManifest;
        var preparation = scenario.CreatePreparation(sessions, probe);

        var result = await preparation.PrepareAsync(
            "v-test", requested, null, CancellationToken.None);

        result.Version.Should().Be("v-test");
        probe.HomeCalls.Should().ContainSingle().Which.Should().Be((requested, 25));
        probe.ExecutableCalls.Should().BeEmpty();
        var spec = sessions.Starts.Should().ContainSingle().Subject;
        var index = spec.Arguments.ToList().IndexOf("--java-home");
        index.Should().BeGreaterThanOrEqualTo(0);
        spec.Arguments[index + 1].Should().Be(Path.GetFullPath(requested));
        Directory.Exists(requested).Should().BeFalse(
            "the host inspects the approved home without granting the module local file access");
    }

    [Fact]
    public async Task PreparationReportsSessionFailureAndErrorOutput()
    {
        using var scenario = new PrepareScenario();
        var sessions = new FakeProcessSessions();
        sessions.Session.Output = "{\"error\":\"missing server jar\"}\nplain failure line\n";
        sessions.Session.Successful = false;
        sessions.Session.ResultExitCode = 7;
        var preparation = scenario.CreatePreparation(sessions);

        var exception = await preparation
            .Invoking(item => item.PrepareAsync(
                "v-test", scenario.JavaHome, null, CancellationToken.None))
            .Should().ThrowAsync<SunriseGameException>();

        exception.Which.Message.Should().Contain("sunrise-prepare failed with exit 7");
        exception.Which.Message.Should().Contain("missing server jar");
        sessions.Session.DisposeCalls.Should().Be(1);
    }

    [Fact]
    public async Task CancellingSessionPreparationStopsTheProcessSession()
    {
        using var scenario = new PrepareScenario();
        var sessions = new FakeProcessSessions();
        sessions.Session.HangUntilCancelled = true;
        var preparation = scenario.CreatePreparation(sessions);
        using var cancellation = new CancellationTokenSource();

        var task = preparation.PrepareAsync(
            "v-test", scenario.JavaHome, null, cancellation.Token);
        await sessions.Session.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        sessions.Session.StopCalls.Should().Be(1);
        sessions.Session.LastStopToken.CanBeCanceled.Should().BeTrue();
        sessions.Session.DisposeCalls.Should().Be(1);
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

    private sealed class PrepareScenario : IDisposable
    {
        private const string MinecraftVersion = "26.3";
        private readonly HttpClient _http;

        public PrepareScenario()
        {
            Root = Path.Combine(Path.GetTempPath(), $"re-sunrise-session-{Guid.NewGuid():n}");
            VersionDir = Path.Combine(Root, "versions", "v-test");
            Layout = new SunriseLayout(Root);
            Directory.CreateDirectory(VersionDir);
            Client = Encoding.UTF8.GetBytes("client-jar");
            Server = Encoding.UTF8.GetBytes("server-jar");
            Index = Encoding.UTF8.GetBytes("{\"objects\":{}}");
            VersionJson = $$"""
                {
                  "downloads": {
                    "client": {"url": "https://mojang.test/client.jar", "sha1": "{{SunriseModuleFixtureSha1(Client)}}"},
                    "server": {"url": "https://mojang.test/server.jar", "sha1": "{{SunriseModuleFixtureSha1(Server)}}"}
                  },
                  "libraries": [],
                  "assetIndex": {"id": "26", "url": "https://mojang.test/index.json", "sha1": "{{SunriseModuleFixtureSha1(Index)}}"}
                }
                """;
            var manifest = SunriseModuleFixtureSha1(Encoding.UTF8.GetBytes(VersionJson));
            File.WriteAllText(Path.Combine(VersionDir, ".installed"), string.Empty);
            File.WriteAllText(
                Path.Combine(VersionDir, "research-lock.json"),
                $"{{\"minecraft\":{{\"version\":\"{MinecraftVersion}\",\"java_major\":25,"
                + $"\"accepted_manifest_sha1\":[\"{manifest}\"]}}}}");
            PreparePath = Path.Combine(
                VersionDir,
                OperatingSystem.IsWindows() ? "sunrise-prepare.exe" : "sunrise-prepare");
            File.WriteAllText(PreparePath, "#!/bin/sh\nexit 42\n");
            JavaHome = Path.Combine(Root, "java-25");
            Directory.CreateDirectory(Path.Combine(JavaHome, "bin"));
            File.WriteAllText(Path.Combine(JavaHome, "bin", "java"), string.Empty);
            File.WriteAllText(Path.Combine(JavaHome, "release"), "JAVA_VERSION=\"25\"\n");
            _http = new HttpClient(new MojangHandler(VersionJson, Client, Server, Index));
        }

        public string Root { get; }

        public string VersionDir { get; }

        public string JavaHome { get; }

        public string PreparePath { get; }

        public SunriseLayout Layout { get; }

        public string VersionJson { get; }

        public byte[] Client { get; }

        public byte[] Server { get; }

        public byte[] Index { get; }

        public SunrisePreparation CreatePreparation(
            IProcessSessions? sessions = null,
            IJavaRuntimeProbe? probe = null) =>
            new(Layout, _http, new TestPlatformEnvironment(), probe ?? new TestJavaProbe(), sessions);

        public void WritePreparedManifest()
        {
            var resources = Path.Combine(
                VersionDir, ".local", "sunrise-client", MinecraftVersion);
            Directory.CreateDirectory(resources);
            File.WriteAllText(Path.Combine(resources, "sunrise-resources.json"), "{}");
        }

        public void Dispose()
        {
            _http.Dispose();
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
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
