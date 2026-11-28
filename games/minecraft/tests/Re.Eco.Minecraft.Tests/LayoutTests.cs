using FluentAssertions;

namespace Re.Eco.Minecraft.Tests;

/// <summary>Where this ecosystem's bytes come from and where they land. Two of these algorithms are
/// a second copy of one ReLib keeps internal - the coordinate path and the native classifier - and
/// they exist here because this half decides which file is written while the engine's half decides
/// which file the JVM is then pointed at. A divergence between them produces a complete install the
/// game cannot start, so both are pinned here rather than left to agree by luck.</summary>
public sealed class LayoutTests
{
    [Theory]
    [InlineData("com.example:lib:1.0", "com/example/lib/1.0/lib-1.0.jar")]
    [InlineData(
        "org.lwjgl:lwjgl:3.3.1:natives-linux",
        "org/lwjgl/lwjgl/3.3.1/lwjgl-3.3.1-natives-linux.jar")]
    [InlineData("net.minecraft:data:1.20@zip", "net/minecraft/data/1.20/data-1.20.zip")]
    [InlineData("a.b:c:1:d@txt", "a/b/c/1/c-1-d.txt")]
    public void ACoordinateBecomesThePathItsArtifactLandsAt(string coordinate, string path)
        => Layout.MavenToRelativePath(coordinate).Should().Be(path);

    [Theory]
    [InlineData("not-a-coordinate")]
    [InlineData("group:artifact")]
    public void SomethingThatIsNotACoordinateHasNoPathToWriteItTo(string coordinate)
    {
        // The coordinate arithmetic is now ReLib's single MavenCoordinate implementation, which
        // rejects a malformed coordinate with ArgumentException rather than the launcher's old type.
        var refusal = Assert.Throws<ArgumentException>(
            () => Layout.MavenToRelativePath(coordinate));

        refusal.Message.Should().Contain(coordinate);
    }

    [Fact]
    public void ANativeIsResolvedByTheExactPlatformNameFirst()
    {
        var natives = Natives(("linux", "natives-linux"), ("linux-arm64", "natives-linux-arm64"));

        Layout.NativeClassifier(natives, "linux-arm64").Should().Be("natives-linux-arm64");
    }

    [Fact]
    public void ANativePublishedForAFamilyStillCoversItsVariants()
    {
        // Everything published before the ARM ports keys on the family alone, and those versions
        // have to keep installing on a machine whose name is architecture-qualified.
        Layout.NativeClassifier(Natives(("linux", "natives-linux")), "linux-arm64")
            .Should().Be("natives-linux");
    }

    [Fact]
    public void ANativePublishedOnlyForAVariantIsNotUsedForTheFamily()
    {
        // The other direction must not broaden: an ARM-only native on an x86_64 classpath is a
        // download that succeeds and a game that does not start.
        Layout.NativeClassifier(Natives(("linux-arm64", "natives-linux-arm64")), "linux")
            .Should().BeNull();
    }

    [Fact]
    public void APlatformWithNoPublishedNativeGetsNone()
    {
        // Not a refusal: a library can simply publish no native for this platform, and the rules
        // that would have excluded it were already evaluated by the merge.
        Layout.NativeClassifier(Natives(("windows", "natives-windows")), "linux").Should().BeNull();
        Layout.NativeClassifier(null, "linux").Should().BeNull();
        Layout.NativeClassifier(Natives(), "linux").Should().BeNull();
    }

    [Fact]
    public void BitnessIsSubstitutedIntoAClassifierThatAsksForIt()
    {
        var expected = Environment.Is64BitOperatingSystem
            ? "natives-windows-64"
            : "natives-windows-32";

        // "${arch}" is bitness, not architecture: 64 and 32 are the only values ever published
        // there, which is why this is a substitution and not a lookup of Platform.ArchName.
        Layout.NativeClassifier(Natives(("windows", "natives-windows-${arch}")), "windows")
            .Should().Be(expected);
    }

    [Fact]
    public void AClassifierIsAppendedToTheCoordinateAndNotToItsVersion()
    {
        Layout.WithClassifier("a.b:c:1.0", "natives-linux").Should().Be("a.b:c:1.0:natives-linux");
        Layout.WithClassifier("a.b:c:1.0:x", "natives-linux").Should()
            .Be("a.b:c:1.0:natives-linux");
    }

    [Fact]
    public void EveryTargetIsJoinedWithSlashesOnEveryPlatform()
    {
        var targets = new[]
        {
            Layout.ClientJar("s", "1.20.1"),
            Layout.Library("s", "a.b:c:1.0"),
            Layout.AssetIndex("s", "5"),
            Layout.AssetObject("s", new string('a', 40)),
        };

        // A target is an opaque address the realm resolves inside its own root, not a path on this
        // machine. Path.Combine would bake in a separator, and a plan made on one platform would
        // then name different things on another.
        targets.Should().OnlyContain(t => !t.Contains('\\', StringComparison.Ordinal));
        targets.Should().OnlyContain(t => t.StartsWith("s/", StringComparison.Ordinal));
    }

    [Fact]
    public void AnAssetObjectIsShardedByTheFirstTwoDigitsOfItsOwnDigest()
    {
        var digest = "aa" + new string('1', 38);

        Layout.AssetObject("s", digest).Should().Be($"s/assets/objects/aa/{digest}");
        Layout.AssetObjectUrl(digest).Should()
            .Be($"https://resources.download.minecraft.net/aa/{digest}");
    }

    [Fact]
    public void EveryDeclaredSourceIsANetPrefixWithSomethingToSayToAPerson()
    {
        Layout.Sources.Should().HaveCount(22);
        Layout.Sources.Should().OnlyContain(s => s.Kind == "net");

        // A prefix ending at a slash is what keeps the declaration from covering a look-alike host,
        // and the purpose is what a person reads before saying yes - so neither may be empty.
        Layout.Sources.Should().OnlyContain(
            s => s.Prefix.StartsWith("https://", StringComparison.Ordinal)
                && s.Prefix.EndsWith('/'));
        Layout.Sources.Should().OnlyContain(s => s.Purpose.Length > 0);
        Layout.Sources.Select(s => s.Prefix).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void AnAddressUnderADeclaredPrefixIsReturnedUnchanged()
    {
        var url = Layout.MetaHost + "mc/game/version_manifest_v2.json";

        Layout.Declared(url).Should().Be(url);
    }

    [Theory]
    [InlineData("https://launchermeta.mojang.com/v1/products/java-runtime/abc/all.json")]
    [InlineData("https://api.adoptium.net/v3/assets/latest/17/hotspot")]
    [InlineData("https://github.com/adoptium/temurin17-binaries/releases/download/x/OpenJDK.tar.gz")]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/x/OpenJDK.tar.gz")]
    public void AManagedJavaRuntimeAddressIsCoveredByADeclaredSource(string url) =>
        Layout.Declared(url).Should().Be(url);

    [Theory]
    [InlineData("https://cdn.example.invalid/client.jar")]
    [InlineData("https://piston-meta.mojang.com.example.invalid/x.json")]
    [InlineData("http://piston-meta.mojang.com/x.json")]
    public void AnAddressOutsideEveryDeclarationIsRefused(string url)
    {
        // The middle one is why the prefixes end at a slash: a look-alike host is a different host,
        // and a declaration that stopped at the domain would quietly cover it. The last is why the
        // scheme is part of the prefix.
        var refusal = Assert.Throws<InvalidOperationException>(() => Layout.Declared(url));

        refusal.Message.Should().Contain(url).And.Contain("declared");
    }

    private static IReadOnlyDictionary<string, string> Natives(
        params (string Os, string Classifier)[] entries)
    {
        var natives = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (os, classifier) in entries)
            natives[os] = classifier;

        return natives;
    }
}
