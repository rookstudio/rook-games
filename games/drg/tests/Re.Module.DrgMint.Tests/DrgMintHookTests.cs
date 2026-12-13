using Re.Eco.Drg;

using FluentAssertions;

namespace Re.Module.DrgMint.Tests;

public sealed class DrgMintHookTests
{
    [Fact]
    public void PlanningTheHookDoesNotWriteIt()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), Path.Combine(temp.Path, "game"));

        var install = DrgMintHook.Plan(layout, force: false);
        install.Install.Should().BeTrue();
        File.Exists(layout.RuntimeFile).Should().BeFalse();

        var remove = DrgMintHook.PlanRemove(layout);
        remove.Remove.Should().BeFalse();
        remove.Foreign.Should().BeFalse();
    }

    [Fact]
    public void BundledHookIsInstalledOnceAndRemoved()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), Path.Combine(temp.Path, "game"));
        DrgMintHook.ReadAll().Should().NotBeEmpty();
        DrgMintHook.ReadAll()[0].Should().Be((byte)'M');

        var first = DrgMintHook.Install(layout, force: false);
        first.Installed.Should().BeTrue();
        first.ReplacedForeign.Should().BeFalse();
        File.Exists(layout.RuntimeFile).Should().BeTrue();
        DrgMintHook.IsBundled(layout.RuntimeFile!).Should().BeTrue();

        var second = DrgMintHook.Install(layout, force: false);
        second.Installed.Should().BeFalse();

        DrgMintHook.Remove(layout, out var foreign).Should().BeTrue();
        foreign.Should().BeFalse();
        File.Exists(layout.RuntimeFile).Should().BeFalse();
    }

    [Fact]
    public void ForeignHookRequiresForceAndIsNeverRemoved()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), Path.Combine(temp.Path, "game"));
        Directory.CreateDirectory(Path.GetDirectoryName(layout.RuntimeFile!)!);
        File.WriteAllBytes(layout.RuntimeFile!, [0x4D, 0x5A, 1, 2, 3]);

        Action install = () => DrgMintHook.Install(layout, force: false);
        install.Should().Throw<InvalidOperationException>().WithMessage("*--force*");

        var replaced = DrgMintHook.Install(layout, force: true);
        replaced.Installed.Should().BeTrue();
        replaced.ReplacedForeign.Should().BeTrue();
        DrgMintHook.IsBundled(layout.RuntimeFile!).Should().BeTrue();

        File.WriteAllBytes(layout.RuntimeFile!, [0x4D, 0x5A, 9]);
        DrgMintHook.Remove(layout, out var foreign).Should().BeFalse();
        foreign.Should().BeTrue();
        File.Exists(layout.RuntimeFile).Should().BeTrue();
    }
}
