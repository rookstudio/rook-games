using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Re.Accounts;
using Re.Application.Launching;
using Re.Eco.Sunrise;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Platform;
using Re.Platform.Local;
using Re.Product;

namespace Re.Module.Sunrise.Tests;

/// <summary>A real module host over a temp data root, canned HTTP and an in-memory account stack.
/// Every command runs through the shipping parser, dispatcher and adapters; only the external
/// world (accounts, HTTP, Java probe) is substituted. No test touches the user's home, network,
/// Java runtime or game files.</summary>
internal sealed class SunriseModuleFixture : IAsyncDisposable
{
    public const string Tag = "v-test.1";

    private static readonly byte[] TestPrivateKeySeed = Convert.FromHexString(
        "9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60");

    internal static readonly string TestPublicKey = Convert.ToBase64String(
        new Ed25519PrivateKeyParameters(TestPrivateKeySeed, 0)
            .GeneratePublicKey()
            .GetEncoded());

    internal static string SignSums(string identity, string sums)
    {
        var message = Re.GameKit.SignedManifestVerifier.Message(
            "horizon release", identity, Encoding.UTF8.GetBytes(sums));
        var signer = new Ed25519Signer();
        signer.Init(true, new Ed25519PrivateKeyParameters(TestPrivateKeySeed, 0));
        signer.BlockUpdate(message, 0, message.Length);
        return Convert.ToBase64String(signer.GenerateSignature()) + "\n";
    }

    public const string AccountId = "official:sunrise";
    public const string AccountName = "Alex";
    public const string AccountProfileId = "069a79f4-44e9-4726-a5be-fca90e38aaf5";

    private readonly string _root;

    private SunriseModuleFixture(
        string root,
        ProductPaths paths,
        TestAccounts accounts,
        TestHttpHandler http)
    {
        _root = root;
        Paths = paths;
        Accounts = accounts;
        Http = http;
    }

    public ModuleTestHost Host { get; private set; } = null!;

    public ProductPaths Paths { get; }

    public TestAccounts Accounts { get; }

    public TestHttpHandler Http { get; }

    public string SunriseRoot => Path.Combine(Paths.Data, "sunrise");

    public string CacheRoot => Path.Combine(Paths.Cache, "sunrise", "cache");

    public string RuntimeRoot => Path.Combine(Paths.Cache, "sunrise", "runtime");

    public string VersionsRoot => Path.Combine(SunriseRoot, "versions");

    public static async Task<SunriseModuleFixture> StartAsync(
        IPlayStats? stats = null,
        Func<IAccountSessionBroker, IAccountSessionBroker>? wrapBroker = null,
        IGameLaunchGate? launchGate = null,
        IProcessSessions? processes = null)
    {
        SunriseInstaller.ReleaseKeys = [TestPublicKey];
        var root = Path.Combine(
            Path.GetTempPath(), "re-sunrise-module-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        var paths = new ProductPaths(
            Path.Combine(root, "data"),
            Path.Combine(root, "config"),
            Path.Combine(root, "cache"),
            Path.Combine(root, "run"));

        var services = new ModuleServices();
        services.Provide(paths);

        var http = new TestHttpHandler();
        services.Provide(http.CreateClient());

        var accounts = new TestAccounts();
        accounts.ProvideTo(services);
        if (wrapBroker is not null)
            services.Provide<IAccountSessionBroker>(wrapBroker(accounts.Service));

        var environment = new TestPlatformEnvironment()
            .SetFolder(Environment.SpecialFolder.UserProfile, Path.Combine(root, "home"))
            .SetVariable("HOME", Path.Combine(root, "home"))
            .SetVariable("PATH", string.Empty)
            .SetVariable("JAVA_HOME", null);
        services.Provide<IPlatformEnvironment>(environment);
        services.Provide(new TestJavaRuntimeProbe());
        if (stats is not null)
            services.Provide(stats);
        if (launchGate is not null)
            services.Provide<IGameLaunchGate>(launchGate);
        if (processes is not null)
            services.Provide(processes);

        var fixture = new SunriseModuleFixture(root, paths, accounts, http);
        services.Provide<ILaunchWorkflow>(
            new DeferredLaunchWorkflow(() => fixture.Host.Launch));
        fixture.Host = await ModuleTestHost.StartAsync(
            new SunriseModule(),
            new ModuleTestHostOptions
            {
                Services = services,
                // The machine surface keeps terminal drawing and prompts out of the assertions.
                MachineReadable = true,
            });
        return fixture;
    }

    /// <summary>Runs one command line and requires it to succeed.</summary>
    public async Task<ModuleRun> Ok(params string[] args)
    {
        var run = await Host.RunAsync(args);
        run.Succeeded.Should().BeTrue(
            $"command '{string.Join(' ', args)}' failed: {run.StandardOutput}{run.StandardError}");
        return run;
    }

    /// <summary>Runs one command line and requires it to fail.</summary>
    public async Task<ModuleRun> Fails(params string[] args)
    {
        var run = await Host.RunAsync(args);
        run.Succeeded.Should().BeFalse(
            $"command '{string.Join(' ', args)}' unexpectedly succeeded: {run.StandardOutput}");
        return run;
    }

    /// <summary>The machine <c>data</c> node, which is the command's typed payload.</summary>
    public static JsonElement Data(string output)
    {
        using var document = JsonDocument.Parse(output.Trim());
        return document.RootElement.GetProperty("data").Clone();
    }

    public static JsonElement Payload(string output) => Data(output);

    public static JsonElement Error(string output)
    {
        using var document = JsonDocument.Parse(output.Trim());
        return document.RootElement.GetProperty("diagnostics").EnumerateArray()
            .FirstOrDefault(diagnostic =>
                diagnostic.TryGetProperty("severity", out var severity)
                && string.Equals(severity.GetString(), "Error", StringComparison.Ordinal))
            .Clone();
    }

    public static string? ErrorCode(string output) =>
        Error(output).GetProperty("code").GetString();

    public static string? ErrorMessage(string output) =>
        Error(output).GetProperty("message").GetString();

    /// <summary>Seeds a selected online account whose provider advertises the Minecraft Java
    /// session capability. By default a real vault credential is seeded so material acquisition
    /// works for launch tests; pass <paramref name="seedCredential"/> false to leave the account
    /// without a credential.</summary>
    public async Task SelectOnlineAccountAsync(
        string? credentialHandle = null,
        DateTimeOffset? expiryUtc = null,
        bool seedCredential = true)
    {
        if (Accounts.Providers.Find("official") is null)
            Accounts.Providers.Register(new SunriseAccountProvider());
        if (seedCredential && credentialHandle is null)
        {
            var handle = await Accounts.Vault.StoreAsync(AccountCredentialCodec.Serialize(
                new AccountCredential { AccessToken = "sunrise-access-token" }));
            credentialHandle = handle.Value;
        }
        await Accounts.Repository.SaveAsync(new Account
        {
            Id = AccountId,
            Provider = "official",
            Username = AccountName,
            ProfileId = AccountProfileId,
            CredentialHandle = credentialHandle,
            ExpiryUtc = expiryUtc,
        });
        await Accounts.Repository.SelectAsync(AccountId, "sunrise");
    }

    /// <summary>Writes the version folder an installed+prepared build leaves behind, without any
    /// install or prepare pipeline. Perfect for Play and status assertions.</summary>
    public string WriteFakeBuild(
        bool prepared = true,
        bool withBinary = true,
        string clientScript = "#!/bin/sh\nexit 0\n")
    {
        var versionDir = Path.Combine(VersionsRoot, Tag);
        Directory.CreateDirectory(versionDir);
        File.WriteAllText(Path.Combine(versionDir, ".installed"), string.Empty);
        File.WriteAllText(
            Path.Combine(versionDir, "research-lock.json"),
            """{"minecraft":{"version":"26.3","java_major":25,"accepted_manifest_sha1":[]}}""");
        if (withBinary)
            WriteScript(Path.Combine(versionDir, "sunrise-client"), clientScript);
        if (prepared)
        {
            var resources = Path.Combine(
                versionDir, ".local", "sunrise-client", "26.3");
            Directory.CreateDirectory(resources);
            File.WriteAllText(Path.Combine(resources, "sunrise-resources.json"), "{}");
        }
        Directory.CreateDirectory(VersionsRoot);
        File.WriteAllText(Path.Combine(VersionsRoot, "selected"), Tag);
        return versionDir;
    }

    /// <summary>Serves a verified install archive for <see cref="Tag"/> and returns its bytes.</summary>
    public byte[] ServeInstall(
        string tag = Tag,
        string minecraft = "26.3",
        string? acceptedManifestSha1 = null,
        string? prepareScript = null,
        string? sumsOverride = null,
        bool withSignature = true)
    {
        var archive = FakeArchive(tag, minecraft, acceptedManifestSha1, prepareScript);
        var asset = SunriseInstaller.GameAsset();
        var baseUrl =
            $"https://github.com/sunrise-org/sunrise/releases/download/{Uri.EscapeDataString(tag)}";
        var hash = Convert.ToHexStringLower(SHA256.HashData(archive));
        var sums = sumsOverride ?? $"{hash}  {asset}\n";

        Http.Map(
            request => request.RequestUri == new Uri($"{baseUrl}/SHA256SUMS"),
            _ => Text(sums));
        if (withSignature)
        {
            var signature = SignSums(tag, sums);
            Http.Map(
                request => request.RequestUri == new Uri($"{baseUrl}/SHA256SUMS.sig"),
                _ => Text(signature));
        }
        Http.Map(
            request => request.RequestUri == new Uri($"{baseUrl}/{asset}"),
            _ => Bytes(archive));
        return archive;
    }

    /// <summary>Serves one GitHub Atom release feed naming <paramref name="tags"/>.</summary>
    public void ServeReleaseFeed(params string[] tags)
    {
        var entries = string.Join(
            string.Empty,
            tags.Select(tag => $"""
                <entry>
                  <id>tag:github.com,2008:Repository/1/{tag}</id>
                  <title>{tag}</title>
                  <updated>2026-11-24T00:00:00Z</updated>
                </entry>
                """));
        Http.Map(
            "https://github.com/sunrise-org/sunrise/releases.atom",
            $"""
            <feed xmlns="http://www.w3.org/2005/Atom">
              <title>Sunrise</title>
              {entries}
            </feed>
            """,
            contentType: "application/atom+xml");
    }

    /// <summary>A fake Java 25 home; preparation reads its release file without starting Java.</summary>
    public string FakeJavaHome()
    {
        var home = Path.Combine(_root, "java-25");
        Directory.CreateDirectory(Path.Combine(home, "bin"));
        var java = Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
        File.WriteAllText(java, string.Empty);
        File.WriteAllText(Path.Combine(home, "release"), "JAVA_VERSION=\"25\"\n");
        return home;
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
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
    }

    public static HttpResponseMessage Text(string content, string? contentType = null)
    {
        var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(content),
        };
        if (contentType is { Length: > 0 })
            response.Content.Headers.ContentType =
                System.Net.Http.Headers.MediaTypeHeaderValue.Parse(contentType);
        return response;
    }

    public static HttpResponseMessage Bytes(byte[] content) =>
        new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(content) };

    public static void WriteScript(string path, string content)
    {
        File.WriteAllText(path, content);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>Builds the published archive shape: one top-level folder with the client, the
    /// prepare tool and the research lock. The default prepare tool writes the resource manifest
    /// an installed build is expected to produce.</summary>
    public static byte[] FakeArchive(
        string tag,
        string minecraft = "26.3",
        string? acceptedManifestSha1 = null,
        string? prepareScript = null)
    {
        var accepted = acceptedManifestSha1 is null
            ? "[]"
            : $"[\"{acceptedManifestSha1}\"]";
        var lockJson =
            $"{{\"minecraft\":{{\"version\":\"{minecraft}\",\"java_major\":25,"
            + $"\"accepted_manifest_sha1\":{accepted}}}}}";
        var script = prepareScript ?? """
            #!/bin/sh
            root=""
            previous=""
            for argument in "$@"; do
              if [ "$previous" = "--root" ]; then root="$argument"; fi
              previous="$argument"
            done
            mkdir -p "$root/.local/sunrise-client/26.3"
            printf '{}' > "$root/.local/sunrise-client/26.3/sunrise-resources.json"
            exit 0
            """;
        var entries = new (string Name, byte[] Data)[]
        {
            ("sunrise/sunrise-client", Encoding.UTF8.GetBytes("#!/bin/sh\nexit 0\n")),
            ("sunrise/sunrise-prepare", Encoding.UTF8.GetBytes(script)),
            ("sunrise/research-lock.json", Encoding.UTF8.GetBytes(lockJson)),
        };
        var asset = SunriseInstaller.GameAsset();
        return asset.EndsWith(".zip", StringComparison.Ordinal)
            ? Zip(entries)
            : TarGz(entries);
    }

    public static string Sha1(byte[] bytes) =>
        Convert.ToHexStringLower(SHA1.HashData(bytes));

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

    private sealed class SunriseAccountProvider : IAccountProvider, IAccountSessionProvider
    {
        public string Id => "official";

        public string DisplayName => "Official";

        public IReadOnlyCollection<string> Capabilities => ["minecraft:java-session"];

        public Task<AccountLoginResult> LoginAsync(
            AccountLoginRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AccountLoginResult> RefreshAsync(
            Account account,
            AccountCredential current,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AccountSessionResult> CreateSessionAsync(
            Account account,
            string accessToken,
            AccountSessionRequest request,
            CancellationToken ct = default)
        {
            if (!string.Equals(
                    request.Capability,
                    "minecraft:java-session",
                    StringComparison.Ordinal))
            {
                throw new AccountProviderException(
                    "capability-unavailable",
                    $"Official does not derive '{request.Capability}' material.");
            }
            return Task.FromResult(new AccountSessionResult(
            [
                new AccountSessionValue("username", account.Username, Secret: false),
                new AccountSessionValue("uuid", account.ProfileId ?? AccountProfileId, Secret: false),
                new AccountSessionValue("user-type", "provider-type", Secret: false),
                new AccountSessionValue("access-token", accessToken),
            ]));
        }
    }
}

internal sealed class DeferredLaunchWorkflow(Func<ILaunchWorkflow> resolve) : ILaunchWorkflow
{
    private ILaunchWorkflow Current =>
        resolve() ?? throw new InvalidOperationException("The module host has not started.");

    public Task<ApplicationLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        CancellationToken ct = default) =>
        Current.LaunchAsync(input, ct);

    public Task<ApplicationLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        LaunchSecretMaterial secret,
        CancellationToken ct = default) =>
        Current.LaunchAsync(input, secret, ct);

    public Task<ApplicationLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        IReadOnlyList<LaunchSecretMaterial> materials,
        CancellationToken ct = default) =>
        Current.LaunchAsync(input, materials, ct);
}

internal sealed class FakeProcessSessions : IProcessSessions
{
    public List<ProcessSessionSpec> Specs { get; } = [];

    public FakeProcessSession Session { get; } = new();

    public Action<ProcessSessionSpec>? OnStart { get; set; }

    public Task<IProcessSession> StartAsync(
        ProcessSessionSpec spec,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Specs.Add(spec);
        OnStart?.Invoke(spec);
        return Task.FromResult<IProcessSession>(Session);
    }

    public IReadOnlyList<IProcessSession> List() => [Session];

    public IProcessSession? Find(string id) =>
        string.Equals(id, Session.Id, StringComparison.Ordinal) ? Session : null;
}

internal sealed class FakeProcessSession : IProcessSession
{
    public string Id => "proc-fake";

    public int? ProcessId => 4242;

    public bool HasExited { get; private set; }

    public int? ExitCode { get; private set; }

    public string? OutputPath => null;

    public string Output { get; set; } = string.Empty;

    public bool Successful { get; set; } = true;

    public int ResultExitCode { get; set; }

    public string? Error { get; set; }

    public int DisposeCalls { get; private set; }

    public Task<ProcessSessionResult> WaitAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        HasExited = true;
        ExitCode = ResultExitCode;
        return Task.FromResult(new ProcessSessionResult(
            Started: true,
            Successful,
            ExitCode,
            Error,
            TimeSpan.FromMilliseconds(1)));
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        HasExited = true;
        return Task.CompletedTask;
    }

    public Task<string> ReadOutputAsync(
        int maxChars = 64 * 1024,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var output = Output;
        return Task.FromResult(
            output.Length <= maxChars ? output : output[^maxChars..]);
    }

    public ValueTask DisposeAsync()
    {
        DisposeCalls++;
        return ValueTask.CompletedTask;
    }
}
