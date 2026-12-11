using FluentAssertions;
using Re.Accounts;
using Re.Eco.Hytale;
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
            var accounts = new HytaleAccounts(new FakeDirectory(account), null);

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
