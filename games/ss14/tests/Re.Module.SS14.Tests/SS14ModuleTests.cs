using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Re.Accounts;
using Re.Abi;
using Re.Eco.SS14;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Platform;
using Re.Platform.Local;
using Re.Product;
using Re.Testing;

namespace Re.Module.SS14.Tests;

public sealed class SS14ModuleTests
{
    /// <summary>The routes the assembly declares. The test derives them from
    /// <see cref="CommandAttribute"/> so the scanner, not a hand list, owns the surface.</summary>
    private static IReadOnlyList<string> DeclaredRoutes() =>
    [
        .. typeof(ISS14Operations).Assembly.GetTypes()
            .Select(type => type.GetCustomAttribute<CommandAttribute>())
            .Where(attribute => attribute is not null)
            .Select(attribute => attribute!.Id)
            .OrderBy(route => route, StringComparer.Ordinal),
    ];

    [Fact]
    public void ConformancePassesAndEveryCommandIsDeclared()
    {
        var root = TestRoot.New();
        try
        {
            var report = ModuleConformance.Inspect(
                new SS14Module(), Services(root), ModuleKind.Game);
            report.IsValid.Should().BeTrue(
                string.Join("; ", report.Issues.Select(issue => issue.Message)));
            report.Commands.Select(type => type.GetCustomAttributes(typeof(CommandAttribute), false)
                    .Cast<CommandAttribute>().Single().Id)
                .Should().Contain([
                    "re.product/ss14.status",
                    "re.product/ss14.servers",
                    "re.product/ss14.play",
                    "re.product/ss14.bundle",
                    "re.product/ss14.redial",
                    "re.product/ss14.account.add",
                    "re.product/ss14.content.clean",
                ]);
            report.AccountProviders.Should().BeEmpty(
                "the SS14 provider is a host-trusted package component, not a guest game contribution");
            report.ShareGames.Should().ContainSingle().Which.Should().Be("eco:ss14");
            new SS14Module().Groups.Should().ContainSingle().Which.Name.Should().Be("ss14");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task BackupClaimsLocalConfigurationAndExcludesGeneratedRoots()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();
        var cache = Path.Combine(fixture.Root, "cache");
        Directory.CreateDirectory(cache);
        File.WriteAllText(Path.Combine(fixture.Root, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(cache, "hub.json"), "{}");

        var backup = fixture.Host.Games.Should().ContainSingle().Subject
            .Should().BeAssignableTo<IBackupGame>().Subject;
        var set = (await backup.DescribeBackupAsync()).Should().ContainSingle().Subject;

        set.Root.Should().Be(fixture.Root);
        set.Items.Should().Contain(item =>
            item.SourcePath == Path.Combine(fixture.Root, "settings.json")
            && item.Class == BackupContentClass.LocalContent);
        set.Items.Should().Contain(item =>
            item.SourcePath == cache && item.Class == BackupContentClass.Excluded);
    }

    [Fact]
    public async Task CommandSurfaceMatchesTheExactRoutesAndPayloadTypes()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();

        var declared = DeclaredRoutes();
        fixture.Host.Commands.Should().OnlyHaveUniqueItems(command => command.Route);
        fixture.Host.Commands.Select(command => command.Route)
            .Should().BeEquivalentTo(declared, "every attributed route is scanned exactly once");
        fixture.Host.Commands.Should().HaveCount(declared.Count);
        fixture.Host.DaemonKinds.Should().BeEmpty(
            "the module registers no daemon submit handlers");

        var payloadTypes = fixture.Host.Commands.ToDictionary(
            command => command.Route,
            command => command.Declaration.PayloadType,
            StringComparer.Ordinal);
        payloadTypes["re.product/ss14.status"].Should().Be("SS14StatusView");
        payloadTypes["re.product/ss14.servers"].Should().Be("SS14ServerList");
        payloadTypes["re.product/ss14.server"].Should().Be("SS14ServerDetail");
        payloadTypes["re.product/ss14.play"].Should().Be("SS14PlayView");
        payloadTypes["re.product/ss14.bundle"].Should().Be("SS14BundleView");
        payloadTypes["re.product/ss14.redial"].Should().Be("SS14RedialView");
        payloadTypes["re.product/ss14.account.list"].Should().Be("SS14AccountList");
        payloadTypes["re.product/ss14.engine.install"].Should().Be("SS14EngineRow");
        payloadTypes["re.product/ss14.content.clean"].Should().Be("SS14ContentCleanView");
        payloadTypes["re.product/ss14.doctor"].Should().Be("SS14DoctorView");
    }

    [Fact]
    public async Task StatusAndOfflineManagementWorkThroughTheRealDispatcher()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();

        var status = await fixture.Ok("--json", "ss14", "status");
        var payload = SS14ModuleFixture.Payload(status.StandardOutput);
        payload.GetProperty("accountsAvailable").GetBoolean().Should().BeFalse();
        payload.GetProperty("engines").GetArrayLength().Should().Be(0);
        payload.GetProperty("next").GetString().Should().Contain("accounts");

        var hub = await fixture.Ok(
            "--json", "ss14", "hub", "add", "Community", "https://hub.example/api/");
        SS14ModuleFixture.Payload(hub.StandardOutput).GetProperty("id").GetString()
            .Should().Be("community");

        var hubs = await fixture.Ok("--json", "ss14", "hub", "list");
        SS14ModuleFixture.Payload(hubs.StandardOutput).GetProperty("hubs").GetArrayLength()
            .Should().Be(2);

        var favorite = await fixture.Ok(
            "--json", "ss14", "favorite", "add", "ss14://play.example:1212", "--name", "Play");
        favorite.Succeeded.Should().BeTrue();
        var favorites = await fixture.Ok(
            "--json", "ss14", "servers", "--favorites", "--offline");
        SS14ModuleFixture.Payload(favorites.StandardOutput)
            .GetProperty("servers").GetArrayLength().Should().Be(1);

        var settings = await fixture.Ok(
            "--json", "ss14", "settings", "--extra-args", "--cvar display.compat=false");
        SS14ModuleFixture.Payload(settings.StandardOutput)
            .GetProperty("extraArguments").GetString()
            .Should().Be("--cvar display.compat=false");

        var doctor = await fixture.Ok("--json", "ss14", "doctor");
        SS14ModuleFixture.Payload(doctor.StandardOutput)
            .GetProperty("findings").GetArrayLength().Should().BeGreaterThan(0);

        fixture.Http.Requests.Should().BeEmpty(
            "status, hubs, favorites and doctor are local reads");
    }

    [Fact]
    public async Task GameStatusDeclaresAccountsButNotAnInstanceModel()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();

        var game = fixture.Host.Games.Should().ContainSingle().Subject;
        game.Id.Should().Be("eco:ss14");
        var status = await game.InspectAsync();
        status.Capabilities.UsesAccounts.Should().BeTrue();
        status.Capabilities.ContributesInstances.Should().BeFalse();
        status.Capabilities.ManagesInstall.Should().BeTrue();
        status.Capabilities.CanLaunch.Should().BeTrue();
        status.Capabilities.SupervisesProcess.Should().BeTrue();
        status.Capabilities.ExternalStores.Should().BeEmpty();
        status.OwningStore.Should().BeNull();
        status.Source.Should().Be(GameCardSources.Module);
        status.Kind.Should().Be("game");
        status.ExternalIdentity.Should().BeNull();
        status.Instances.Should().BeEmpty();
        status.Targets.Should().ContainSingle()
            .Which.Kind.Should().Be(GameTargetKind.Global);
        status.Targets.Single().HasCapability(GameTargetCapabilities.Share).Should().BeTrue();
        status.Targets.Single().HasCapability(GameTargetCapabilities.Backup).Should().BeTrue();
        status.Targets.Single().Facts.Should().NotContainKey("launch.kind");
        status.Targets.Single().Facts.Should().NotContainKey("launch.subject");
        status.Targets.Single().Rules.AllowsAutoApply.Should().BeFalse();
        status.SelectedIdentity.Should().BeNull();
        status.NextCommand.Should().NotBeNull();
        status.NextCommand!.Route.Should().Be("module registry install");
        status.NextCommand.Arguments.Should().Equal("accounts");
        status.Next.Should().Contain("accounts");
        status.Steps.Should().Contain(
            step => step.Label.Contains("account", StringComparison.OrdinalIgnoreCase));
        fixture.Host.ShareGames.Games.Should().ContainSingle().Which.GameId.Should().Be("eco:ss14");
        fixture.Host.AccountProviders.List().Should().BeEmpty(
            "the provider is registered by the host-trusted package component");
    }

    [Fact]
    public async Task GameStatusPublishesTheSelectedSharedAccountAsTypedIdentity()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { Accounts = true });
        var account = new Account
        {
            Id = "ss14-player",
            Provider = SS14Accounts.ProviderId,
            Username = "Player",
        };
        await fixture.Accounts!.Repository.SaveAsync(account);
        await fixture.Accounts.Repository.SelectAsync(account.Id, SS14Accounts.Consumer);

        var game = fixture.Host.Games.Should().ContainSingle().Subject;
        var status = await game.InspectAsync();

        status.SelectedAccountId.Should().Be(account.Id);
        status.SelectedIdentity.Should().NotBeNull();
        status.SelectedIdentity!.Kind.Should().Be(LauncherIdentityKinds.Account);
        status.SelectedIdentity.Id.Should().Be(account.Id);
        status.SelectedIdentity.DisplayName.Should().Be("Player");
        status.NextCommand.Should().NotBeNull();
        status.NextCommand!.Route.Should().Be("ss14 servers");
        status.NextCommand.Arguments.Should().BeEmpty();
        status.Next.Should().Be("rl ss14 servers");
    }

    [Fact]
    public async Task GameStatusPublishesFreshAccountHealthFacts()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { Accounts = true });
        var expiry = DateTimeOffset.UtcNow.AddHours(1);
        await SeedSelectedAccountAsync(fixture, "fresh", expiry, credentialHandle: "cred-1");

        var status = await fixture.Host.Games.Should().ContainSingle().Subject.InspectAsync();

        status.Facts["accountHealth"].Should().Be(AccountHealthStates.Fresh);
        status.Facts["accountRefreshable"].Should().Be("yes");
        status.Facts["accountExpiry"].Should().Be(expiry.ToString("O"));
        status.Facts.Should().NotContainKey("accountNext");
    }

    [Fact]
    public async Task GameStatusPublishesNeedsSignInAccountHealthFacts()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { Accounts = true });
        await SeedSelectedAccountAsync(fixture, "signin", expiry: null, credentialHandle: null);

        var status = await fixture.Host.Games.Should().ContainSingle().Subject.InspectAsync();

        status.Facts["accountHealth"].Should().Be(AccountHealthStates.NeedsSignIn);
        status.Facts["accountRefreshable"].Should().Be("no");
        status.Facts["accountNext"].Should().Be("rl account login ss14");
    }

    [Fact]
    public async Task GameStatusPublishesExpiredAccountHealthFromTheBroker()
    {
        var expiry = DateTimeOffset.UtcNow.AddMinutes(-5);
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with
            {
                Accounts = true,
                Health = (_, capability) =>
                    capability == SS14Accounts.Capability
                        ? new AccountHealth(AccountHealthStates.Expired, expiry, CanRefresh: true)
                        : new AccountHealth(AccountHealthStates.Fresh, expiry, CanRefresh: false),
            });
        await SeedSelectedAccountAsync(fixture, "expired", expiry, credentialHandle: "cred-1");

        var status = await fixture.Host.Games.Should().ContainSingle().Subject.InspectAsync();

        status.Facts["accountHealth"].Should().Be(AccountHealthStates.Expired);
        status.Facts["accountRefreshable"].Should().Be("yes");
        status.Facts["accountExpiry"].Should().Be(expiry.ToString("O"));
    }

    [Fact]
    public async Task GameStatusPublishesNoAccountHealthFactsWithoutASelectedAccount()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { Accounts = true });

        var status = await fixture.Host.Games.Should().ContainSingle().Subject.InspectAsync();

        status.SelectedAccountId.Should().BeNull();
        status.Facts.Should().NotContainKey("account");
        status.Facts.Should().NotContainKey("accountHealth");
        status.Facts.Should().NotContainKey("accountExpiry");
        status.Facts.Should().NotContainKey("accountRefreshable");
        status.Facts.Should().NotContainKey("accountNext");
    }

    private static async Task SeedSelectedAccountAsync(
        SS14ModuleFixture fixture,
        string name,
        DateTimeOffset? expiry,
        string? credentialHandle)
    {
        var account = new Account
        {
            Id = "ss14-" + name,
            Provider = SS14Accounts.ProviderId,
            Username = "Player",
            ExpiryUtc = expiry,
            CredentialHandle = credentialHandle,
        };
        await fixture.Accounts!.Repository.SaveAsync(account);
        await fixture.Accounts.Repository.SelectAsync(account.Id, SS14Accounts.Consumer);
    }

    [Fact]
    public async Task DoctorProbeReportsStableActionableCodes()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();

        var probe = fixture.Host.DoctorProbes.Should().ContainSingle().Subject;
        var findings = await probe.InspectAsync();
        findings.Select(finding => finding.Code).Should().BeEquivalentTo(
            [
                "ss14.account-missing",
                "ss14.engine-missing",
                "ss14.content-missing",
                "ss14.server-missing",
            ]);
        findings.Should().OnlyContain(finding => finding.Remediation != null);
    }

    [Fact]
    public async Task DurableStateUsesTheActivationStoreNotTheRegistrationStore()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(options =>
            options with { NonAtomicStore = true, NoDefaultHubs = true });

        await fixture.Ok("--json", "ss14", "hub", "add", "Activation", "https://hub.test/");

        var document = await fixture.Host.Store
            .GetAsync<SS14StateDocument>(new EntityRef("ss14.state", "root"));
        document.Should().NotBeNull();
        document!.Hubs.Should().ContainSingle().Which.Id.Should().Be("activation");
    }

    private static ModuleServices Services(string root)
    {
        var services = new ModuleServices();
        services.Provide<IStore>(new InMemoryStore());
        services.Provide(new HttpClient(new TestHttpHandler()));
        services.Provide(new ProductPaths(
            Path.Combine(root, "data"),
            Path.Combine(root, "config"),
            Path.Combine(root, "cache"),
            Path.Combine(root, "run")));
        services.Provide(new ModuleOptions(
            false,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal))
            .WithSettings(SS14ModuleFixture.Settings));
        return services;
    }

    private static class TestRoot
    {
        public static string New()
        {
            var root = Path.Combine(
                Path.GetTempPath(), "re-ss14-module-conformance", Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(root);
            return root;
        }
    }
}
