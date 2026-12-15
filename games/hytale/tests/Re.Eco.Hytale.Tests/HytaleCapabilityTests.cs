using FluentAssertions;
using Re.Accounts;
using Re.Eco.Hytale;
using Re.Eco.Hytale.Tests.Accounts;
using Re.Module.Hytale;
using Re.Product;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleSaveGameTests
{
    [Fact]
    public async Task DeclaresTheInstanceSavesRoot()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var saves = new HytaleSaveGame(game);

            var sets = await saves.ListAsync();

            sets.Should().ContainSingle();
            var set = sets[0];
            set.GameId.Should().Be(HytaleGameStatus.EcosystemId);
            set.InstanceId.Should().Be(instance.Id);
            set.Roots.Should().ContainSingle();
            set.Roots[0].Id.Should().Be("saves");
            set.Roots[0].Path.Should().Be(
                Path.GetFullPath(HytaleLayout.Saves(instance.UserDataDirectory)));
            set.Facts["build"].Should().Be("72");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ReturnsNullForAnUnknownInstance()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = TestTree.Instance(root);
            var saves = new HytaleSaveGame(game);

            (await saves.GetAsync("missing")).Should().BeNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

public sealed class HytaleDiagnosticGameTests
{
    [Fact]
    public async Task FindsActableCausesAndRedactsTokens()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var logs = Path.Combine(instance.UserDataDirectory, "Logs");
            Directory.CreateDirectory(logs);
            File.WriteAllText(
                Path.Combine(logs, "client.log"),
                "boot\n"
                + "UnsupportedClassVersionError: class file version 69.0\n"
                + "SESSION EXPIRED: sign in again --session-token=super-secret-token\n");

            var diagnostics = new HytaleDiagnosticGame(game);
            var sources = await diagnostics.ListSourcesAsync(instance.Id);
            sources.Should().ContainSingle(source => source.Id == "latest-log");

            var report = await diagnostics.DiagnoseAsync(new DiagnosticRequest(instance.Id));

            report.Findings.Select(finding => finding.Code).Should().Contain(
            [
                "hytale.java.incompatible",
                "hytale.session.expired",
            ]);
            report.Findings.SelectMany(finding => finding.Evidence)
                .Select(evidence => evidence.Excerpt)
                .Should().NotContain(text => text.Contains("super-secret-token", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ReturnsAnEmptyReportWhenNoLogWasWritten()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var diagnostics = new HytaleDiagnosticGame(game);

            var report = await diagnostics.DiagnoseAsync(new DiagnosticRequest(instance.Id));

            report.Findings.Should().BeEmpty();
            report.Sources.Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RejectsAnUnknownSource()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var logs = Path.Combine(instance.UserDataDirectory, "Logs");
            Directory.CreateDirectory(logs);
            File.WriteAllText(Path.Combine(logs, "client.log"), "boot\n");
            var diagnostics = new HytaleDiagnosticGame(game);

            var act = () => diagnostics.DiagnoseAsync(
                new DiagnosticRequest(instance.Id, "missing"));

            var error = await act.Should().ThrowAsync<DiagnosticException>();
            error.Which.Code.Should().Be(DiagnosticErrorCodes.NoSource);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SupervisedLaunchOutputIsDeclaredAndAFailedExitIsReported()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var outputPath = Path.Combine(root, "launch-output.log");
            await File.WriteAllTextAsync(
                outputPath,
                "starting\nHytale crashed before writing its client log\n");
            var output = new LaunchSessionOutput(
                HytaleGameStatus.EcosystemId,
                instance.Id,
                "session-1",
                outputPath,
                ExitCode: 3,
                DateTimeOffset.UtcNow.AddMinutes(-1),
                DateTimeOffset.UtcNow);
            var diagnostics = new HytaleDiagnosticGame(
                game, new FakeLaunchOutputs(output));

            var sources = await diagnostics.ListSourcesAsync(instance.Id);
            var declared = sources.Should().ContainSingle(source =>
                source.Id == "launch-output").Subject;
            declared.Kind.Should().Be(DiagnosticSourceKinds.SessionOutput);
            declared.Path.Should().Be(Path.GetFullPath(outputPath));
            declared.DisplayName.Should().Be("Supervised launch output");

            var report = await diagnostics.DiagnoseAsync(new DiagnosticRequest(instance.Id));

            var finding = report.Findings.Should().ContainSingle(finding =>
                finding.Code == "hytale.launch.failed").Subject;
            finding.Severity.Should().Be(DiagnosticSeverities.Error);
            finding.Next.Should().Be("rl hytale play");
            finding.Detail.Should().Contain("exit code 3")
                .And.Contain("Hytale crashed before writing its client log");
            finding.Evidence.Should().ContainSingle().Which.SourceId.Should()
                .Be("launch-output");
            report.Sources.Should().Contain(source => source.Id == "launch-output");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MissingLaunchOutputFileStillReportsTheExitCode()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var output = new LaunchSessionOutput(
                HytaleGameStatus.EcosystemId,
                instance.Id,
                "session-1",
                Path.Combine(root, "missing-launch-output.log"),
                ExitCode: 5,
                DateTimeOffset.UtcNow.AddMinutes(-1),
                DateTimeOffset.UtcNow,
                Error: "capture stream closed");
            var diagnostics = new HytaleDiagnosticGame(
                game, new FakeLaunchOutputs(output));

            var sources = await diagnostics.ListSourcesAsync(instance.Id);
            sources.Should().NotContain(source => source.Id == "launch-output",
                "a missing file must not be declared as a readable path");

            var report = await diagnostics.DiagnoseAsync(new DiagnosticRequest(instance.Id));
            var finding = report.Findings.Should().ContainSingle(finding =>
                finding.Code == "hytale.launch.failed").Subject;
            finding.Detail.Should().Contain("exit code 5");
            finding.Evidence.Should().BeEmpty();
            report.Sources.Should().NotContain(source => source.Id == "launch-output");

            var filtered = await diagnostics.DiagnoseAsync(
                new DiagnosticRequest(instance.Id, "launch-output"));
            filtered.Findings.Should().Contain(finding =>
                finding.Code == "hytale.launch.failed");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task NullLaunchOutputsKeepTheOldSources()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var logs = Path.Combine(instance.UserDataDirectory, "Logs");
            Directory.CreateDirectory(logs);
            await File.WriteAllTextAsync(Path.Combine(logs, "client.log"), "boot\n");
            var diagnostics = new HytaleDiagnosticGame(
                game, new FakeLaunchOutputs(null));

            var sources = await diagnostics.ListSourcesAsync(instance.Id);

            sources.Should().ContainSingle().Which.Id.Should().Be("latest-log");
            var report = await diagnostics.DiagnoseAsync(new DiagnosticRequest(instance.Id));
            report.Findings.Should().NotContain(finding =>
                finding.Code == "hytale.launch.failed");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FakeLaunchOutputs(LaunchSessionOutput? output)
        : ILaunchSessionOutputs
    {
        public Task<LaunchSessionOutput?> LatestAsync(
            string gameId,
            string? instanceId = null,
            CancellationToken ct = default) =>
            Task.FromResult(output);
    }
}

public sealed class HytaleDoctorProbeTests
{
    [Fact]
    public async Task SelectedOnlineAccountSuppressesTheMissingProfileWarning()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, _) = TestTree.Instance(root);
            await state.RemoveProfileAsync("Player");
            var account = new Account
            {
                Id = "hytale:player",
                Provider = "hytale",
                Username = "Player",
            };
            var accounts = new HytaleAccounts(
                new FakeDirectory(account),
                new CapabilitySessionBroker(
                    (_, capability) => capability == HytaleAccounts.Capability));

            var findings = await new HytaleDoctorProbe(game, accounts).InspectAsync();

            findings.Should().NotContain(finding =>
                finding.Code == HytaleDoctorProbe.ProfileMissing);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FakeDirectory(Account account) : IAccountDirectory
    {
        public Task<Account?> GetAsync(string accountId, CancellationToken ct = default) =>
            Task.FromResult<Account?>(accountId == account.Id ? account : null);

        public Task<Account?> ResolveAsync(string reference, CancellationToken ct = default) =>
            Task.FromResult<Account?>(reference == account.Id ? account : null);

        public Task<IReadOnlyList<Account>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Account>>([account]);

        public Task<Account?> GetSelectedAsync(
            string consumerId = "default",
            CancellationToken ct = default) => Task.FromResult<Account?>(account);

        public Task SelectAsync(
            string accountId,
            string consumerId = "default",
            CancellationToken ct = default) => Task.CompletedTask;

        public Task<AccountBinding?> GetBindingAsync(
            string consumerId,
            CancellationToken ct = default) => Task.FromResult<AccountBinding?>(null);

        public Task<IReadOnlyList<AccountBinding>> ListBindingsAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AccountBinding>>([]);
    }
}

public sealed class HytaleWorldTests
{
    [Fact]
    public async Task MetadataAndCountDoNotMeasureTheSaveTree()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var world = Path.Combine(
                HytaleLayout.Saves(instance.UserDataDirectory), "First World");
            Directory.CreateDirectory(world);
            File.WriteAllText(Path.Combine(world, "level.json"), "{}");
            var worlds = new HytaleWorlds(game);

            worlds.Count(instance).Should().Be(1);
            var metadata = worlds.ListMetadata(instance).Should().ContainSingle().Subject;
            metadata.Name.Should().Be("First World");
            metadata.SizeBytes.Should().BeNull("status must not walk the save tree");
            var full = worlds.List(instance).Should().ContainSingle().Subject;
            full.SizeBytes.Should().Be(2);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ListsPreviewAndSizeWithoutChangingTheSave()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var world = Path.Combine(
                HytaleLayout.Saves(instance.UserDataDirectory), "First World");
            Directory.CreateDirectory(world);
            File.WriteAllBytes(Path.Combine(world, "preview.png"), [1, 2, 3, 4]);
            File.WriteAllText(Path.Combine(world, "level.json"), "{}");

            var worlds = await new HytaleWorlds(game).ListAsync(instance.Id);

            var listed = worlds.Should().ContainSingle().Subject;
            listed.Name.Should().Be("First World");
            listed.PreviewPath.Should().Be(Path.Combine(world, "preview.png"));
            listed.SizeBytes.Should().Be(6);
            File.Exists(Path.Combine(world, "level.json")).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

public sealed class HytaleDeploymentCapabilityTests
{
    [Fact]
    public void TheGameStatusPublishesDeploymentOnTheSameContribution()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = TestTree.Instance(root);
            IContentDeployment deployment = new HytaleGameStatus(game);
            deployment.GameId.Should().Be(HytaleGameStatus.EcosystemId);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}


/// <summary>The status card exposes provider-neutral account health facts without refreshing or
/// revealing a credential, and says nothing when no account is selected.</summary>
public sealed class HytaleAccountHealthFactsTests
{
    private static readonly DateTimeOffset Expiry =
        new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task FreshAccountHealthBecomesStatusFacts()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = TestTree.Instance(root);
            var account = AccountTestData.Hytale() with { ExpiryUtc = Expiry };
            var broker = new FakeBroker(new AccountHealth(
                AccountHealthStates.Fresh, Expiry, CanRefresh: true));
            var status = await new HytaleGameStatus(
                game, accounts: new HytaleAccounts(DirectoryFor(account), broker))
                .InspectAsync();

            status.SelectedAccountId.Should().Be(account.Id);
            status.Facts["accountHealth"].Should().Be(AccountHealthStates.Fresh);
            status.Facts["accountExpiry"].Should().Be(Expiry.ToString("O"));
            status.Facts["accountRefreshable"].Should().Be("true");
            status.Facts.Should().NotContainKey("accountNext");
            broker.Capability.Should().Be(HytaleAccounts.Capability);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExpiredOrMissingSignInHealthCarriesItsNextCommand()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = TestTree.Instance(root);
            foreach (var state in new[]
                     {
                         AccountHealthStates.Expired,
                         AccountHealthStates.NeedsSignIn,
                     })
            {
                var account = AccountTestData.Hytale();
                var broker = new FakeBroker(new AccountHealth(
                    state,
                    Expiry,
                    CanRefresh: false,
                    Next: "rl account login hytale"));
                var status = await new HytaleGameStatus(
                    game, accounts: new HytaleAccounts(DirectoryFor(account), broker))
                    .InspectAsync();

                status.Facts["accountHealth"].Should().Be(state);
                status.Facts["accountRefreshable"].Should().Be("false");
                status.Facts["accountNext"].Should().Be("rl account login hytale");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task NoSelectedAccountAddsNoHealthFacts()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = TestTree.Instance(root);
            var empty = new FakeAccountDirectory();
            var broker = new FakeBroker(new AccountHealth(
                AccountHealthStates.Fresh, null, CanRefresh: true));
            var status = await new HytaleGameStatus(
                game, accounts: new HytaleAccounts(empty, broker)).InspectAsync();

            status.SelectedAccountId.Should().BeNull();
            status.Facts.Keys.Should().NotContain(key => key.StartsWith("account", StringComparison.Ordinal));
            broker.Capability.Should().BeNull("health is not queried without an account");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static FakeAccountDirectory DirectoryFor(Account account)
    {
        var directory = new FakeAccountDirectory { ConsumerBinding = account };
        directory.Accounts.Add(account);
        return directory;
    }

    private sealed class FakeBroker(AccountHealth health) : IAccountSessionBroker
    {
        public string? Capability { get; private set; }

        public AccountHealth GetHealth(Account account, string? capability = null)
        {
            Capability = capability;
            return health;
        }

        public Task<AccountSession> AcquireAsync(
            Account account,
            IReadOnlyCollection<string> capabilities,
            CancellationToken ct = default) => throw new NotSupportedException();

        public bool Supports(Account account, string capability) =>
            capability == HytaleAccounts.Capability;

        public Task<string> ReadAccessTokenAsync(
            AccountSession session, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AccountSessionLease> AcquireMaterialAsync(
            Account account,
            string capability,
            IReadOnlyDictionary<string, string>? parameters = null,
            CancellationToken ct = default) => throw new NotSupportedException();
    }
}
