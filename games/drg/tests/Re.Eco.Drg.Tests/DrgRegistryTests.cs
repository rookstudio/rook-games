using System.Buffers.Binary;
using FluentAssertions;
using UAssetAPI;

namespace Re.Eco.Drg.Tests;

public sealed class DrgRegistryTests
{
    [Fact]
    public void EmptyRegistryRoundTripsByteExactly()
    {
        var bytes = MinimalRegistry();
        var registry = DrgAssetRegistry.Read(bytes);
        registry.AssetCount.Should().Be(0);
        registry.Write().Should().Equal(bytes);
    }

    [Fact]
    public void MalformedRegistryIsRefused()
    {
        Action read = () => DrgAssetRegistry.Read([1, 2, 3]);
        read.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public async Task LaunchRefusesWithoutAnInstall()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var integrator = new DrgIntegrator(layout, () => false);
        var game = new DrgGame(layout, null, null, profiles, integrator, () => false);
        var launch = new DrgLaunch(game, null, () => false);
        var result = await launch.LaunchAsync(false, [], CancellationToken.None);
        result.Accepted.Should().BeFalse();
        result.Error.Should().Contain("not installed");
    }

    private static byte[] MinimalRegistry()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(new byte[16]);
        writer.Write(8u);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(0ul);
        writer.Write(0x12345679u);
        writer.Write(0u); // nbl names
        writer.Write(0u); // names
        writer.Write(0u); // nbl export paths
        writer.Write(0u); // export paths
        writer.Write(0u); // texts
        writer.Write(0u); // ansi
        writer.Write(0u); // wide
        writer.Write(0u); // ansi bytes
        writer.Write(0u); // wide bytes
        writer.Write(0u); // nbl pairs
        writer.Write(0u); // pairs
        writer.Write(0u); // text bytes
        writer.Write(0x87654321u);
        writer.Write(0u); // assets
        writer.Write(0ul); // dependency size
        writer.Write(0u); // dependency count
        writer.Write(0u); // dependency buffer
        writer.Flush();
        return stream.ToArray();
    }
}
