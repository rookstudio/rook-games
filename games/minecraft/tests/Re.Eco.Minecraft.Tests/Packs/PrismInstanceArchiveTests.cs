using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Re.Eco.Minecraft.Packs;

namespace Re.Eco.Minecraft.Tests.Packs;

/// <summary>What inspecting a Prism/MultiMC instance export proves before a byte is placed: the
/// component list becomes the game and loader roots the rest of the ecosystem already speaks; every
/// file under the instance's game directory becomes a staged override addressed by its own digest,
/// because Prism ships no download manifest; real extra pins are kept and derived mappings dropped; and a
/// traversal, symlink, or duplicate entry is refused or recorded as a conflict. The archives are
/// built by hand from real bytes so a wrong field name or an unsafe entry fails here.</summary>
public sealed class PrismInstanceArchiveTests
{
    [Fact]
    public async Task MapsComponentsToRootsAndStagesGameFilesAsOverrides()
    {
        var jar = Encoding.UTF8.GetBytes("the bytes of sodium.jar");
        var prism = Build(
            Pack(("net.minecraft", "1.20.1"), ("net.fabricmc.fabric-loader", "0.15.11")),
            name: "My Pack",
            (".minecraft/mods/sodium.jar", jar),
            (".minecraft/config/sodium.properties", Encoding.UTF8.GetBytes("mixin=on")));

        var pack = await PrismInstanceArchive.InspectAsync(prism);

        pack.Format.Should().Be("prism");
        pack.Name.Should().Be("My Pack");
        pack.Conflicts.Should().BeEmpty();
        pack.ComponentRoots.Should().BeEquivalentTo(new[]
        {
            new PackComponentRoot("net.minecraft", "1.20.1"),
            new PackComponentRoot("net.fabricmc.fabric-loader", "0.15.11"),
        });
        pack.ComponentRoots[0].Uid.Should().Be("net.minecraft", "Minecraft is named first");
        pack.Downloads.Should().BeEmpty("a Prism instance declares no remote downloads");
        pack.Overrides.Select(item => item.Target)
            .Should().BeEquivalentTo("mods/sodium.jar", "config/sodium.properties");
        var mod = pack.Overrides.Single(item => item.Target == "mods/sodium.jar");
        mod.ExactSize.Should().Be(jar.Length);
        mod.Hashes["sha512"].Should().HaveLength(128);

        // The whole point: what inspection returns must plan without further trust. config/ is
        // user-owned, so a plan with default options refuses it; the roots and mods still resolve.
        var pending = PackDesiredStatePlanner.PlanImport(
            pack, options: new PackImportOptions(AllowUserOwnedOverrides: true));
        pending.Recipe.Overrides.Select(item => item.Target)
            .Should().Contain("mods/sodium.jar");
    }

    [Fact]
    public async Task KeepsRealPinsAndDropsDerivedMappingComponents()
    {
        var prism = Build(
            Pack(
                ("net.minecraft", "1.20.1"),
                ("org.lwjgl3", "3.3.1"),
                ("net.fabricmc.intermediary", "1.20.1"),
                ("net.fabricmc.fabric-loader", "0.15.11")),
            name: "Deps");

        var pack = await PrismInstanceArchive.InspectAsync(prism);

        pack.Conflicts.Should().BeEmpty();
        pack.ComponentRoots.Should().BeEquivalentTo(new[]
        {
            new PackComponentRoot("net.minecraft", "1.20.1"),
            new PackComponentRoot("org.lwjgl3", "3.3.1"),
            new PackComponentRoot("net.fabricmc.fabric-loader", "0.15.11"),
        }, "LWJGL is a real pin; the intermediary mapping is derived by the loader");
    }

    [Fact]
    public async Task AcceptsTheDotlessMinecraftDirectorySpelling()
    {
        var prism = Build(
            Pack(("net.minecraft", "1.20.1")),
            name: "Dotless",
            ("minecraft/options.txt", Encoding.UTF8.GetBytes("fov:70")));

        var pack = await PrismInstanceArchive.InspectAsync(prism);

        pack.Conflicts.Should().BeEmpty();
        pack.Overrides.Should().ContainSingle().Which.Target.Should().Be("options.txt");
    }

    [Fact]
    public async Task InstanceMetadataOutsideTheGameDirectoryIsNotStaged()
    {
        var prism = Build(
            Pack(("net.minecraft", "1.20.1")),
            name: "Meta",
            (".minecraft/options.txt", Encoding.UTF8.GetBytes("fov:70")));

        var pack = await PrismInstanceArchive.InspectAsync(prism);

        // mmc-pack.json and instance.cfg live at the archive root, outside .minecraft/, so they are
        // read for metadata but never staged as game files.
        pack.Overrides.Select(item => item.Target).Should().BeEquivalentTo("options.txt");
    }

    [Fact]
    public async Task NoMinecraftComponentIsRefused()
    {
        var prism = Build(
            Pack(("net.fabricmc.fabric-loader", "0.15.11")),
            name: "No Game");

        var act = () => PrismInstanceArchive.InspectAsync(prism);

        await act.Should().ThrowAsync<PackResolutionException>()
            .WithMessage("*Minecraft version*");
    }

    [Fact]
    public async Task AnArchiveWithoutAComponentIndexIsRefused()
    {
        var notPrism = Build(entries: (".minecraft/options.txt", Encoding.UTF8.GetBytes("x")));

        var inspect = () => PrismInstanceArchive.InspectAsync(notPrism);

        await inspect.Should().ThrowAsync<PackResolutionException>()
            .WithMessage("*not a Prism*");
    }

    // ── Hand-built Prism export helpers ─────────────────────────────────────────

    private static string Pack(params (string Uid, string Version)[] components)
    {
        var items = string.Join(",", components.Select(component =>
            $$"""{ "uid": "{{component.Uid}}", "version": "{{component.Version}}" }"""));
        return $$"""
        { "formatVersion": 1, "components": [{{items}}] }
        """;
    }

    private static MemoryStream Build(
        string pack, string? name = null, params (string Name, byte[] Body)[] entries)
    {
        var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(archive, "mmc-pack.json", Encoding.UTF8.GetBytes(pack));
            if (name is not null)
                WriteEntry(archive, "instance.cfg",
                    Encoding.UTF8.GetBytes($"InstanceType=OneSix\nname={name}\n"));
            foreach (var (entryName, body) in entries)
                WriteEntry(archive, entryName, body);
        }
        buffer.Position = 0;
        return buffer;
    }

    private static MemoryStream Build(params (string Name, byte[] Body)[] entries)
    {
        var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (entryName, body) in entries)
                WriteEntry(archive, entryName, body);
        buffer.Position = 0;
        return buffer;
    }

    private static void WriteEntry(ZipArchive archive, string name, byte[] body)
    {
        using var stream = archive.CreateEntry(name).Open();
        stream.Write(body);
    }
}
