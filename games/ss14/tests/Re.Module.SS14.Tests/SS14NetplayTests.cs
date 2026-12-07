using FluentAssertions;
using Re.Module.Sdk;

namespace Re.Module.SS14.Tests;

/// <summary>The netplay seam is driven through its shipping adapter with a fake spawn delegate,
/// so no launcher process is started.</summary>
public sealed class SS14NetplayTests
{
    [Fact]
    public async Task DiscoveryReportsNoHostBecauseTheServerIsExternal()
    {
        var harness = new Harness();

        harness.Game.GameId.Should().Be("ss14");
        (await harness.Game.DiscoverHostAsync(CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task JoinSpawnsTheClientAtTheProxyAddress()
    {
        var harness = new Harness();

        var result = await harness.Game.LaunchJoinAsync(
            null, "127.0.0.1", 25565, null!, CancellationToken.None);

        result.Started.Should().BeTrue();
        result.Error.Should().BeNull();
        result.Next.Should().BeNull();
        var connect = harness.Spawns.Should().ContainSingle().Subject;
        connect.Scheme.Should().Be("ss14");
        connect.Host.Should().Be("127.0.0.1");
        connect.Port.Should().Be(25565);
        connect.AbsolutePath.Should().Be("/");
    }

    [Fact]
    public async Task FailedSpawnMapsToAnErrorAndThePlayCommand()
    {
        var harness = new Harness { SpawnResult = false };

        var result = await harness.Game.LaunchJoinAsync(
            null, "127.0.0.1", 25565, null!, CancellationToken.None);

        result.Started.Should().BeFalse();
        result.Error.Should().Be("The SS14 client could not be started.");
        result.Next.Should().Be("rl ss14 play ss14://127.0.0.1:25565 --allow-launch");
        harness.Spawns.Should().ContainSingle();
    }

    [Theory]
    [InlineData("", 1212)]
    [InlineData("   ", 1212)]
    [InlineData("127.0.0.1", 0)]
    [InlineData("127.0.0.1", -1)]
    [InlineData("127.0.0.1", 65536)]
    public async Task InvalidHostOrPortIsRefusedWithoutSpawning(string host, int port)
    {
        var harness = new Harness();

        var result = await harness.Game.LaunchJoinAsync(
            null, host, port, null!, CancellationToken.None);

        result.Started.Should().BeFalse();
        result.Error.Should().Contain("between 1 and 65535");
        result.Next.Should().Be("rl ss14 play ss14://<host>:<port> --allow-launch");
        harness.Spawns.Should().BeEmpty();
    }

    [Fact]
    public async Task InstanceDoesNotChangeTheConnectAddress()
    {
        var harness = new Harness();

        await harness.Game.LaunchJoinAsync(
            "default", "127.0.0.1", 1212, null!, CancellationToken.None);
        await harness.Game.LaunchJoinAsync(
            "custom", "127.0.0.1", 1212, null!, CancellationToken.None);

        var spawns = harness.Spawns;
        spawns.Should().HaveCount(2);
        spawns[0].Should().Be(new Uri("ss14://127.0.0.1:1212/"));
        spawns[1].Should().Be(spawns[0]);
    }

    [Fact]
    public async Task ModuleRegistersTheAdapterForSS14()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();

        var registry = fixture.Host.Services.Find<NetplayGameRegistry>();
        registry.Should().NotBeNull();
        var adapter = registry!.Find("ss14");
        adapter.Should().NotBeNull().And.BeOfType<SS14NetplayGame>();
        (await adapter!.DiscoverHostAsync(CancellationToken.None)).Should().BeNull();
    }

    private sealed class Harness
    {
        public Harness()
        {
            Game = new SS14NetplayGame(connect =>
            {
                Spawns.Add(connect);
                return SpawnResult;
            });
        }

        public bool SpawnResult { get; set; } = true;

        public List<Uri> Spawns { get; } = [];

        public SS14NetplayGame Game { get; }
    }
}
