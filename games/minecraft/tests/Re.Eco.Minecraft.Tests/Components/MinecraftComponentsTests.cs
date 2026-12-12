using FluentAssertions;
using Re.Eco.Minecraft.Instances;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Libraries;
using ReLib.Meta.Abstractions.Profiles;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft.Tests.Components;

public sealed class MinecraftComponentsTests
{
    [Fact]
    public async Task AUserLwjglPinWinsOverTheGamesExactRequirement()
    {
        var game = new Fake().Component() with
        {
            Requires =
            [
                new MetaRequirement { Uid = "org.lwjgl3", ExactVersion = "3.3.1" },
            ],
        };
        var lwjgl = new MetaComponent
        {
            Uid = "org.lwjgl3",
            Version = "3.3.5",
            Kind = ComponentKind.Patch,
            Name = "LWJGL 3",
            Order = 0,
            Fragment = new LaunchFragment
            {
                Libraries =
                [
                    new LibraryEntry
                    {
                        Name = "org.lwjgl:lwjgl:3.3.5",
                        Url = "https://libraries.minecraft.net/org/lwjgl/lwjgl/3.3.5/lwjgl-3.3.5.jar",
                        Sha1 = "a3a3a3a3a3a3a3a3a3a3a3a3a3a3a3a3a3a3a3a3",
                        Size = 4,
                    },
                    new LibraryEntry
                    {
                        Name = "org.lwjgl:lwjgl:3.3.5",
                        Natives = new NativeLibrarySpec { Natives = Fake.NativeNames },
                        Classifiers = Fake.LwjglClassifiers,
                    },
                ],
            },
        };
        var source = new FakeSource([game, lwjgl]);
        var cache = Directory.CreateTempSubdirectory("rook-component-cache-");
        try
        {
            var engine = new MinecraftEngine(
                new HttpClient(new CannedHttp()), source, cache.FullName);
            var profile = await engine.ResolveAsync(
                [
                    new MetaComponentRef { Uid = WellKnownUids.Minecraft, Version = Fake.Version },
                    new MetaComponentRef { Uid = "org.lwjgl3", Version = "3.3.5" },
                ],
                [new MinecraftComponent
                {
                    Uid = "org.lwjgl3",
                    Version = "3.3.5",
                    Enabled = true,
                    Order = 20,
                }],
                CancellationToken.None);

            profile.Libraries.Should().Contain(library =>
                library.Name == "org.lwjgl:lwjgl:3.3.5");
            profile.Libraries.Should().NotContain(library =>
                library.Name.StartsWith("org.lwjgl:lwjgl:3.3.1", StringComparison.Ordinal));
        }
        finally
        {
            cache.Delete(recursive: true);
        }
    }

    [Fact]
    public void DisabledPinsAreNotMetadataRoots()
    {
        var instance = Instance(components:
        [
            new MinecraftComponent
            {
                Uid = "org.lwjgl3",
                Version = "3.3.5",
                Enabled = false,
            },
        ]);

        MinecraftComponents.Roots(instance)
            .Select(root => root.Uid)
            .Should().Equal(WellKnownUids.Minecraft);
    }

    [Fact]
    public void ALocalJarContributesClasspathMainClassTweakerAndJvmTokens()
    {
        var root = Directory.CreateTempSubdirectory("rook-local-component-");
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "patches"));
            var jar = Path.Combine(root.FullName, "patches", "patch.jar");
            File.WriteAllBytes(jar, [1, 2, 3]);
            var instance = Instance(root.FullName,
            [
                new MinecraftComponent
                {
                    Uid = "local.patch",
                    Version = "sha256-test",
                    Name = "Patch",
                    Jar = "patches/patch.jar",
                    MainClass = "example.Main",
                    Tweakers = ["example.Tweaker"],
                    JvmArguments = ["-Dexample=1"],
                },
            ]);
            var profile = new LaunchProfile
            {
                MainClass = "net.minecraft.client.main.Main",
                GameArguments = ["--username", "Player"],
                JvmArguments = ["-Xmx1G"],
            };

            var applied = MinecraftComponents.ApplyProfile(profile, instance);

            applied.MainClass.Should().Be("example.Main");
            applied.Libraries.Should().ContainSingle(library =>
                library.Name == "com.rook.local:local-patch:sha256-test"
                && library.LocalPath == Path.GetFullPath(jar));
            applied.GameArguments.Should().Equal(
                "--tweakClass", "example.Tweaker", "--username", "Player");
            applied.JvmArguments.Should().Equal("-Xmx1G", "-Dexample=1");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void AMissingLocalJarIsRefusedBeforeTheProcessIsAssembled()
    {
        var root = Directory.CreateTempSubdirectory("rook-local-missing-");
        try
        {
            var instance = Instance(root.FullName,
            [
                new MinecraftComponent
                {
                    Uid = "local.missing",
                    Version = "sha256-test",
                    Jar = "patches/missing.jar",
                },
            ]);

            var act = () => MinecraftComponents.ApplyProfile(
                new LaunchProfile { MainClass = "Main" }, instance);

            act.Should().Throw<InvalidOperationException>().WithMessage("*missing*");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void ALocalJarOutsideTheInstanceIsRefused()
    {
        var root = Directory.CreateTempSubdirectory("rook-local-escape-");
        try
        {
            var instance = Instance(root.FullName,
            [
                new MinecraftComponent
                {
                    Uid = "local.escape",
                    Version = "sha256-test",
                    Jar = "../outside.jar",
                },
            ]);

            var act = () => MinecraftComponents.ApplyProfile(
                new LaunchProfile { MainClass = "Main" }, instance);

            act.Should().Throw<InvalidOperationException>().WithMessage("*outside*");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static MinecraftInstance Instance(
        string? root = null,
        IReadOnlyList<MinecraftComponent>? components = null) => new()
    {
        Id = "demo",
        DisplayName = "Demo",
        GameVersion = Fake.Version,
        StorageRoot = root ?? "eco.minecraft/instance/demo",
        Components = components ?? [],
    };
}
