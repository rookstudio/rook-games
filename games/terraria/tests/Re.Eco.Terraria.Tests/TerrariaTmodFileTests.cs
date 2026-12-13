using FluentAssertions;

namespace Re.Eco.Terraria.Tests;

public sealed class TerrariaTmodFileTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-terraria-tmod", Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void ReadsTheInternalNameVersionAndBuildFromTheArchiveHeader()
    {
        var path = TmodFixture.Write(
            Path.Combine(_root, "renamed-file.tmod"),
            "BetterZoom",
            version: "5.3.0",
            tModLoaderVersion: "2026.6.3.4");

        TerrariaTmodFile.TryRead(path, out var metadata).Should().BeTrue();

        metadata.Should().NotBeNull();
        metadata!.Name.Should().Be("BetterZoom");
        metadata.Version.Should().Be("5.3.0");
        metadata.TModLoaderVersion.Should().Be("2026.6.3.4");
    }

    [Fact]
    public void ATruncatedOrForeignFileIsNotAMod()
    {
        Directory.CreateDirectory(_root);
        var truncated = Path.Combine(_root, "truncated.tmod");
        File.WriteAllBytes(truncated, "TMOD"u8.ToArray());
        var foreign = Path.Combine(_root, "foreign.tmod");
        File.WriteAllBytes(foreign, "PK\u0003\u0004"u8.ToArray());
        var unsupportedVersion = Path.Combine(_root, "unsupported.tmod");
        File.WriteAllBytes(
            unsupportedVersion,
            TmodFixture.Create("Mod", version: "not-a-version"));

        TerrariaTmodFile.TryRead(truncated, out _).Should().BeFalse();
        TerrariaTmodFile.TryRead(foreign, out _).Should().BeFalse();
        TerrariaTmodFile.TryRead(unsupportedVersion, out _).Should().BeFalse();
        TerrariaTmodFile.TryRead(Path.Combine(_root, "missing.tmod"), out _).Should().BeFalse();
    }

    [Fact]
    public void SelectsOnlyArchivesFromTheInstalledReleaseStream()
    {
        var current = new TerrariaTmodMetadata("CalamityMod", "5.3.0", "2026.6.3.4");
        var older = new TerrariaTmodMetadata("CalamityMod", "4.3.1", "2022.9.47.30");
        var future = new TerrariaTmodMetadata("CalamityMod", "6.0.0", "2027.1.3.3");

        TerrariaTmodFile.IsSelectable(current, "2026.6.3.4").Should().BeTrue();
        TerrariaTmodFile.IsSelectable(older, "2026.6.3.4").Should().BeFalse(
            "1.4.3 archives are not offered on a 1.4.4 loader");
        TerrariaTmodFile.IsSelectable(future, "2026.6.3.4").Should().BeFalse(
            "a build for a newer monthly release is filtered");
        TerrariaTmodFile.IsSelectable(older, null).Should().BeTrue(
            "an unreadable installed build is unknown, not incompatible");
    }
}

public sealed class TerrariaInstallProbeTests
{
    [Fact]
    public void ExtractsTheTModLoaderBuildFromTheInformationalVersion()
    {
        TerrariaInstallProbe.ExtractBuildVersion(
                "1.4.4.9+2026.1.3.3|1.4.4.9|stable|Stable|abc123|638000000000000000")
            .Should().Be("2026.1.3.3");
        TerrariaInstallProbe.ExtractBuildVersion("1.4.4.9+2024.1.3.4")
            .Should().Be("2024.1.3.4");
    }

    [Fact]
    public void APlainAssemblyOrSourceRevisionIsNotATModLoaderBuild()
    {
        TerrariaInstallProbe.ExtractBuildVersion("1.4.4.9").Should().BeNull();
        TerrariaInstallProbe.ExtractBuildVersion("0.1.0-pre+f8aa2f1426239344ba775522b8e5a8df4b1d0305")
            .Should().BeNull("a git revision is not a tModLoader build");
        TerrariaInstallProbe.ExtractBuildVersion(null).Should().BeNull();
    }
}
