using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Eco.SS14;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Platform.Local;
using Re.Product;
using Re.Testing;

namespace Re.Module.SS14.Tests;

/// <summary>Options the host fixture applies before the module registers.</summary>
internal sealed record SS14ModuleFixtureOptions
{
    /// <summary>Suppresses the built-in official hub so a test never probes the real network.</summary>
    public bool NoDefaultHubs { get; init; }

    /// <summary>Publishes the shared account stack so sign-in and selection are available.</summary>
    public bool Accounts { get; init; }

    /// <summary>Makes the prompt accept answers, as an interactive terminal surface does.</summary>
    public bool Interactive { get; init; }

    /// <summary>Seeds a store that exposes only <see cref="IStore"/>; the host wraps it in the
    /// migration-aware atomic component store at activation.</summary>
    public bool NonAtomicStore { get; init; }

    /// <summary>Sets <c>RL_SS14_BUILDS_URL</c>, making the configured URL the only build source.</summary>
    public string? BuildsUrl { get; init; }

    /// <summary>Sets <c>RL_SS14_MODULES_URL</c>, making the configured URL the only module source.</summary>
    public string? ModulesUrl { get; init; }

    /// <summary>Sets <c>RL_SS14_RID</c> so a manifest install picks a deterministic platform.</summary>
    public string? Rid { get; init; }

    /// <summary>Overrides the broker's account-health answer while keeping the real account
    /// directory and registrar.</summary>
    public Func<Account, string?, AccountHealth>? Health { get; init; }

    /// <summary>Supplies the platform launch gate the module composes into Play.</summary>
    public IGameLaunchGate? LaunchGate { get; init; }

    /// <summary>Overrides <c>RL_SS14_LOADER</c>, for example a script that records a launch.</summary>
    public string? LoaderPath { get; init; }
}

/// <summary>A real module host over a temp data root and a canned HTTP transport. Every command
/// runs through the shipping parser, dispatcher and adapters; only the external world is
/// substituted.</summary>
internal sealed class SS14ModuleFixture : IAsyncDisposable
{
    internal static readonly string[] Settings =
    [
        "RL_SS14_ROOT",
        "RL_SS14_HUB",
        "RL_SS14_AUTH_URL",
        "RL_SS14_AUTH_FALLBACK_URL",
        "RL_SS14_BUILDS_URL",
        "RL_SS14_MODULES_URL",
        "RL_SS14_PUBLIC_KEY",
        "RL_SS14_LOADER",
        "RL_SS14_RID",
        "RL_SS14_NO_DEFAULT_HUBS",
    ];

    private readonly string _tempRoot;

    private SS14ModuleFixture(
        string tempRoot,
        string root,
        ProductPaths paths,
        ModuleTestHost host,
        TestHttpHandler http,
        TestPrompt prompt,
        TestAccounts? accounts)
    {
        _tempRoot = tempRoot;
        Root = root;
        Paths = paths;
        Host = host;
        Http = http;
        Prompt = prompt;
        Accounts = accounts;
    }

    public ModuleTestHost Host { get; }

    public TestHttpHandler Http { get; }

    public TestPrompt Prompt { get; }

    public TestAccounts? Accounts { get; }

    public ProductPaths Paths { get; }

    /// <summary>The module data root named by <c>RL_SS14_ROOT</c>.</summary>
    public string Root { get; }

    public static async Task<SS14ModuleFixture> StartAsync(
        Func<SS14ModuleFixtureOptions, SS14ModuleFixtureOptions>? configure = null)
    {
        var options = configure?.Invoke(new SS14ModuleFixtureOptions())
            ?? new SS14ModuleFixtureOptions();

        var tempRoot = Path.Combine(
            Path.GetTempPath(), "re-ss14-module-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(tempRoot);
        var root = Path.Combine(tempRoot, "ss14");
        var paths = new ProductPaths(
            Path.Combine(tempRoot, "data"),
            Path.Combine(tempRoot, "config"),
            Path.Combine(tempRoot, "cache"),
            Path.Combine(tempRoot, "run"));

        var http = new TestHttpHandler();
        var services = new ModuleServices();
        services.Provide(paths);
        services.Provide<IStore>(
            options.NonAtomicStore ? new NonAtomicStore() : new InMemoryStore());
        services.Provide(http.CreateClient());
        if (options.LaunchGate is not null)
            services.Provide<IGameLaunchGate>(options.LaunchGate);

        var prompt = new TestPrompt { IsInteractive = options.Interactive };
        TestAccounts? accounts = null;
        if (options.Accounts)
        {
            accounts = new TestAccounts();
            if (options.Health is null)
            {
                accounts.ProvideTo(services);
            }
            else
            {
                services.Provide<AccountRepository>(accounts.Repository);
                services.Provide<IAccountDirectory>(accounts.Repository);
                services.Provide(accounts.Service);
                services.Provide<IAccountRegistrar>(accounts.Service);
                services.Provide(accounts.Providers);
                services.Provide<IAccountSessionBroker>(
                    new HealthBroker(accounts.Service, options.Health));
            }
        }

        var configuration = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["RL_SS14_ROOT"] = root,
        };
        if (options.NoDefaultHubs)
            configuration["RL_SS14_NO_DEFAULT_HUBS"] = "1";
        if (options.BuildsUrl is { Length: > 0 } buildsUrl)
            configuration["RL_SS14_BUILDS_URL"] = buildsUrl;
        if (options.ModulesUrl is { Length: > 0 } modulesUrl)
            configuration["RL_SS14_MODULES_URL"] = modulesUrl;
        if (options.Rid is { Length: > 0 } rid)
            configuration["RL_SS14_RID"] = rid;
        if (options.LoaderPath is { Length: > 0 } loader)
            configuration["RL_SS14_LOADER"] = loader;

        var host = await ModuleTestHost.StartAsync(
            new SS14Module(),
            new ModuleTestHostOptions
            {
                Services = services,
                Prompt = prompt,
                Settings = Settings,
                Configuration = configuration,
                TrustLevel = TrustLevel.Unsigned,
                SeedAccountServices = options.Accounts,
            });
        return new SS14ModuleFixture(tempRoot, root, paths, host, http, prompt, accounts);
    }

    /// <summary>Runs one command line and requires it to succeed.</summary>
    public async Task<ModuleRun> Ok(params string[] args)
    {
        var run = await Host.RunAsync(args);
        run.Succeeded.Should().BeTrue(
            $"command '{string.Join(' ', args)}' failed: {run.StandardOutput}{run.StandardError}");
        return run;
    }

    /// <summary>Copies one server's <c>/info</c> and <c>/status</c> documents into the transport.
    /// </summary>
    public void MapServer(
        string address,
        string? name = "Play",
        string? engineVersion = "298.0.0",
        string authMode = "Optional",
        bool includeBuild = true)
    {
        var parsed = SS14Uris.Parse(address);
        Http.Map(
            SS14Uris.InfoAddress(parsed).ToString(),
            JsonSerializer.Serialize(new
            {
                name,
                desc = "A test server",
                build = includeBuild
                    ? new
                    {
                        engine_version = engineVersion,
                        version = "10.0.0",
                        fork_id = "test-fork",
                        manifest_url = "https://content.test/manifest",
                        manifest_download_url = "https://content.test/download",
                        manifest_hash = new string('B', 64),
                    }
                    : null,
                auth = new { mode = authMode, public_key = "server-public-key" },
                privacy_policy = (object?)null,
                links = new[] { new { name = "Site", icon = (string?)null, url = "https://example.test" } },
            }),
            contentType: "application/json");
        Http.Map(
            SS14Uris.StatusAddress(parsed).ToString(),
            JsonSerializer.Serialize(new
            {
                name,
                players = 7,
                soft_max_players = 20,
                run_level = 1,
                tags = new[] { "lang:en", "region:eu_w", "rp:low" },
                map = "TestMap",
            }),
            contentType: "application/json");
    }

    /// <summary>Adds one server whose <c>/info</c> declares a privacy policy.</summary>
    public void MapPolicyServer(string address, string identifier, string version)
    {
        var parsed = SS14Uris.Parse(address);
        Http.Map(
            SS14Uris.InfoAddress(parsed).ToString(),
            JsonSerializer.Serialize(new
            {
                name = "Policy",
                build = new { engine_version = "298.0.0", version = "10.0.0", fork_id = "fork" },
                auth = new { mode = "Optional" },
                privacy_policy = new
                {
                    identifier,
                    version,
                    link = "https://example.test/privacy",
                },
            }),
            contentType: "application/json");
        Http.Map(
            SS14Uris.StatusAddress(parsed).ToString(),
            "{}",
            contentType: "application/json");
    }

    public static JsonElement Payload(string output)
    {
        using var document = JsonDocument.Parse(output.Trim());
        return document.RootElement.GetProperty("data").Clone();
    }

    public static JsonElement Error(string output)
    {
        using var document = JsonDocument.Parse(output.Trim());
        return document.RootElement.GetProperty("diagnostics").EnumerateArray()
            .FirstOrDefault(diagnostic =>
                diagnostic.TryGetProperty("severity", out var severity)
                && string.Equals(severity.GetString(), "Error", StringComparison.Ordinal))
            .Clone();
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class HealthBroker(
        AccountService inner,
        Func<Account, string?, AccountHealth> health) : IAccountSessionBroker
    {
        public Task<AccountSession> AcquireAsync(
            Account account,
            IReadOnlyCollection<string> capabilities,
            CancellationToken ct = default) => inner.AcquireAsync(account, capabilities, ct);

        public Task<AccountSession> AcquireAsync(
            Account account,
            string capability,
            CancellationToken ct = default) => inner.AcquireAsync(account, capability, ct);

        public bool Supports(Account account, string capability) =>
            inner.Supports(account, capability);

        public Task<string> ReadAccessTokenAsync(
            AccountSession session,
            CancellationToken ct = default) => inner.ReadAccessTokenAsync(session, ct);

        public Task<AccountSessionLease> AcquireMaterialAsync(
            Account account,
            string capability,
            IReadOnlyDictionary<string, string>? parameters = null,
            CancellationToken ct = default) =>
            inner.AcquireMaterialAsync(account, capability, parameters, ct);

        public AccountHealth GetHealth(Account account, string? capability = null) =>
            health(account, capability);
    }

    /// <summary>An <see cref="IStore"/> with no <see cref="IStoreAtomic"/> capability, so only the
    /// host's activation store can satisfy SS14's durable state.</summary>
    private sealed class NonAtomicStore : IStore
    {
        private readonly InMemoryStore _inner = new();

        public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class => _inner.GetAsync<T>(entity, ct);

        public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default)
            where T : class => _inner.SetAsync(entity, value, ct);

        public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class => _inner.DeleteAsync<T>(entity, ct);

        public IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
            CancellationToken ct = default) where T : class => _inner.QueryAsync<T>(ct);
    }
}
