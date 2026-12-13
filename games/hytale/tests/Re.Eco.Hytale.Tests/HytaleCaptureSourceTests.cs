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
    public void WindowsRootIsTheUserWidePicturesFolderBoundToTheSelectedInstance()
    {
        var root = Path.Combine(Path.GetTempPath(), "hytale-pictures");
        var selected = Instance("play", Path.Combine(root, "game"), Path.Combine(root, "data"));
        var other = Instance("other", Path.Combine(root, "game2"), Path.Combine(root, "data2"));

        var roots = HytaleCaptureSource.RootsFor(
            HytaleCapturePlatform.Windows, root, [other, selected], null, "play");

        var declared = roots.Should().ContainSingle().Subject;
        declared.InstanceId.Should().Be("play");
        declared.Path.Should().Be(Path.Combine(root, "Hytale Screenshots"));
        declared.Extensions.Should().BeEquivalentTo([".png", ".jpg", ".jpeg"]);
        declared.MediaKind.Should().Be(CaptureMediaKinds.Image);
    }

    [Fact]
    public void WindowsWithoutASelectionRefusesInsteadOfGuessingAnInstance()
    {
        var root = Path.Combine(Path.GetTempPath(), "hytale-pictures");
        var one = Instance("one", Path.Combine(root, "game"), Path.Combine(root, "data"));
        var two = Instance("two", Path.Combine(root, "game2"), Path.Combine(root, "data2"));

        var ambiguous = () => HytaleCaptureSource.RootsFor(
            HytaleCapturePlatform.Windows, root, [one, two], null, null);
        (ambiguous.Should().Throw<CaptureException>())
            .Which.Code.Should().Be(CaptureErrorCodes.NoSource);

        var missing = () => HytaleCaptureSource.RootsFor(
            HytaleCapturePlatform.Windows, root, [one], "absent", null);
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
            HytaleCapturePlatform.Linux, root, [one, two], "two", null);
        filtered.Should().ContainSingle().Which.InstanceId.Should().Be("two");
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
