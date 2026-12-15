using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Kernel.Contracts;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Eco.Sunrise.Tests;

/// <summary>The second real ecosystem contributes exactly the verbs it can serve, describes its
/// instances without inventing Minecraft's settings and starts the launcher only through the
/// supplied process boundary.</summary>
public sealed class SunrisePluginTests
{
    [Fact]
    public async Task DeclaresOnlyTheVerbsItCanHonestlyServe()
    {
        var host = await TestHost.CreateBuilder()
            .AddPlugin(VocabularyPlugin.Id, new VocabularyPlugin(), TrustLevel.Trusted)
            .AddPlugin(SunrisePlugin.Id, new SunrisePlugin(new FakeLauncher()), TrustLevel.Signed)
            .BuildAsync();

        host.State(SunrisePlugin.Id).Should().Be(PluginState.Active);
        var kind = host.ExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds)
            .Contributions
            .Should().ContainSingle(item => item.Value.Kind == SunrisePlugin.Kind).Which.Value;
        kind.Aspects.Should().BeEquivalentTo(
            [Aspects.Presentable, Aspects.Launchable, Aspects.Snapshotable]);
        kind.DisplayName.Should().Be("Sunrise instance");
    }

    [Fact]
    public async Task DescribesTheInstanceSettingsAsReadOnlyData()
    {
        var settings = new SunriseSettings(new FakeLauncher());

        var fields = await settings.DescribeAsync(
            new EntityRef(SunrisePlugin.Kind, "demo"), CancellationToken.None);

        fields.Should().Contain(field => field.Name == "name" && field.Default == "Demo");
        fields.Should().Contain(field =>
            field.Name == "sunriseVersion" && field.Default == "Nightly 2026-11-01");
        fields.Should().Contain(field => field.Name == "selected" && field.Default == "false");
        fields.Should().OnlyContain(field => field.ReadOnly);
    }

    [Fact]
    public async Task DescribesTheStorageRootAndProtectsUserData()
    {
        var storage = new SunriseStorage(new FakeLauncher());

        var declaration = await storage.DescribeAsync(
            new EntityRef(SunrisePlugin.Kind, "demo"), CancellationToken.None);

        declaration.WritableRoots.Should().ContainSingle().Which.Target
            .Should().Be("/tmp/sunrise/instances/demo");
        declaration.SealedSubtrees.Should().Contain(seal =>
            seal.Prefix == "/tmp/sunrise/instances/demo/saves"
            && seal.Reason == "sunrise-user-saves"
            && seal.Custody == Custody.Borrowed);
        declaration.SealedSubtrees.Should().Contain(seal =>
            seal.Prefix == "/tmp/sunrise/instances/demo/sunrise-mods");
    }

    [Fact]
    public async Task StartsTheGameBinaryNotAnotherLauncher()
    {
        var home = Path.Combine(
            Path.GetTempPath(), $"re-sunrise-launch-{Guid.NewGuid():n}");
        Directory.CreateDirectory(home);
        try
        {
            var launcher = new FakeLauncher();
            launcher.Instances[1] = launcher.Instances[1] with { Home = home };
            var launch = new SunriseLaunch(
                launcher,
                new FakeGames(),
                new FakeSessions(new SunriseSession("Alex", "uuid-alex", "token", "msa")));
            var subject = new EntityRef(SunrisePlugin.Kind, "demo");

            var description = await launch.DescribeAsync(
                subject, new LaunchRequest(Identity: null), CancellationToken.None);
            description.Executable.Should().Be(
                "/games/sunrise/versions/v2026.11.01/sunrise-client");
            description.Arguments.Should().Equal(
                "--resources",
                "/games/sunrise/versions/v2026.11.01/.local/sunrise-client/26.3");
            description.WorkingArea.Should().Be(home);
            description.Caveat.Should().Contain("game binary directly");
            description.Environment["SUNRISE_HOME"].Should().Be(home);
            description.Environment["SUNRISE_SESSION_FILE"].Should().NotBeNullOrEmpty(
                "the preview names the read-once file the approved process will receive");

            var starter = new RecordingStarter();
            var outcome = await launch.StartAsync(
                subject,
                new LaunchRequest(Identity: null),
                description,
                starter,
                CancellationToken.None);

            outcome.Successful.Should().BeTrue();
            starter.Spec.Should().NotBeNull();
            starter.Spec!.Executable.Should().Be(description.Executable);
            starter.Spec.Arguments.Should().Equal(description.Arguments);
            starter.Spec.WaitForExit.Should().BeTrue();
            starter.Spec.Ownership.Should().Be(ProcessOwnership.Platform);
            starter.Spec.Environment["SUNRISE_SESSION_FILE"].Should().NotBeNullOrEmpty();
            starter.Spec.Environment["SUNRISE_HOME"].Should().Be(home);
            starter.Spec.Environment.Should().BeEquivalentTo(description.Environment,
                "StartAsync must run the environment the preview approved");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public async Task UsesTheSelectedPlatformMicrosoftSessionWithoutSunrisesAccount()
    {
        var home = Path.Combine(
            Path.GetTempPath(), $"re-sunrise-platform-{Guid.NewGuid():n}");
        Directory.CreateDirectory(home);
        try
        {
            var launcher = new FakeLauncher();
            launcher.Instances[1] = launcher.Instances[1] with { Home = home };
            launcher.Accounts = launcher.Accounts with { Owner = false };
            var sessions = new FakeSessions(new SunriseSession(
                "Alex", "069a79f4-44e9-4726-a5be-fca90e38aaf5", "minecraft-access-token",
                "provider-type"));
            var launch = new SunriseLaunch(launcher, new FakeGames(), sessions);
            var subject = new EntityRef(SunrisePlugin.Kind, "demo");

            var description = await launch.DescribeAsync(
                subject, new LaunchRequest(Identity: null), CancellationToken.None);
            var starter = new SessionCapturingStarter();
            var outcome = await launch.StartAsync(
                subject,
                new LaunchRequest(Identity: null),
                description,
                starter,
                CancellationToken.None);

            outcome.Successful.Should().BeTrue();
            using var session = JsonDocument.Parse(starter.SessionJson!);
            session.RootElement.GetProperty("name").GetString().Should().Be("Alex");
            session.RootElement.GetProperty("uuid").GetString()
                .Should().Be("069a79f4-44e9-4726-a5be-fca90e38aaf5");
            session.RootElement.GetProperty("access_token").GetString()
                .Should().Be("minecraft-access-token");
            session.RootElement.GetProperty("user_type").GetString().Should().Be("provider-type");
            if (!OperatingSystem.IsWindows())
            {
                starter.SessionMode.Should().Be(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite,
                    "the game refuses a session file other users can read");
            }
            File.Exists(starter.SessionPath).Should().BeFalse(
                "the read-once session must not outlive the launch");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public async Task StartsAnOfflineProfileWithoutAnyAccountSession()
    {
        var home = Path.Combine(
            Path.GetTempPath(), $"re-sunrise-offline-{Guid.NewGuid():n}");
        Directory.CreateDirectory(home);
        try
        {
            var launcher = new FakeLauncher();
            launcher.Instances[1] = launcher.Instances[1] with { Home = home };
            launcher.Accounts = launcher.Accounts with { Owner = false };
            var launch = new SunriseLaunch(
                launcher,
                new FakeGames(),
                new FakeSessions(new SunriseSession("Alex", "uuid-alex", "token", "msa")));
            var subject = new EntityRef(SunrisePlugin.Kind, "demo");
            var request = new LaunchRequest(
                Identity: LaunchIdentity.Named("OfflineAlex"), Offline: true);

            var description = await launch.DescribeAsync(subject, request, CancellationToken.None);
            description.Caveat.Should().Contain("Offline");
            description.Environment["SUNRISE_PLAYER_NAME"].Should().Be("OfflineAlex");

            var starter = new RecordingStarter();
            var outcome = await launch.StartAsync(
                subject, request, description, starter, CancellationToken.None);

            outcome.Successful.Should().BeTrue();
            starter.Spec!.Environment["SUNRISE_PLAYER_NAME"].Should().Be("OfflineAlex");
            starter.Spec.Environment.Should().NotContainKey("SUNRISE_SESSION_FILE");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesOfflinePlayWithoutALicensedMicrosoftAccount()
    {
        var launcher = new FakeLauncher();
        var launch = new SunriseLaunch(launcher, new FakeGames(), new FakeSessions(null));
        var subject = new EntityRef(SunrisePlugin.Kind, "demo");
        var request = new LaunchRequest(
            Identity: LaunchIdentity.Named("OfflineAlex"), Offline: true);

        var describe = () => launch.DescribeAsync(subject, request, CancellationToken.None);

        await describe.Should().ThrowAsync<SunriseLauncherException>()
            .WithMessage("*Microsoft account that owns Minecraft*");
    }

    [Fact]
    public async Task ResolvesAnIdAndRefusesAnAmbiguousName()
    {
        var launcher = new FakeLauncher();
        launcher.Instances[1] = launcher.Instances[1] with { Id = "demo-one" };
        launcher.Instances.Add(new SunriseInstance(
            "demo-two", "Demo", "own", "/tmp/sunrise/instances/demo-two",
            null, null, false, null, null, null, 0, null));

        var resolved = await SunriseResolver.ResolveAsync(
            launcher, "demo-one", CancellationToken.None);
        resolved.Id.Should().Be("demo-one");

        var ambiguous = () => SunriseResolver.ResolveAsync(
            launcher, "Demo", CancellationToken.None);
        await ambiguous.Should().ThrowAsync<SunriseInstanceAmbiguousException>()
            .WithMessage("*demo*");
    }

    [Fact]
    public async Task RefusesASubjectThatIsNotSunrises()
    {
        var settings = new SunriseSettings(new FakeLauncher());

        var describe = () => settings.DescribeAsync(
            new EntityRef("eco:minecraft/instance", "demo"), CancellationToken.None);

        await describe.Should().ThrowAsync<ArgumentException>();
    }
}
