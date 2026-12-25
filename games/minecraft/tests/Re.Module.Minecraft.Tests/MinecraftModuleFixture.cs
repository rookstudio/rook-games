using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Reconciliation;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.GameKit;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Platform.Local;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Minecraft.Tests;

/// <summary>A real module host over a temp data root, an in-memory account stack and a canned HTTP
/// transport. Every command runs through the shipping parser, dispatcher and adapters; only the
/// external world (accounts, HTTP, clock, process probe) is substituted.</summary>
internal sealed class MinecraftModuleFixture : IAsyncDisposable
{
    private static readonly string[] Settings =
        ["RELIB_CURSEFORGE_API_KEY", "RL_PRISM_INSTANCES"];

    private readonly string _root;

    private MinecraftModuleFixture(
        string root,
        ProductPaths paths,
        KernelWorkspace workspace,
        TestAccounts accounts,
        OfflineIdentities offline,
        TestHttpHandler http,
        TestPrompt prompt,
        FakeSelectedFileAccess selectedFiles)
    {
        _root = root;
        Paths = paths;
        Workspace = workspace;
        Accounts = accounts;
        Offline = offline;
        Http = http;
        Prompt = prompt;
        SelectedFiles = selectedFiles;
    }

    public ModuleTestHost Host { get; private set; } = null!;

    public ProductPaths Paths { get; }

    public KernelWorkspace Workspace { get; }

    public TestAccounts Accounts { get; }

    public OfflineIdentities Offline { get; }

    public TestHttpHandler Http { get; }

    public TestPrompt Prompt { get; }

    public FakeSelectedFileAccess SelectedFiles { get; }

    public string ScratchDirectory => Path.Combine(Paths.Cache, "minecraft", "tmp");

    public static async Task<MinecraftModuleFixture> StartAsync(
        IContentReferences? contentReferences = null,
        IReadOnlyDictionary<string, string>? configuration = null,
        Func<Account, string?, AccountHealth>? accountHealth = null,
        IGameLaunchGate? launchGate = null,
        IContentUpdateGate? updateGate = null,
        bool routeModuleReconciliationThroughTestHttp = false,
        bool alternateDownloads = false)
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-minecraft-module-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        var paths = new ProductPaths(
            Path.Combine(root, "data"),
            Path.Combine(root, "config"),
            Path.Combine(root, "cache"),
            Path.Combine(root, "run"));
        var services = new ModuleServices();
        services.Provide(paths);
        if (contentReferences is not null)
            services.Provide(contentReferences);

        var http = new TestHttpHandler();
        services.Provide(http.CreateClient());
        DeferredReconciliation? deferredReconciliation = null;
        if (routeModuleReconciliationThroughTestHttp)
        {
            deferredReconciliation = new DeferredReconciliation();
            services.Provide<IReconciliationWorkflow>(deferredReconciliation);
        }
        if (launchGate is not null)
            services.Provide<IGameLaunchGate>(launchGate);
        if (updateGate is not null)
            services.Provide<IContentUpdateGate>(updateGate);

        var accounts = new TestAccounts();
        accounts.Providers.Register(new TestAccountProvider(
            "official",
            "msa",
            "Official",
            [MinecraftLaunch.JavaSessionCapability, MinecraftLaunch.SessionCapability]));
        accounts.Providers.Register(new TestAccountProvider(
            "alternate",
            "custom",
            "Alternate",
            alternateDownloads ? [MinecraftLaunch.SessionCapability, MinecraftLicense.DownloadCapability]
                : [MinecraftLaunch.SessionCapability]));
        accounts.ProvideTo(services);
        if (accountHealth is not null)
            services.Provide<IAccountSessionBroker>(
                new HealthBroker(accounts.Service, accountHealth));
        var offline = new OfflineIdentities(accounts.Repository, accounts.Store);
        services.Provide<IOfflineIdentities>(offline);

        var workspace = new KernelWorkspace(Path.Combine(root, "kernel"));
        services.Provide(workspace);
        var selectedFiles = new FakeSelectedFileAccess();
        services.Provide<ISelectedFileAccess>(selectedFiles);

        var prompt = new TestPrompt();
        var fixture = new MinecraftModuleFixture(
            root, paths, workspace, accounts, offline, http, prompt, selectedFiles);
        fixture.Host = await ModuleTestHost.StartAsync(
            new MinecraftModule(),
            new ModuleTestHostOptions
            {
                Services = services,
                Prompt = prompt,
                // The machine surface disables the icon store, so a headless run never loads a
                // drawing backend, and it makes prompt availability explicit.
                MachineReadable = true,
                Settings = Settings,
                Configuration = configuration
                    ?? new Dictionary<string, string>(StringComparer.Ordinal),
            });
        if (deferredReconciliation is not null)
        {
            deferredReconciliation.Inner = new ReconciliationWorkflow(
                fixture.Host.Host, workspace, new TestHttpFetcher(http));
        }
        return fixture;
    }

    /// <summary>Seeds and selects an account from the official provider whose provider
    /// advertises the official Java session capability (ownership proof) and the generic
    /// game-session capability. A test can omit the stored credential to exercise the health
    /// sign-in-required state.</summary>
    public async Task<Account> SelectOfficialAccountAsync(
        string username = "Alex",
        bool withCredential = true)
    {
        var profileId = Guid.NewGuid().ToString();
        string? credentialHandle = null;
        if (withCredential)
        {
            var handle = await Accounts.Vault.StoreAsync(AccountCredentialCodec.Serialize(
                new AccountCredential { AccessToken = $"token-{username}" }));
            credentialHandle = handle.Value;
        }
        var account = new Account
        {
            Id = $"official:{username.ToLowerInvariant()}",
            Provider = "official",
            Username = username,
            ProfileId = profileId,
            Profiles = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["minecraft:java"] = profileId,
            },
            CredentialHandle = credentialHandle,
        };
        await Accounts.Repository.SaveAsync(account);
        await Accounts.Repository.SelectAsync(account.Id, "minecraft");
        return account;
    }

    /// <summary>Seeds and selects an account from an alternative provider that advertises only the
    /// generic Minecraft game-session capability, never the official ownership proof.</summary>
    public async Task<Account> SelectAlternativeSessionAccountAsync(string username = "AltPlayer")
    {
        var profileId = Guid.NewGuid().ToString();
        var handle = await Accounts.Vault.StoreAsync(AccountCredentialCodec.Serialize(
            new AccountCredential { AccessToken = $"alternate-token-{username}" }));
        var account = new Account
        {
            Id = $"alternate:{username.ToLowerInvariant()}",
            Provider = "alternate",
            Username = username,
            ProfileId = profileId,
            CredentialHandle = handle.Value,
        };
        await Accounts.Repository.SaveAsync(account);
        await Accounts.Repository.SelectAsync(account.Id, "minecraft");
        return account;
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

    /// <summary>Creates an instance through the real command and returns its canonical id.</summary>
    public async Task<string> CreateInstanceAsync(
        string name,
        string version = "1.20.1",
        string? loader = null,
        string? loaderVersion = null,
        string? group = null,
        string? notes = null)
    {
        var args = new List<string>
        {
            "minecraft", "instance", "create", name, "--game-version", version,
        };
        if (loader is not null)
        {
            args.Add("--loader");
            args.Add(loader);
            args.Add("--loader-version");
            args.Add(loaderVersion
                ?? throw new ArgumentException("a loader needs a version", nameof(loaderVersion)));
        }
        if (group is not null)
        {
            args.Add("--group");
            args.Add(group);
        }
        if (notes is not null)
        {
            args.Add("--notes");
            args.Add(notes);
        }
        await Ok([.. args]);
        return MinecraftInstanceRules.Canonicalize(name, nameof(name));
    }

    /// <summary>
    /// The materialized storage root of one instance. The command surface deliberately exposes no
    /// physical path, so tests use the stable launcher-owned layout the descriptor names. The module
    /// host wraps the raw store in its migration-aware component store, which is why a test must not
    /// read the instance descriptor directly through <see cref="ModuleTestHost.Store"/>.
    /// </summary>
    public string StorageRoot(string instanceId) =>
        Path.Combine(Workspace.World, "eco.minecraft", "instance", instanceId);

    /// <summary>Creates a disposable test execution context for the module's internal seams.</summary>
    public IExecutionContext Context() => new TestContext(Prompt);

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

    private sealed class TestAccountProvider(
        string id,
        string userType,
        string displayName,
        IReadOnlyCollection<string> capabilities) : IAccountProvider, IAccountSessionProvider
    {
        public string Id { get; } = id;

        public string DisplayName { get; } = displayName;

        public IReadOnlyCollection<string> Capabilities { get; } = capabilities;

        public Task<AccountLoginResult> LoginAsync(
            AccountLoginRequest request,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AccountLoginResult> RefreshAsync(
            Account account,
            AccountCredential current,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AccountSessionResult> CreateSessionAsync(
            Account account,
            string accessToken,
            AccountSessionRequest request,
            CancellationToken ct = default)
        {
            if (!string.Equals(
                    request.Capability,
                    MinecraftLaunch.SessionCapability,
                    StringComparison.Ordinal))
            {
                throw new AccountProviderException(
                    "capability-unavailable",
                    $"{Id} does not derive '{request.Capability}' material.");
            }
            return Task.FromResult(new AccountSessionResult(
            [
                new AccountSessionValue("username", account.Username, Secret: false),
                new AccountSessionValue(
                    "uuid", account.ProfileId ?? throw new InvalidOperationException(
                        "Missing test profile id."), Secret: false),
                new AccountSessionValue("user-type", userType, Secret: false),
                new AccountSessionValue("access-token", accessToken),
            ]));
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

    /// <summary>A workflow proxy the module receives before the real host
    /// exists; the fixture binds it to a real <see cref="ReconciliationWorkflow"/> over the test
    /// HTTP handler as soon as the host is up.</summary>
    private sealed class DeferredReconciliation : IReconciliationWorkflow
    {
        private IReconciliationWorkflow? _inner;

        public IReconciliationWorkflow Inner
        {
            set => _inner = value;
        }

        private IReconciliationWorkflow Target =>
            _inner ?? throw new InvalidOperationException("The test reconciliation is not bound.");

        public Task<ReconciliationPlan> PlanAsync(
            ReconciliationTarget target,
            CancellationToken ct = default) =>
            Target.PlanAsync(target, ct);

        public Task<ReconciliationApplyResult> InstallAsync(
            ReconciliationApplyRequest request,
            CancellationToken ct = default,
            IProgress<ReconcileProgress>? progress = null) =>
            Target.InstallAsync(request, ct, progress);

        public Task<ReconciliationApplyResult> RepairAsync(
            ReconciliationApplyRequest request,
            CancellationToken ct = default,
            IProgress<ReconcileProgress>? progress = null) =>
            Target.RepairAsync(request, ct, progress);

        public Task<ReconciliationApplyResult> StageOverridesAsync(
            ReconciliationTarget target,
            string archivePath,
            IReadOnlyList<PlannedStep> steps,
            CancellationToken ct = default) =>
            Target.StageOverridesAsync(target, archivePath, steps, ct);

        public Task<ReconciliationInspection> InspectAsync(
            ReconciliationTarget target,
            CancellationToken ct = default) =>
            Target.InspectAsync(target, ct);
    }

    /// <summary>A fetcher that answers reconciliation downloads from the fixture's canned HTTP
    /// routes instead of the process network, so a CurseForge file resolution and its download can
    /// be proven end to end without leaving the test.</summary>
    private sealed class TestHttpFetcher : IFetcher
    {
        private readonly HttpClient _http;

        public TestHttpFetcher(TestHttpHandler handler) => _http = new HttpClient(handler);

        public string Kind => "net";

        public IFetcher Within(IReadOnlyList<string> consented) => this;

        public async Task FetchAsync(
            ICapability capability, Effect source, Stream sink, CancellationToken ct)
        {
            if (!string.Equals(source.Kind, Kind, StringComparison.Ordinal) || source.Write)
                throw new ArgumentException("Only a network read can be served by the test fetcher.");
            CapabilityGuard.DemandExact(capability, source);
            using var response = await _http.GetAsync(
                source.Target, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new IOException(
                    $"'{source.Target}' answered {(int)response.StatusCode} {response.ReasonPhrase}");
            }
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            await body.CopyToAsync(sink, ct);
        }
    }

    private sealed class TestContext(IPrompt prompt) : IExecutionContext
    {
        public PluginId Caller { get; } = new("re.module.minecraft.tests");

        public Microsoft.Extensions.Logging.ILogger Log { get; } = NullLogger.Instance;

        public IJobs Jobs { get; } = new UnavailableJobs();

        public IPrompt Prompt { get; } = prompt;

        public IServiceProvider Services { get; } = new NoServices();

        private sealed class NoServices : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }

        private sealed class UnavailableJobs : IJobs
        {
            public Task<T> RunAsync<T>(
                string title,
                Func<IJobContext, CancellationToken, Task<T>> work,
                CancellationToken ct = default) =>
                throw new NotSupportedException("No job host is available in this test context.");
        }
    }
}
