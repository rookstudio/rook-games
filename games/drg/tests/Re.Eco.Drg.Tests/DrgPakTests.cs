using FluentAssertions;
using UAssetAPI;

namespace Re.Eco.Drg.Tests;

public sealed class DrgPakTests
{
    [Fact]
    public async Task InspectReadsMountAndInitAssets()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "mod.pak");
        using (var stream = File.Create(path))
        {
            var writer = new PakBuilder()
                .Compression([PakCompression.Zlib])
                .Writer(stream, PakVersion.V11, "../../../FSD/Content/Test/");
            writer.WriteFile("InitSpacerig.uasset", [1, 2, 3]);
            writer.WriteFile("InitCave.uasset", [4, 5, 6]);
            writer.WriteFile("AssetRegistry.bin", [7]);
            writer.WriteIndex();
        }
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), null);

        var info = await DrgPak.InspectAsync(TestPakCodec.Instance, layout, path);
        info.MountPoint.Should().Be("../../../FSD/Content/Test/");
        info.InitSpacerig.Should().ContainSingle()
            .Which.Should().Be("FSD/Content/Test/InitSpacerig.uasset");
        info.InitCave.Should().ContainSingle()
            .Which.Should().Be("FSD/Content/Test/InitCave.uasset");
        info.HasAssetRegistry.Should().BeTrue();
        info.Files.Should().HaveCount(3);
    }

    [Fact]
    public void GamePathMapsGameAndEngineContent()
    {
        DrgPak.GamePath("FSD/Content/Game/BP_Test.uasset").Should().Be("/Game/Game/BP_Test");
        DrgPak.GamePath("Engine/Content/BasicShapes/Cube.uasset")
            .Should().Be("/Engine/BasicShapes/Cube");
    }

    [Fact]
    public void AFileOutsideTheGameTreeIsRefused()
    {
        Action normalize = () => DrgPak.Normalize("Readme.txt", "../../../Other/");
        normalize.Should().Throw<DrgPakException>();
    }
}
