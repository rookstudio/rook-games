using FluentAssertions;
using Re.Steam;

namespace Re.Eco.Drg.Tests;

/// <summary>The prose next step and the typed next command come from one decision over local
/// facts, so a surface can dispatch the exact command without parsing the sentence.</summary>
public sealed class DrgNextTests
{
    [Fact]
    public void RunningGameKeepsAdviceWithoutADispatchableCommand()
    {
        var status = Status(running: true, profile: Profile());

        DrgNext.TypedCommand(status).Should().BeNull();
        DrgNext.Command(status).Should().StartWith("Close Deep Rock Galactic");
    }

    [Fact]
    public void MissingSteamRequiresAnExternalInstall()
    {
        var status = Status(steam: false, installed: false, mainPak: false);

        DrgNext.TypedCommand(status).Should().BeNull();
        DrgNext.Command(status).Should().StartWith("Install Deep Rock Galactic");
    }

    [Fact]
    public void VanillaProfilePointsAtAddingAMod()
    {
        var status = Status(profile: Profile());

        var typed = DrgNext.TypedCommand(status);
        typed.Should().NotBeNull();
        typed!.Route.Should().Be("drg mods add");
        typed.Arguments.Should().Equal("<path-or-url>");
        DrgNext.Command(status).Should().StartWith("rl drg mods add");
    }

    [Fact]
    public void StaleIntegrationPointsAtApply()
    {
        var status = Status(
            enabled: 1,
            kind: DrgIntegrationKind.Stale,
            hook: true,
            profile: Profile());

        var typed = DrgNext.TypedCommand(status);
        typed.Should().NotBeNull();
        typed!.ToCommandLine().Should().Be("rl drg mods apply --allow-write");
        DrgNext.Command(status).Should().Be("rl drg mods apply --allow-write");
    }

    private static DrgStatus Status(
        bool steam = true,
        bool installed = true,
        bool mainPak = true,
        int enabled = 0,
        bool running = false,
        DrgIntegrationKind kind = DrgIntegrationKind.None,
        bool hook = false,
        DrgProfileSummary? profile = null)
    {
        var app = new DrgAppState(
            installed,
            installed ? "/game" : null,
            null,
            installed ? "/game/FSD/Content/Paks/FSD-WindowsNoEditor.pak" : null,
            mainPak,
            installed ? "proton" : "unknown",
            installed ? "installed" : "not-installed",
            null,
            null,
            0);
        var integration = new DrgIntegrationState(kind, null, null, null, null, 0, [], null, null);
        return new DrgStatus(
            steam,
            steam ? "/steam" : null,
            SteamClientState.NotRunning("test"),
            SteamSessionState.Unknown("test"),
            SteamOwnershipState.Unknown,
            null,
            app,
            profile,
            enabled,
            running,
            integration,
            hook,
            false,
            string.Empty,
            []);
    }

    private static DrgProfileSummary Profile() =>
        new("default", true, 0, 0, "/profiles/default");
}
