using System.Text;
using FluentAssertions;
using Re.Eco.RimWorld;
using Re.Kernel;
using Re.Kernel.Contracts;

namespace Re.Module.RimWorld.Tests;

/// <summary>The kernel journal the module binds must place the exact bytes a step promises,
/// overwrite where the old direct writes overwrote, remove a profile through a delete effect, and
/// refuse a whole plan before touching a file when any step falls outside its declaration.</summary>
public sealed class RimWorldKernelJournalTests
{
    [Fact]
    public void AppliesWritesOverwritesAndDeletesUnderTheDataRoot()
    {
        using var fixture = new RimWorldFixture();
        var workspace = Workspace(fixture);
        var journal = Journal(fixture, workspace);
        var dataRoot = Path.GetFullPath(workspace.DataRoot);
        var target = Path.Combine(dataRoot, "profiles", "over.json");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "old bytes");

        journal.Apply(
        [
            RimWorldSteps.Write(
                dataRoot, "profiles/over.json", Encoding.UTF8.GetBytes("new bytes")),
        ]);

        File.ReadAllText(target).Should().Be("new bytes");

        journal.Apply([RimWorldSteps.Delete(dataRoot, "profiles/over.json")]);

        File.Exists(target).Should().BeFalse();
    }

    [Fact]
    public void ARefusedPlanLeavesNoPartialFile()
    {
        using var fixture = new RimWorldFixture();
        var workspace = Workspace(fixture);
        var journal = Journal(fixture, workspace);
        var dataRoot = Path.GetFullPath(workspace.DataRoot);
        var bytes = Encoding.UTF8.GetBytes("never lands");

        var apply = () => journal.Apply(
        [
            RimWorldSteps.Write(dataRoot, "profiles/ok.json", bytes),
            // A target with a relative component is refused by the broker before any effect; the
            // earlier valid step must not have been applied either.
            RimWorldSteps.Write(dataRoot, "../escape.json", bytes),
        ]);

        apply.Should().Throw<InvalidOperationException>().WithMessage("*refused*");
        File.Exists(Path.Combine(dataRoot, "profiles", "ok.json")).Should().BeFalse();
        File.Exists(Path.Combine(dataRoot, "escape.json")).Should().BeFalse();
    }

    [Fact]
    public void SavingAProfileThroughTheWorkspaceWritesThroughTheJournal()
    {
        using var fixture = new RimWorldFixture();
        var workspace = Workspace(fixture);
        workspace.Bind(Journal(fixture, workspace));
        fixture.WriteConfig(["ludeon.rimworld"]);

        workspace.SaveProfile("journaled", overwrite: false);

        var filename = Path.Combine(workspace.SettingsStore.Profiles, "journaled.json");
        File.Exists(filename).Should().BeTrue();
        workspace.ListProfiles().Profiles.Should().ContainSingle()
            .Which.Name.Should().Be("journaled");
    }

    [Fact]
    public void ALaunchStepThroughTheJournalNamesItsProcessAndReportsAFailedStart()
    {
        using var fixture = new RimWorldFixture();
        var workspace = Workspace(fixture);
        var journal = Journal(fixture, workspace);
        var spec = new ProcessSpec(
            Path.Combine(fixture.Root, "absent-rimworld-binary"),
            ["--quicktest"],
            Path.Combine(fixture.Root, "game"),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, Re.Abi.SecretRef>(StringComparer.Ordinal),
            WaitForExit: false,
            new Dictionary<string, string>(StringComparer.Ordinal),
            ProcessOwnership.Detached);

        var outcome = journal.StartAsync(spec, CancellationToken.None)
            .GetAwaiter().GetResult();

        outcome.Started.Should().BeFalse();
    }

    private static RimWorldKernelJournal Journal(
        RimWorldFixture fixture,
        RimWorldWorkspace workspace) =>
        new(
            new RimWorldStorage(workspace),
            new KernelWorkspace(Path.Combine(fixture.Root, "kernel")));

    private static RimWorldWorkspace Workspace(RimWorldFixture fixture) =>
        new(
            fixture.Paths.Data,
            environmentGameDir: fixture.Game,
            environmentConfigDir: fixture.GameConfig,
            isGameRunning: () => false,
            platform: RimWorldPlatform.Linux,
            home: Path.Combine(fixture.Root, "home"));
}
