using System.Net;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Re.Abi;
using Re.Eco.SS14;
using Re.Kernel.Contracts;
using Re.Module.Testing;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Eco.SS14.Tests;

public sealed class SS14LaunchTests
{
    [Fact]
    public async Task PlansAServerLaunchWithTheResolvedEngineAndContent()
    {
        var root = TestRoot.New();
        try
        {
            var fixture = await Fixture.CreateAsync(root);
            var plan = await fixture.Launch.PlanAsync(
                "ss14://play.example:1212", identity: null, allowDownload: true);
            plan.Kind.Should().Be(SS14LaunchKind.Server);
            plan.EngineArguments.Should().Contain("--launcher");
            plan.EngineArguments.Should().Contain("--ss14-address");
            plan.EngineArguments.Should().Contain("ss14://play.example");
            plan.Environment.Should().ContainKey("SS14_LAUNCHER_PATH");
            plan.Environment.Should().NotContainKey("ROBUST_AUTH_TOKEN");
            plan.Arguments.Should().NotBeEmpty();
            plan.Executable.Should().NotBeNullOrWhiteSpace();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AddsTheAuthPlaceholderWhenAnAccountIsSelected()
    {
        var root = TestRoot.New();
        try
        {
            var fixture = await Fixture.CreateAsync(root, withAccount: true);
            var plan = await fixture.Launch.PlanAsync(
                "ss14://play.example:1212", identity: null, allowDownload: true);
            plan.Environment["ROBUST_AUTH_TOKEN"].Should().Be(SS14Launch.AccessTokenPlaceholder);
            plan.Environment["ROBUST_AUTH_USERID"].Should().Be(fixture.UserId);
            plan.Environment["ROBUST_AUTH_PUBKEY"].Should().Be("server-public-key");
            plan.Environment.Should().ContainKey("ROBUST_AUTH_SERVER");
            plan.EngineArguments.Should().Contain("Player");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AnonymousIdentitySuppressesTheSelectedAccount()
    {
        var root = TestRoot.New();
        try
        {
            var fixture = await Fixture.CreateAsync(root, withAccount: true);
            var plan = await fixture.Launch.PlanAsync(
                "ss14://play.example:1212",
                identity: LaunchIdentity.Anonymous,
                allowDownload: true);
            plan.Environment.Should().NotContainKey("ROBUST_AUTH_TOKEN");
            plan.EngineArguments.Should().Contain(SS14Launch.AnonymousName);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RecordsAnonymousIdentityAndRedialReasonForTheHandoff()
    {
        var root = TestRoot.New();
        try
        {
            var fixture = await Fixture.CreateAsync(root, withAccount: true);
            fixture.Launch.SetRedialReason("following a friend");
            var plan = await fixture.Launch.PlanAsync(
                "ss14://play.example:1212",
                identity: LaunchIdentity.Anonymous,
                allowDownload: true);
            plan.Environment[SS14ClientHost.AnonymousVariable].Should().Be("1");
            plan.Environment.Should().NotContainKey(SS14ClientHost.AccountVariable);
            plan.Environment[SS14ClientHost.RedialReasonVariable]
                .Should().Be("following a friend");

            var next = await fixture.Launch.PlanAsync(
                "ss14://play.example:1212", identity: null, allowDownload: true);
            next.Environment.Should().NotContainKey(SS14ClientHost.RedialReasonVariable,
                "the reason belongs to one handoff, not every later plan");
            next.Environment[SS14ClientHost.AccountVariable].Should().Be(fixture.AccountId);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task StartsTheApprovedDescriptionWithoutPlanningAgain()
    {
        var root = TestRoot.New();
        try
        {
            var fixture = await Fixture.CreateAsync(root, withAccount: true);
            var approved = new LaunchDescription(
                "/bin/echo",
                ["--approved"],
                root,
                new Dictionary<string, string>(StringComparer.Ordinal),
                new Dictionary<string, SecretRef>(StringComparer.Ordinal),
                ProcessOwnership.Platform,
                "approved caveat")
            {
                Environment = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["APPROVED"] = "1",
                },
            };
            var starter = new RecordingStarter();
            var outcome = await fixture.Launch.StartAsync(
                new EntityRef(SS14Kinds.Server, "ss14://play.example:1212"),
                new LaunchRequest(LaunchIdentity.Default),
                approved,
                starter,
                CancellationToken.None);
            outcome.Started.Should().BeTrue();
            fixture.Http.Requests.Should().BeEmpty("start must not re-resolve the server or its build");
            starter.Spec.Should().NotBeNull();
            starter.Spec!.Executable.Should().Be("/bin/echo");
            starter.Spec.Arguments.Should().Equal("--approved");
            starter.Spec.Environment.Should().ContainKey("APPROVED");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class RecordingStarter : IProcessStarter
    {
        public ProcessSpec? Spec { get; private set; }

        public Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            Spec = spec;
            return Task.FromResult(new ProcessOutcome(
                true, true, 0, null, null, null, TimeSpan.Zero));
        }
    }

    private sealed class Fixture
    {
        public required SS14Launch Launch { get; init; }
        public required FakeHandler Http { get; init; }
        public required string UserId { get; init; }
        public required string AccountId { get; init; }

        public static async Task<Fixture> CreateAsync(string root, bool withAccount = false)
        {
            var data = Path.Combine(root, "ss14");
            Directory.CreateDirectory(Path.Combine(data, "engines"));
            var engine = Path.Combine(data, "engines", "298.0.0.zip");
            await File.WriteAllBytesAsync(engine, "fake engine"u8.ToArray());
            var hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(engine)));
            var install = new SS14EngineInstall(
                "298.0.0", engine, hash, new string('A', 128), DateTimeOffset.UtcNow)
            {
                Present = true,
                Bytes = new FileInfo(engine).Length,
            };
            await Re.GameKit.AtomicFile.WriteJsonAsync(
                Path.Combine(data, "engines", "298.0.0.json"), install);

            var files = new[]
            {
                ("Resources/Prototypes/test.yml", Encoding.UTF8.GetBytes("test")),
            };
            var server = new TestContentServer(files);
            var build = server.Build("298.0.0");
            var info = new SS14ServerInfo
            {
                Address = "ss14://play.example:1212",
                Name = "Play",
                Description = "Test",
                Build = build,
                Auth = new SS14ServerAuth
                {
                    Mode = SS14AuthMode.Optional,
                    PublicKey = "server-public-key",
                },
                Tags = ["lang:en"],
                Players = 3,
                SoftMaxPlayers = 10,
            };
            var status = new SS14ServerStatus
            {
                Name = "Play",
                Players = 3,
                SoftMaxPlayers = 10,
                Tags = ["lang:en"],
            };
            var resolverHandler = new FakeHandler(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/info")
                    return Task.FromResult(FakeHandler.Json(info));
                if (path == "/status")
                    return Task.FromResult(FakeHandler.Json(status));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });
            var resolver = new SS14ServerResolver(
                new HttpClient(resolverHandler),
                new SS14HubClient(new HttpClient(resolverHandler), new SS14HubOptions
                {
                    CacheDirectory = Path.Combine(data, "cache"),
                }));
            var content = new SS14ContentStore(server.Client(), new SS14ContentOptions
            {
                Root = data,
            });
            var engines = new SS14EngineCatalog(
                new HttpClient(new FakeHandler(_ => Task.FromResult(
                    new HttpResponseMessage(HttpStatusCode.NotFound)))),
                new SS14EngineOptions
                {
                    Root = data,
                    Rid = "linux-x64",
                    ManifestUrl = "https://test/manifest.json",
                    ModulesUrl = "https://test/modules.json",
                });
            var auth = new SS14AuthClient(new HttpClient(new FakeHandler(_ =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)))));
            SS14Accounts? accounts = null;
            var userId = Guid.NewGuid().ToString();
            var accountId = string.Empty;
            if (withAccount)
            {
                var stack = new TestAccounts();
                stack.Providers.Register(new SS14AccountProvider(auth));
                var account = await stack.Service.AddAsync("ss14", SS14AccountProvider.ToResult(
                    new SS14AuthSession(
                        "token", "Player", userId, DateTimeOffset.UtcNow.AddDays(10))));
                await stack.Repository.SelectAsync(account.Id, SS14Accounts.Consumer);
                accounts = new SS14Accounts(
                    stack.Repository, stack.Service, auth, stack.Service);
                accountId = account.Id;
            }
            var client = new SS14ClientHost(new SS14ClientOptions { Root = data });
            var game = new SS14Game(
                data, new SS14State(new InMemoryStore(), data), new SS14HubClient(
                    new HttpClient(resolverHandler), new SS14HubOptions
                    {
                        CacheDirectory = Path.Combine(data, "cache"),
                    }),
                resolver, engines, content, accounts, auth, client);
            return new Fixture
            {
                Launch = new SS14Launch(game),
                Http = resolverHandler,
                UserId = userId,
                AccountId = accountId,
            };
        }
    }
}
