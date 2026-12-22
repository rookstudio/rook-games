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
        var integrator = new DrgIntegrator(layout, () => false, codec: TestPakCodec.Instance);
        var game = new DrgGame(layout, null, null, profiles, integrator, () => false);
        var launch = new DrgLaunch(game, null, () => false);
        var result = await launch.LaunchAsync(false, [], CancellationToken.None);
        result.Accepted.Should().BeFalse();
        result.Error.Should().Contain("not installed");
    }

    [Fact]
    public void DigestChangesWithTheBasePakAndSteamBuild()
    {
        using var temp = new TempDirectory();
        var game = Path.Combine(temp.Path, "game");
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), game);
        var profiles = new DrgProfiles(layout);
        profiles.Create(DrgProfiles.DefaultName);
        var mainPak = layout.MainPak!;
        Directory.CreateDirectory(Path.GetDirectoryName(mainPak)!);
        File.WriteAllBytes(mainPak, [1, 2, 3]);
        var build = "100";
        var integrator = new DrgIntegrator(layout, () => false, () => build, codec: TestPakCodec.Instance);

        var first = integrator.Digest(DrgProfiles.DefaultName);
        File.WriteAllBytes(mainPak, [1, 2, 3, 4]);
        var afterPak = integrator.Digest(DrgProfiles.DefaultName);
        afterPak.Should().NotBe(first);

        build = "101";
        integrator.Digest(DrgProfiles.DefaultName).Should().NotBe(afterPak);
    }

    [Fact]
    public async Task DigestChangesWithTheProviderRuntimeIdentity()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), null);
        var profiles = new DrgProfiles(layout);
        profiles.Create(DrgProfiles.DefaultName);
        var withRuntime = new DrgIntegrator(
            layout, source: new TestIntegrationProvider(withRuntime: true), codec: TestPakCodec.Instance);
        var withoutRuntime = new DrgIntegrator(
            layout, source: new TestIntegrationProvider(withRuntime: false), codec: TestPakCodec.Instance);
        await withRuntime.RefreshProviderAsync();
        await withoutRuntime.RefreshProviderAsync();

        withRuntime.Digest(DrgProfiles.DefaultName)
            .Should().NotBe(withoutRuntime.Digest(DrgProfiles.DefaultName));
    }

    [Fact]
    public async Task FailedBuildDoesNotInstallTheRuntimeFile()
    {
        using var temp = new TempDirectory();
        var game = Path.Combine(temp.Path, "game");
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), game);
        var profiles = new DrgProfiles(layout);
        profiles.Create(DrgProfiles.DefaultName);
        var mainPak = layout.MainPak!;
        Directory.CreateDirectory(Path.GetDirectoryName(mainPak)!);
        await File.WriteAllBytesAsync(mainPak, [1, 2, 3]);
        var integrator = new DrgIntegrator(
            layout, () => false, source: new TestIntegrationProvider(withRuntime: false), codec: TestPakCodec.Instance);

        Func<Task> apply = () => integrator.ApplyAsync(
            DrgProfiles.DefaultName,
            [],
            force: false,
            CancellationToken.None);

        await apply.Should().ThrowAsync<DrgPakException>();
        File.Exists(layout.RuntimeFile).Should().BeFalse();
    }

    [Fact]
    public async Task ApplyWithoutProviderBuildsAPlainPak()
    {
        using var temp = new TempDirectory();
        var game = Path.Combine(temp.Path, "game");
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), game);
        var profiles = new DrgProfiles(layout);
        profiles.Create(DrgProfiles.DefaultName);
        var mainPak = layout.MainPak!;
        Directory.CreateDirectory(Path.GetDirectoryName(mainPak)!);
        using (var stream = File.Create(mainPak))
        {
            var writer = new PakBuilder()
                .Compression([PakCompression.Zlib])
                .Writer(stream, PakVersion.V11, "../../../");
            writer.WriteFile("FSD/AssetRegistry.bin", MinimalRegistry());
            writer.WriteIndex();
        }
        var integrator = new DrgIntegrator(layout, () => false, codec: TestPakCodec.Instance);

        var result = await integrator.ApplyAsync(
            DrgProfiles.DefaultName, [], force: false, CancellationToken.None);

        result.Installed.Should().BeTrue();
        File.Exists(result.PakPath).Should().BeTrue();
        File.Exists(layout.RuntimeFile).Should().BeFalse(
            "a plain pak needs no external runtime file");
        using var scratch = DrgScratch.Create(layout, "assert");
        await DrgPak.ExtractInAsync(
            TestPakCodec.Instance,
            result.PakPath,
            [
                new DrgPakExtractEntry(DrgLayout.MarkerPath, "marker.json"),
                new DrgPakExtractEntry(DrgLayout.MetaPath, "meta"),
            ],
            scratch.Root,
            scratch.Root,
            CancellationToken.None);
        File.Exists(Path.Combine(scratch.Root, "marker.json")).Should().BeTrue();
        File.Exists(Path.Combine(scratch.Root, "meta")).Should().BeTrue();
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
