using FluentAssertions;
using Re.Module.Hytale;
using Re.Product;

namespace Re.Eco.Hytale.Tests;

/// <summary>Hytale writes F12 screenshots to the Windows Pictures folder and beside the client on
/// Linux. The rules are asserted for each platform independent of the host.</summary>
public sealed class HytaleCaptureSourceTests
{
    private static HytaleInstance Instance(
        string id, string gameDirectory, string userData) =>
        new(
            id, id, "custom", gameDirectory, userData, OwnsUserData: true, null,
            "release", "72", null, "test");

    [Fact]
    public void WindowsRootIsTheUserWidePicturesFolderAsAGlobalRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "hytale-pictures");
        var selected = Instance("play", Path.Combine(root, "game"), Path.Combine(root, "data"));
        var other = Instance("other", Path.Combine(root, "game2"), Path.Combine(root, "data2"));

        var roots = HytaleCaptureSource.RootsFor(
            HytaleCapturePlatform.Windows, root, [other, selected], null);

        var declared = roots.Should().ContainSingle().Subject;
        declared.InstanceId.Should().BeNull("the Windows Pictures folder belongs to no instance");
        declared.Path.Should().Be(Path.Combine(root, "Hytale Screenshots"));
        declared.Extensions.Should().BeEquivalentTo([".png", ".jpg", ".jpeg"]);
        declared.MediaKind.Should().Be(CaptureMediaKinds.Image);
    }

    [Fact]
    public void WindowsGlobalRootNeedsNoInstanceOrSelection()
    {
        var root = Path.Combine(Path.GetTempPath(), "hytale-pictures");
        var one = Instance("one", Path.Combine(root, "game"), Path.Combine(root, "data"));
        var two = Instance("two", Path.Combine(root, "game2"), Path.Combine(root, "data2"));

        foreach (var instances in new IReadOnlyList<HytaleInstance>[]
                 {
                     [],
                     [one],
                     [one, two],
                 })
        {
            var roots = HytaleCaptureSource.RootsFor(
                HytaleCapturePlatform.Windows, root, instances, null);
            roots.Should().ContainSingle().Which.InstanceId.Should().BeNull();
        }

        var global = HytaleCaptureSource.RootsFor(
            HytaleCapturePlatform.Windows, root, [one, two], CaptureInstanceIds.Global);
        global.Should().ContainSingle().Which.InstanceId.Should().BeNull();

        var missing = () => HytaleCaptureSource.RootsFor(
            HytaleCapturePlatform.Windows, root, [one], "absent");
        (missing.Should().Throw<CaptureException>())
            .Which.Code.Should().Be(CaptureErrorCodes.NoSource);
    }

    [Fact]
    public void LinuxRootsLiveInsideEachInstancesClientFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "hytale-linux");
        var one = Instance("one", Path.Combine(root, "game"), Path.Combine(root, "data"));
        var two = Instance("two", Path.Combine(root, "game2"), Path.Combine(root, "data2"));

        var roots = HytaleCaptureSource.RootsFor(
            HytaleCapturePlatform.Linux, root, [one, two], null, null);

        roots.Should().HaveCount(2);
        roots.Select(root => root.InstanceId).Should().BeEquivalentTo(["one", "two"]);
        roots.Should().Contain(root => root.Path ==
            Path.Combine(one.GameDirectory, "Client", "Hytale Screenshots"));
        roots.Should().Contain(root => root.Path ==
            Path.Combine(two.GameDirectory, "Client", "Hytale Screenshots"));

        var filtered = HytaleCaptureSource.RootsFor(
            HytaleCapturePlatform.Linux, root, [one, two], "two");
        filtered.Should().ContainSingle().Which.InstanceId.Should().Be("two");

        var global = HytaleCaptureSource.RootsFor(
            HytaleCapturePlatform.Linux, root, [one, two], CaptureInstanceIds.Global);
        global.Should().BeEmpty("Linux screenshots are instance-bound; no global root exists");
    }

    [Fact]
    public void MacOsDeclaresNoUnverifiedRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "hytale-macos");
        var one = Instance("one", Path.Combine(root, "game"), Path.Combine(root, "data"));

        var action = () => HytaleCaptureSource.RootsFor(
            HytaleCapturePlatform.MacOS, root, [one], null, "one");

        (action.Should().Throw<CaptureException>())
            .Which.Code.Should().Be(CaptureErrorCodes.NoSource);
    }
}
