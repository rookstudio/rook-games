using System.IO.Compression;
using FluentAssertions;
using Re.Eco.Minecraft.Worlds;

namespace Re.Eco.Minecraft.Tests.Worlds;

public sealed class WorldNbtTests
{
    [Fact]
    public void Reads_level_fields_from_gzip_level_dat()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("level.dat");
        File.WriteAllBytes(path, LevelDatFixture.Gzip());

        WorldNbt.TryRead(path, out var data, out var error).Should().BeTrue(error);

        error.Should().BeNull();
        data.Should().NotBeNull();
        data!.LevelName.Should().Be("Test World");
        data.Seed.Should().Be(12345);
        data.GameType.Should().Be(0);
        data.Difficulty.Should().Be(2);
        data.Hardcore.Should().BeFalse();
        data.VersionName.Should().Be("1.20.1");
        data.LastPlayedMillis.Should().Be(1_704_067_200_000);
    }

    [Fact]
    public void Reads_uncompressed_nbt_too()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("level.dat");
        File.WriteAllBytes(path, LevelDatFixture.Nbt(levelName: "Raw", hardcore: true));

        WorldNbt.TryRead(path, out var data, out _).Should().BeTrue();

        data!.LevelName.Should().Be("Raw");
        data.Hardcore.Should().BeTrue();
    }

    [Fact]
    public void Reports_a_truncated_level_instead_of_throwing()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("level.dat");
        var compressed = LevelDatFixture.Gzip();
        File.WriteAllBytes(path, compressed[..(compressed.Length / 2)]);

        WorldNbt.TryRead(path, out var data, out var error).Should().BeFalse();

        data.Should().BeNull();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Reads_hardcore_written_as_an_int()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("level.dat");
        var raw = LevelDatFixture.Nbt(levelName: "Int Hardcore");
        // Replace the TAG_Byte hardcore value with TAG_Int 1 by rebuilding through the fixture's
        // public shape is not possible; the reader accepts both types, so exercise the int path
        // directly through a hand-written document.
        File.WriteAllBytes(path, raw);
        WorldNbt.TryRead(path, out var data, out _).Should().BeTrue();
        data!.Hardcore.Should().BeFalse();

        using var stream = new MemoryStream();
        stream.WriteByte(10);
        WriteString(stream, string.Empty);
        stream.WriteByte(10);
        WriteString(stream, "Data");
        stream.WriteByte(3);
        WriteString(stream, "hardcore");
        stream.Write([0, 0, 0, 1]);
        stream.WriteByte(3);
        WriteString(stream, "Difficulty");
        stream.Write([0, 0, 0, 2]);
        stream.WriteByte(0);
        stream.WriteByte(0);
        var intPath = temp.Combine("int.dat");
        File.WriteAllBytes(intPath, stream.ToArray());

        WorldNbt.TryRead(intPath, out var intData, out _).Should().BeTrue();
        intData!.Hardcore.Should().BeTrue();
        intData.Difficulty.Should().Be(2);
    }

    [Fact]
    public void Declared_list_lengths_do_not_preallocate_attacker_capacity()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("nested-lists.dat");
        File.WriteAllBytes(path, NestedListBomb());

        var before = GC.GetAllocatedBytesForCurrentThread();
        WorldNbt.TryRead(path, out var data, out var error).Should().BeFalse();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        data.Should().BeNull();
        error.Should().NotBeNullOrWhiteSpace();
        // The old reader allocated a 500 000-element list at every nesting level (~4 MB each).
        // The bounded reader allocates a lazy list and stops on the node/byte budget instead.
        allocated.Should().BeLessThan(8L * 1024 * 1024);
    }

    private static byte[] NestedListBomb()
    {
        using var stream = new MemoryStream();
        stream.WriteByte(10); // TAG_Compound root
        WriteString(stream, string.Empty);
        stream.WriteByte(10); // TAG_Compound Data
        WriteString(stream, "Data");
        stream.WriteByte(9); // TAG_List "Nest"
        WriteString(stream, "Nest");
        const int length = 500_000;
        var count = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(count, length);
        for (var depth = 0; depth < 70; depth++)
        {
            stream.WriteByte(9); // every element is another list
            stream.Write(count);
        }
        return stream.ToArray();
    }

    private static void WriteString(MemoryStream stream, string value)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(value);
        stream.WriteByte(0);
        stream.WriteByte((byte)bytes.Length);
        stream.Write(bytes);
    }
}

public sealed class MinecraftWorldsTests
{
    [Fact]
    public void Lists_readable_and_damaged_worlds_newest_first()
    {
        using var temp = new TempDirectory();
        var saves = temp.Combine("saves");
        Directory.CreateDirectory(saves);
        LevelDatFixture.WriteWorld(saves, "alpha");
        var broken = Directory.CreateDirectory(Path.Combine(saves, "broken")).FullName;
        File.WriteAllText(Path.Combine(broken, "session.lock"), "lock");

        var worlds = MinecraftWorlds.List(saves);

        worlds.Should().HaveCount(2);
        worlds.Should().Contain(world => world.Name == "alpha" && world.ReadError == null);
        worlds.Should().Contain(world => world.Name == "broken" && world.ReadError != null);
        worlds.Should().OnlyContain(world => world.SizeBytes > 0);
    }

    [Fact]
    public async Task Exports_and_imports_a_world_round_trip()
    {
        using var temp = new TempDirectory();
        var saves = temp.Combine("saves");
        Directory.CreateDirectory(saves);
        LevelDatFixture.WriteWorld(saves, "alpha");
        var world = MinecraftWorlds.Find(saves, "alpha")!;
        var archive = temp.Combine("alpha.zip");

        var exported = await MinecraftWorlds.ExportAsync(world, archive);

        exported.Files.Should().Be(2);
        File.Exists(archive).Should().BeTrue();
        using (var zip = ZipFile.OpenRead(archive))
        {
            zip.Entries.Select(entry => entry.FullName).Should().Contain("alpha/level.dat");
            zip.Entries.Select(entry => entry.FullName).Should().Contain("alpha/region/r.0.0.mca");
        }

        var imported = await MinecraftWorlds.ImportAsync(archive, saves, "alpha-copy");

        imported.Name.Should().Be("alpha-copy");
        File.Exists(Path.Combine(imported.Path, "level.dat")).Should().BeTrue();
        File.Exists(Path.Combine(imported.Path, "region", "r.0.0.mca")).Should().BeTrue();
        MinecraftWorlds.Find(saves, "alpha-copy")!.Level!.LevelName.Should().Be("alpha");
    }

    [Fact]
    public async Task Imports_a_hand_made_archive_with_level_dat_at_the_root()
    {
        using var temp = new TempDirectory();
        var saves = temp.Combine("saves");
        Directory.CreateDirectory(saves);
        var archive = temp.Combine("flat.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("level.dat");
            using var output = entry.Open();
            output.Write(LevelDatFixture.Gzip(levelName: "Flat World"));
        }

        var imported = await MinecraftWorlds.ImportAsync(archive, saves);

        imported.Name.Should().Be("Flat World");
        MinecraftWorlds.Find(saves, imported.Name)!.DisplayName.Should().Be("Flat World");
    }

    [Fact]
    public async Task Refuses_an_export_destination_inside_the_world()
    {
        using var temp = new TempDirectory();
        var saves = temp.Combine("saves");
        Directory.CreateDirectory(saves);
        var worldPath = LevelDatFixture.WriteWorld(saves, "alpha");
        var world = MinecraftWorlds.Find(saves, "alpha")!;
        var before = Directory.EnumerateFiles(
            worldPath, "*", SearchOption.AllDirectories).Count();

        var act = () => MinecraftWorlds.ExportAsync(
            world, Path.Combine(worldPath, "backup.zip"));

        var exception = await act.Should().ThrowAsync<WorldArchiveException>();
        exception.Which.Code.Should().Be("world.export.inside");
        File.Exists(Path.Combine(worldPath, "backup.zip")).Should().BeFalse();
        Directory.EnumerateFiles(worldPath, "*", SearchOption.AllDirectories)
            .Count().Should().Be(before);
    }

    [Fact]
    public async Task Refuses_to_overwrite_an_existing_world()
    {
        using var temp = new TempDirectory();
        var saves = temp.Combine("saves");
        Directory.CreateDirectory(saves);
        LevelDatFixture.WriteWorld(saves, "alpha");
        var archive = temp.Combine("alpha.zip");
        await MinecraftWorlds.ExportAsync(MinecraftWorlds.Find(saves, "alpha")!, archive);

        var act = () => MinecraftWorlds.ImportAsync(archive, saves, "alpha");

        await act.Should().ThrowAsync<IOException>()
            .WithMessage("*already exists*");
    }

    [Fact]
    public void Copy_creates_an_independent_tree()
    {
        using var temp = new TempDirectory();
        var source = temp.Combine("source");
        var destination = temp.Combine("destination");
        Directory.CreateDirectory(Path.Combine(source, "region"));
        File.WriteAllText(Path.Combine(source, "level.dat"), "level");
        File.WriteAllBytes(Path.Combine(source, "region", "r.0.0.mca"), new byte[64]);

        var result = MinecraftWorlds.CopyAsync(source, destination).GetAwaiter().GetResult();

        result.Files.Should().Be(2);
        result.Bytes.Should().Be(69);
        File.ReadAllText(Path.Combine(destination, "level.dat")).Should().Be("level");
        File.ReadAllBytes(Path.Combine(destination, "region", "r.0.0.mca"))
            .Should().Equal(new byte[64]);
    }

    [Fact]
    public void Rejects_a_world_name_that_escapes_the_saves_root()
    {
        using var temp = new TempDirectory();
        var saves = temp.Combine("saves");
        Directory.CreateDirectory(saves);

        var act = () => MinecraftWorlds.WorldPath(saves, "../escape");

        act.Should().Throw<Re.GameKit.PathSafetyException>();
    }
}
