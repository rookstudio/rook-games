using FluentAssertions;
using Re.Eco.Drg;

namespace Re.Module.Drg.Tests;

public sealed class DrgInstallTests
{
    [Fact]
    public async Task InstallWhileTheGameRunsAddsTheModAndDefersTheBuild()
    {
        using var temp = new DrgTestHost.TempLayout();
        var (operations, mods, layout) = DrgTestHost.Create(temp.Root, () => true);
        var source = DrgTestHost.CreatePak(temp.Root);

        var result = await operations.ExecuteAsync(
            "drg.mods.install",
            new DrgModsInstallInput(Sources: source, AllowWrite: true),
            DrgTestHost.NoContext.Instance,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Fields.Should().Contain(field => field.Label == "Pending");
        result.Fields.Should().Contain(field =>
            field.Label == "Next" && field.Value == "rl drg play --allow-launch --allow-write");
        (await mods.ListAsync()).Mods.Should().ContainSingle(mod => mod.Name == "Test");
        layout.ModsPak.Should().BeNull("this fixture has no game install to rebuild");
        result.Payload.Should().BeOfType<DrgIntegrationView>()
            .Which.Apply.Should().BeNull();
    }

    [Fact]
    public async Task InstallDefersWhenTheGameStartsBeforeTheRebuild()
    {
        using var temp = new DrgTestHost.TempLayout();
        var checks = 0;
        bool Running() => Interlocked.Increment(ref checks) > 1;
        var (operations, mods, _) = DrgTestHost.Create(temp.Root, Running);
        var source = DrgTestHost.CreatePak(temp.Root);

        var result = await operations.ExecuteAsync(
            "drg.mods.install",
            new DrgModsInstallInput(Sources: source, AllowWrite: true),
            DrgTestHost.NoContext.Instance,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Fields.Should().Contain(field => field.Label == "Pending");
        (await mods.ListAsync()).Mods.Should().ContainSingle(mod => mod.Name == "Test");
    }

    [Fact]
    public async Task InstallStagesExplicitFileAndRemovesScratchOnSuccess()
    {
        using var temp = new DrgTestHost.TempLayout();
        var selectedFiles = new TestSelectedFileAccess();
        var (operations, mods, layout) = DrgTestHost.Create(
            temp.Root, () => true, selectedFiles);
        var selected = Path.Combine(temp.Root, "selected");
        Directory.CreateDirectory(selected);
        var source = DrgTestHost.CreatePak(selected, "SelectedMod.pak");
        var stagingRoot = Path.Combine(layout.CacheRoot, "staging");

        var result = await operations.ExecuteAsync(
            "drg.mods.install",
            new DrgModsInstallInput(File: source, AllowWrite: true),
            DrgTestHost.NoContext.Instance,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        var request = selectedFiles.Stages.Should().ContainSingle().Subject;
        Path.GetFullPath(request.SourcePath).Should().Be(Path.GetFullPath(source));
        Path.GetFullPath(request.DestinationRoot).Should().StartWith(
            Path.GetFullPath(stagingRoot));
        Directory.Exists(request.DestinationRoot).Should().BeFalse(
            "the staged scratch directory is removed after the add");
        selectedFiles.StagedPaths.Should().OnlyContain(path => !File.Exists(path));
        var mod = (await mods.ListAsync()).Mods.Should().ContainSingle().Subject;
        mod.Name.Should().Be("SelectedMod");
        mod.Source.Should().Be(Path.GetFullPath(source));
    }

    [Fact]
    public async Task InstallRemovesStagedScratchWhenTheFileIsRejected()
    {
        using var temp = new DrgTestHost.TempLayout();
        var selectedFiles = new TestSelectedFileAccess();
        var (operations, mods, _) = DrgTestHost.Create(temp.Root, () => true, selectedFiles);
        var selected = Path.Combine(temp.Root, "selected");
        Directory.CreateDirectory(selected);
        var broken = Path.Combine(selected, "Broken.pak");
        File.WriteAllText(broken, "not a pak");

        var result = await operations.ExecuteAsync(
            "drg.mods.install",
            new DrgModsInstallInput(File: broken, AllowWrite: true),
            DrgTestHost.NoContext.Instance,
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().NotBeNull();
        result.Error!.Message.Should().Contain("not a readable Unreal pak");
        var request = selectedFiles.Stages.Should().ContainSingle().Subject;
        Directory.Exists(request.DestinationRoot).Should().BeFalse(
            "the staged scratch directory is removed after a failed add");
        selectedFiles.StagedPaths.Should().OnlyContain(path => !File.Exists(path));
        (await mods.ListAsync()).Mods.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallExplicitFileFallsBackToDirectPathWithoutSelectedFileService()
    {
        using var temp = new DrgTestHost.TempLayout();
        var (operations, mods, layout) = DrgTestHost.Create(temp.Root, () => true);
        var selected = Path.Combine(temp.Root, "selected");
        Directory.CreateDirectory(selected);
        var source = DrgTestHost.CreatePak(selected, "Fallback.pak");

        var result = await operations.ExecuteAsync(
            "drg.mods.install",
            new DrgModsInstallInput(File: source, AllowWrite: true),
            DrgTestHost.NoContext.Instance,
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        var mod = (await mods.ListAsync()).Mods.Should().ContainSingle().Subject;
        mod.Name.Should().Be("Fallback");
        mod.Source.Should().Be(Path.GetFullPath(source));
        Directory.Exists(Path.Combine(layout.CacheRoot, "staging")).Should().BeFalse(
            "without the selected-file seam the direct path is read in place");
    }

    [Fact]
    public async Task InstallRequiresASourceOrFile()
    {
        using var temp = new DrgTestHost.TempLayout();
        var (operations, _, _) = DrgTestHost.Create(temp.Root, () => true);

        var result = await operations.ExecuteAsync(
            "drg.mods.install",
            new DrgModsInstallInput(AllowWrite: true),
            DrgTestHost.NoContext.Instance,
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().NotBeNull();
        result.Error!.Message.Should().Contain("At least one mod source or --file is required");
    }
}
