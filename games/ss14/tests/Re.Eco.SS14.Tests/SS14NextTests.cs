using FluentAssertions;
using Re.Eco.SS14;

namespace Re.Eco.SS14.Tests;

public sealed class SS14NextTests
{
    [Fact]
    public void MissingAccountsPointAtTheModuleInstallCommand()
    {
        var status = Snapshot(accountsAvailable: false, server: "ss14://play.example", engines: 0);

        var typed = SS14Next.TypedCommand(status);

        typed.Should().NotBeNull();
        typed!.Route.Should().Be("module registry install");
        typed.Arguments.Should().Equal("accounts");
        SS14Next.Command(status).Should().Contain("accounts");
    }

    [Fact]
    public void WithoutAnEngineOrServerTheNextStepIsTheServerList()
    {
        var noEngine = Snapshot(accountsAvailable: true, server: "ss14://play.example", engines: 0);
        var noServer = Snapshot(accountsAvailable: true, server: null, engines: 1);

        foreach (var status in new[] { noEngine, noServer })
        {
            var typed = SS14Next.TypedCommand(status);

            typed.Should().NotBeNull();
            typed!.Route.Should().Be("ss14 servers");
            typed.Arguments.Should().BeEmpty();
            SS14Next.Command(status).Should().Be("rl ss14 servers");
        }
    }

    [Fact]
    public void ACachedEngineAndSelectedServerPointAtTheExactPlayCommand()
    {
        var status = Snapshot(
            accountsAvailable: true, server: "ss14://play.example:1212", engines: 1);

        var typed = SS14Next.TypedCommand(status);

        typed.Should().NotBeNull();
        typed!.Route.Should().Be("ss14 play");
        typed.Arguments.Should().Equal("ss14://play.example:1212");
        SS14Next.Command(status).Should().Be(
            "rl " + typed.Route + " " + string.Join(' ', typed.Arguments));
    }

    private static SS14LocalStatus Snapshot(
        bool accountsAvailable,
        string? server,
        int engines) =>
        new(
            new SS14StateDocument { LastServerAddress = server },
            [
                .. Enumerable.Range(0, engines).Select(index => new SS14EngineInstall(
                    $"298.0.{index}",
                    $"/engines/298.0.{index}.zip",
                    new string('A', 64),
                    new string('B', 128),
                    DateTimeOffset.UnixEpoch)),
            ],
            [],
            null,
            accountsAvailable,
            Running: false,
            Next: string.Empty);
}
