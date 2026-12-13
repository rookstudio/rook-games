using FluentAssertions;
using Re.Eco.HoYo;
using Re.Module.Testing;
using Re.Product;
using Re.Testing;

namespace Re.Eco.HoYo.Tests;

public sealed class HoYoCaptureTests
{
    [Fact]
    public async Task DeclaresTheVerifiedScreenshotRootWithObservedSuffixes()
    {
        using var tree = new TempTree();
        var root = tree.Install();
        var screenshot = Path.Combine(root, "ScreenShot");
        Directory.CreateDirectory(screenshot);
        File.WriteAllBytes(Path.Combine(screenshot, "shot.png"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(screenshot, "clip.PNG"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(screenshot, "notes.txt"), "not an image");

        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        await settings.SetGameDirectoryAsync(root);
        var platform = new TestHoYoPlatform { IsWindows = false };
        var captures = new HoYoCaptureSource(
            Game.Descriptor,
            new HoYoDiscovery(Game.Descriptor, platform, settings));

        var roots = await captures.ListRootsAsync(new CaptureSourceRequest());

        var declared = roots.Should().ContainSingle().Subject;
        declared.Id.Should().Be("screenshots");
        declared.InstanceId.Should().Be("install");
        declared.Path.Should().Be(Path.GetFullPath(screenshot));
        declared.Extensions.Should().Equal(".png");
        declared.MediaKind.Should().Be(CaptureMediaKinds.Image);
    }

    [Fact]
    public async Task AnEmptyScreenshotFolderDeclaresNoRoot()
    {
        using var tree = new TempTree();
        var root = tree.Install();
        Directory.CreateDirectory(Path.Combine(root, "ScreenShot"));
        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        await settings.SetGameDirectoryAsync(root);
        var platform = new TestHoYoPlatform { IsWindows = false };
        var captures = new HoYoCaptureSource(
            Game.Descriptor,
            new HoYoDiscovery(Game.Descriptor, platform, settings));

        (await captures.ListRootsAsync(new CaptureSourceRequest())).Should().BeEmpty(
            "an extension is only declared when the install actually contains that format");
    }

    [Fact]
    public async Task AnUnknownInstanceIsANamedRefusal()
    {
        using var tree = new TempTree();
        var root = tree.Install();
        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        await settings.SetGameDirectoryAsync(root);
        var platform = new TestHoYoPlatform { IsWindows = false };
        var captures = new HoYoCaptureSource(
            Game.Descriptor,
            new HoYoDiscovery(Game.Descriptor, platform, settings));

        var exception = await Assert.ThrowsAsync<CaptureException>(
            () => captures.ListRootsAsync(new CaptureSourceRequest("default")));

        exception.Code.Should().Be(CaptureErrorCodes.NoSource);
        exception.Message.Should().Contain("install");
    }
}
