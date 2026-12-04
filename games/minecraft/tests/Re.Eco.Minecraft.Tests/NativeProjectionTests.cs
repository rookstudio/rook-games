using FluentAssertions;
using ReLib.Meta.Abstractions;
using MetaPlatform = ReLib.Meta.Abstractions.Platform;
using ReLib.Meta.Abstractions.Libraries;
using ReLib.Meta.Abstractions.Profiles;

namespace Re.Eco.Minecraft.Tests;

/// <summary>The native projection must cover both native representations. Modern Minecraft (1.19+,
/// LWJGL 3.x) publishes natives as standalone libraries whose coordinate carries a
/// <c>:natives-&lt;platform&gt;</c> classifier and no per-OS <c>natives</c> map; a live 1.21.1 launch
/// proved that missing this made the tree empty, so the game self-extracted into the immutable
/// projection at runtime and the next launch refused it.</summary>
public sealed class NativeProjectionTests
{
    private const string Subject = "eco.minecraft/instance/mc";

    [Fact]
    public void ModernStandaloneClassifierNativesAreExtracted()
    {
        var nativeName = $"org.lwjgl:lwjgl:3.3.3:natives-{MetaPlatform.OsName}";
        var profile = new LaunchProfile
        {
            MainClass = "net.minecraft.client.main.Main",
            Libraries =
            [
                new LibraryEntry { Name = "org.lwjgl:lwjgl:3.3.3", Sha1 = new string('a', 40) },
                new LibraryEntry { Name = nativeName, Sha1 = new string('b', 40) },
            ],
        };

        var plan = NativeProjection.Build(Subject, profile);

        // The standalone native jar is the one and only extraction source; the main jar is not.
        plan.Step.Step.Effects.Where(effect => !effect.Write).Select(effect => effect.Target)
            .Should().ContainSingle().Which.Should().Be(Layout.Library(Subject, nativeName));
        plan.Step.Expected.Single().Value.Should().StartWith("archive-projection-v1:");
    }

    [Fact]
    public void NonNativeClassifiersAreNotExtracted()
    {
        // A `sources`/`javadoc` classifier is not a native; nothing to extract, empty projection.
        var profile = new LaunchProfile
        {
            MainClass = "net.minecraft.client.main.Main",
            Libraries =
            [
                new LibraryEntry { Name = "org.lwjgl:lwjgl:3.3.3", Sha1 = new string('a', 40) },
                new LibraryEntry { Name = "org.lwjgl:lwjgl:3.3.3:sources", Sha1 = new string('c', 40) },
            ],
        };

        NativeProjection.Build(Subject, profile).Step.Step.Effects
            .Where(effect => !effect.Write).Should().BeEmpty();
    }

    [Fact]
    public void LegacyPerOsNativesMapStillExtracts()
    {
        // LWJGL 2.x / old Mojang: a parent library with a per-OS `natives` map + `classifiers`.
        var classifier = $"natives-{MetaPlatform.OsName}";
        var profile = new LaunchProfile
        {
            MainClass = "net.minecraft.client.main.Main",
            Libraries =
            [
                new LibraryEntry
                {
                    Name = "org.lwjgl.lwjgl:lwjgl-platform:2.9.4",
                    Sha1 = new string('a', 40),
                    Natives = new NativeLibrarySpec
                    {
                        Natives = new Dictionary<string, string> { [MetaPlatform.OsName] = classifier },
                    },
                    Classifiers = new Dictionary<string, ClassifierEntry>
                    {
                        [classifier] = new() { Url = "https://example/native.jar", Sha1 = new string('d', 40) },
                    },
                },
            ],
        };

        NativeProjection.Build(Subject, profile).Step.Step.Effects
            .Where(effect => !effect.Write).Should().ContainSingle();
    }
}
