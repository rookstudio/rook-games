using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Re.Testing;

namespace Re.Eco.Hytale.Tests;

/// <summary>Fixtures shared by the managed-runtime and instance-package tests. They build the same
/// isolated state and HTTP fakes without touching the machine's real Hytale or Java data.</summary>
internal static class RuntimeTestSupport
{
    public const string RuntimeVersion = "25.0.1+8";

    public static (HytaleState State, HytaleGame Game, HytaleInstance Instance) Game(
        string root,
        string? java = null)
    {
        var data = Path.Combine(root, "rook");
        var state = new HytaleState(new InMemoryStore(), data);
        var game = new HytaleGame(
            state,
            new HytaleDiscovery(new HytaleDiscoveryOptions(
                GameDirectory: Path.Combine(root, "game"),
                Home: root,
                XdgDataHome: Path.Combine(root, "xdg"))),
            TestTree.Probe(),
            () => false);
        var userData = state.OwnedUserData("play");
        var instance = new HytaleInstance(
            "play",
            "Play",
            "custom",
            Path.Combine(root, "game"),
            userData,
            OwnsUserData: true,
            java,
            "release",
            "72",
            "2026.09.08-test",
            "test");
        state.AddInstanceAsync(instance, select: true).GetAwaiter().GetResult();
        state.AddProfileAsync("Player", null, select: true).GetAwaiter().GetResult();
        return (state, game, instance);
    }

    public static (HytaleState State, HytaleGame Game) EmptyGame(string root)
    {
        var state = new HytaleState(new InMemoryStore(), Path.Combine(root, "rook"));
        var game = new HytaleGame(
            state,
            new HytaleDiscovery(new HytaleDiscoveryOptions(
                GameDirectory: Path.Combine(root, "game"),
                Home: root,
                XdgDataHome: Path.Combine(root, "xdg"))),
            TestTree.Probe(),
            () => false);
        return (state, game);
    }

    public static HytaleInstaller Installer(string root) => new(
        new HttpClient(new UnexpectedHandler()),
        Path.Combine(root, "official"));

    public static byte[] RuntimeArchive(
        string root,
        string version = RuntimeVersion,
        string top = "jdk-25.0.1+8")
    {
        var home = Path.Combine(root, ".archive-source", top);
        TestTree.JavaVersion(home, version);
        File.WriteAllText(Path.Combine(home, "release"), $"JAVA_VERSION=\"{version}\"\n");
        Directory.CreateDirectory(Path.Combine(home, "lib"));
        File.WriteAllText(Path.Combine(home, "lib", "modules"), "modules");

        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: false))
        {
            foreach (var file in Directory
                .EnumerateFiles(home, "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal))
            {
                var relative = Path
                    .GetRelativePath(root + Path.DirectorySeparatorChar + ".archive-source", file)
                    .Replace('\\', '/');
                var entry = new PaxTarEntry(TarEntryType.RegularFile, relative)
                {
                    DataStream = new MemoryStream(File.ReadAllBytes(file)),
                };
                if (!OperatingSystem.IsWindows())
                    entry.Mode = File.GetUnixFileMode(file);
                tar.WriteEntry(entry);
            }
        }

        return output.ToArray();
    }

    public static byte[] AdoptiumJson(byte[] archive, string? checksum = null) =>
        JsonSerializer.SerializeToUtf8Bytes(new[]
        {
            new
            {
                binary = new
                {
                    package = new
                    {
                        link = "https://github.com/adoptium/temurin25-test.tar.gz",
                        checksum = checksum
                            ?? Convert.ToHexString(SHA256.HashData(archive)).ToLowerInvariant(),
                        name = "temurin25-test.tar.gz",
                        size = archive.Length,
                    },
                },
                version = new { semver = RuntimeVersion },
            },
        });
}

/// <summary>A message handler that matches request URIs by prefix and records every call.</summary>
internal sealed class MapHandler : HttpMessageHandler
{
    private readonly List<(string Prefix, byte[] Body)> _responses = [];

    public int Calls { get; private set; }

    public MapHandler Add(string prefix, byte[] body)
    {
        _responses.Add((prefix, body));
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Calls++;
        var uri = request.RequestUri?.AbsoluteUri
            ?? throw new InvalidOperationException("The request has no URI.");
        foreach (var (prefix, body) in _responses)
        {
            if (!uri.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(body),
            });
        }

        throw new InvalidOperationException($"Unexpected request '{uri}'.");
    }
}

/// <summary>A handler that fails the test when a request is made.</summary>
internal sealed class UnexpectedHandler : HttpMessageHandler
{
    public int Calls { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Calls++;
        throw new InvalidOperationException(
            $"Unexpected network request '{request.RequestUri}'.");
    }
}
