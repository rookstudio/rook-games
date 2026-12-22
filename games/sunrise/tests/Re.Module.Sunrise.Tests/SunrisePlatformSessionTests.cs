using System.Text.Json;
using FluentAssertions;
using Re.Accounts;
using Re.Module.Testing;

namespace Re.Module.Sunrise.Tests;

/// <summary>The platform session adapter delegates read-once session projection to the host: it
/// reserves a path for the preview, materializes the host file with the exact account/capability
/// material contract at launch, and falls back to the legacy path when no host projection exists.</summary>
public sealed class SunrisePlatformSessionTests
{
    [Fact]
    public async Task HostProjectionReservesAndMaterializesTheExactSessionContract()
    {
        using var fixture = await AccountFixture.CreateAsync();
        var recording = new RecordingProjection(
            new AccountSessionFileProjection(fixture.Accounts.Service, fixture.SessionDirectory));
        var sessions = new SunrisePlatformSessions(
            fixture.Accounts.Repository, fixture.Accounts.Service, recording);

        var reservation = await sessions.ReserveSessionFileAsync(CancellationToken.None);

        reservation.Should().NotBeNull();
        reservation!.Path.Should().Be(recording.ReservedPath);
        File.Exists(reservation.Path).Should().BeFalse("a reservation only names a future path");
        var reserve = recording.Reserves.Should().ContainSingle().Subject;
        reserve.Account.Id.Should().Be(fixture.Account.Id);
        reserve.Request.Capability.Should().Be("minecraft:java-session");
        reserve.Request.Fields.Select(field => (
                field.MaterialName,
                field.PropertyName,
                field.Required,
                field.Kind))
            .Should().Equal(
                ("username", "name", true, AccountSessionFieldKind.Text),
                ("uuid", "uuid", true, AccountSessionFieldKind.Uuid),
                ("user-type", "user_type", true, AccountSessionFieldKind.SafeToken),
                ("access-token", "access_token", true, AccountSessionFieldKind.Text),
                ("xuid", "xuid", false, AccountSessionFieldKind.Text));

        var lease = await sessions.MaterializeSessionFileAsync(
            reservation.Path, CancellationToken.None);

        lease.Should().NotBeNull();
        lease!.Path.Should().Be(reservation.Path);
        File.Exists(lease.Path).Should().BeTrue();
        var materialize = recording.Materializations.Should().ContainSingle().Subject;
        materialize.Account.Id.Should().Be(fixture.Account.Id);
        materialize.Reservation.Path.Should().Be(reservation.Path);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(lease.Path));
        document.RootElement.GetProperty("name").GetString()
            .Should().Be("Alex");
        document.RootElement.GetProperty("uuid").GetString()
            .Should().Be("069a79f4-44e9-4726-a5be-fca90e38aaf5");
        document.RootElement.GetProperty("user_type").GetString()
            .Should().Be("msa");
        document.RootElement.GetProperty("access_token").GetString()
            .Should().Be("sunrise-access-token");
        document.RootElement.GetProperty("xuid").GetString()
            .Should().Be("2535412345678901");

        await lease.DisposeAsync();

        File.Exists(reservation.Path).Should().BeFalse(
            "disposing the leased session file removes it from the host");
    }

    [Fact]
    public async Task SelectedForCapabilityFallbackWorksWithoutAMinecraftSelection()
    {
        using var fixture = await AccountFixture.CreateAsync(selectSunrise: false);
        (await fixture.Accounts.Repository.GetSelectedAsync("sunrise", CancellationToken.None))
            .Should().BeNull();
        (await fixture.Accounts.Repository.GetSelectedAsync("minecraft", CancellationToken.None))
            .Should().BeNull();
        (await fixture.Accounts.Repository.GetSelectedAsync("default", CancellationToken.None))
            .Should().BeNull();
        var broker = new CapabilitySelectionBroker(
            fixture.Accounts.Service, fixture.Account);
        var sessions = new SunrisePlatformSessions(fixture.Accounts.Repository, broker);

        (await sessions.CanProvideAsync(CancellationToken.None)).Should().BeTrue();
        var selected = await sessions.SelectedAccountAsync(CancellationToken.None);

        selected.Should().NotBeNull();
        selected!.Id.Should().Be(fixture.Account.Id);
        selected.Username.Should().Be("Alex");
        broker.Selections.Should().NotBeEmpty().And.OnlyContain(call =>
            call.Capability == "minecraft:java-session" && call.Consumer == "sunrise");
    }

    [Fact]
    public async Task WithoutHostProjectionReserveAndMaterializeReturnNull()
    {
        using var fixture = await AccountFixture.CreateAsync();
        var sessions = new SunrisePlatformSessions(
            fixture.Accounts.Repository, fixture.Accounts.Service);

        (await sessions.ReserveSessionFileAsync(CancellationToken.None)).Should().BeNull();
        (await sessions.MaterializeSessionFileAsync(
            Path.Combine(fixture.Root, "session.json"),
            CancellationToken.None)).Should().BeNull();
    }

    private sealed class RecordingProjection(IAccountSessionFileProjection inner)
        : IAccountSessionFileProjection
    {
        public string ReservedPath => Reserves.Single().Path;

        public List<(Account Account, AccountSessionFileRequest Request, string Path)> Reserves { get; } =
            [];

        public List<(
            Account Account,
            AccountSessionFileReservation Reservation)> Materializations { get; } = [];

        public async Task<AccountSessionFileReservation> ReserveAsync(
            Account account,
            AccountSessionFileRequest request,
            CancellationToken ct = default)
        {
            var reservation = await inner.ReserveAsync(account, request, ct).ConfigureAwait(false);
            Reserves.Add((account, request, reservation.Path));
            return reservation;
        }

        public async Task<AccountSessionFileLease> MaterializeAsync(
            Account account,
            AccountSessionFileReservation reservation,
            CancellationToken ct = default)
        {
            Materializations.Add((account, reservation));
            return await inner.MaterializeAsync(account, reservation, ct).ConfigureAwait(false);
        }

        public Task ReleaseAsync(
            AccountSessionFileReservation reservation,
            CancellationToken ct = default) =>
            inner.ReleaseAsync(reservation, ct);
    }

    private sealed class CapabilitySelectionBroker(
        IAccountSessionBroker inner,
        Account capable) : IAccountSessionBroker
    {
        public List<(string Capability, string? Consumer)> Selections { get; } = [];

        public Task<AccountSession> AcquireAsync(
            Account account,
            IReadOnlyCollection<string> capabilities,
            CancellationToken ct = default) =>
            inner.AcquireAsync(account, capabilities, ct);

        public bool Supports(Account account, string capability) =>
            inner.Supports(account, capability);

        public Task<Account?> GetSelectedForCapabilityAsync(
            string capability,
            string? preferredConsumerId = null,
            CancellationToken ct = default)
        {
            Selections.Add((capability, preferredConsumerId));
            return Task.FromResult<Account?>(
                string.Equals(capability, "minecraft:java-session", StringComparison.Ordinal)
                    ? capable
                    : null);
        }

        public Task<string> ReadAccessTokenAsync(
            AccountSession session,
            CancellationToken ct = default) =>
            inner.ReadAccessTokenAsync(session, ct);

        public Task<AccountSessionLease> AcquireMaterialAsync(
            Account account,
            string capability,
            IReadOnlyDictionary<string, string>? parameters = null,
            CancellationToken ct = default) =>
            inner.AcquireMaterialAsync(account, capability, parameters, ct);

        public AccountHealth GetHealth(Account account, string? capability = null) =>
            inner.GetHealth(account, capability);
    }

    private sealed class AccountFixture : IDisposable
    {
        private AccountFixture(
            string root,
            string sessionDirectory,
            TestAccounts accounts,
            Account account)
        {
            Root = root;
            SessionDirectory = sessionDirectory;
            Accounts = accounts;
            Account = account;
        }

        public string Root { get; }

        public string SessionDirectory { get; }

        public TestAccounts Accounts { get; }

        public Account Account { get; }

        public static async Task<AccountFixture> CreateAsync(bool selectSunrise = true)
        {
            var root = Path.Combine(
                Path.GetTempPath(), $"re-sunrise-platform-sessions-{Guid.NewGuid():n}");
            var sessionDirectory = Path.Combine(root, "sessions");
            Directory.CreateDirectory(root);
            var accounts = new TestAccounts();
            accounts.Providers.Register(new SunriseAccountProvider());
            var handle = await accounts.Vault.StoreAsync(AccountCredentialCodec.Serialize(
                new AccountCredential { AccessToken = "sunrise-access-token" }));
            var account = new Account
            {
                Id = "official:sunrise",
                Provider = "official",
                Username = "Alex",
                ProfileId = "069a79f4-44e9-4726-a5be-fca90e38aaf5",
                CredentialHandle = handle.Value,
            };
            await accounts.Repository.SaveAsync(account);
            if (selectSunrise)
                await accounts.Repository.SelectAsync(account.Id, "sunrise");
            return new AccountFixture(root, sessionDirectory, accounts, account);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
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
                new AccountSessionValue("uuid", account.ProfileId!, Secret: false),
                new AccountSessionValue("user-type", "msa", Secret: false),
                new AccountSessionValue("access-token", accessToken),
                new AccountSessionValue("xuid", "2535412345678901", Secret: false),
            ]));
        }
    }
}
