using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Re.Eco.Minecraft.Content;

namespace Re.Eco.Minecraft.Tests.Content;

public sealed class MinecraftContentPacksTests
{
    [Fact]
    public void Lists_resource_pack_metadata_and_selected_state()
    {
        using var temp = new TempDirectory();
        var directory = Directory.CreateDirectory(
            Path.Combine(temp.Path, "resourcepacks")).FullName;
        WritePack(Path.Combine(directory, "MyPack.zip"), 22, "A test pack");
        File.WriteAllText(
            Path.Combine(temp.Path, "options.txt"),
            "fov:0.5\nresourcePacks:[\"vanilla\",\"file/MyPack.zip\"]\n");

        var packs = MinecraftContentPacks.List(temp.Path, ContentPackKind.Resource);

        packs.Should().ContainSingle();
        packs[0].Name.Should().Be("MyPack.zip");
        packs[0].PackFormat.Should().Be(22);
        packs[0].Description.Should().Be("A test pack");
        packs[0].Enabled.Should().BeTrue();
        packs[0].Error.Should().BeNull();
    }

    [Fact]
    public void Enables_and_disables_a_resource_pack_without_disturbing_other_options()
    {
        using var temp = new TempDirectory();
        var directory = Directory.CreateDirectory(
            Path.Combine(temp.Path, "resourcepacks")).FullName;
        WritePack(Path.Combine(directory, "MyPack.zip"), 22, "A test pack");
        var options = Path.Combine(temp.Path, "options.txt");
        File.WriteAllText(options, "fov:0.5\nresourcePacks:[\"vanilla\"]\n");

        MinecraftContentPacks.SetResourceEnabled(temp.Path, "MyPack.zip", enabled: true);

        File.ReadAllText(options).Should().Contain("fov:0.5");
        MinecraftContentPacks.List(temp.Path, ContentPackKind.Resource)[0].Enabled.Should().BeTrue();
        var enabledLine = File.ReadAllLines(options)
            .Single(line => line.StartsWith("resourcePacks:", StringComparison.Ordinal));
        enabledLine.Should().Contain("file/MyPack.zip");

        MinecraftContentPacks.SetResourceEnabled(temp.Path, "MyPack.zip", enabled: false);

        MinecraftContentPacks.List(temp.Path, ContentPackKind.Resource)[0].Enabled.Should().BeFalse();
        File.ReadAllText(options).Should().Contain("resourcePacks:[\"vanilla\"]");
    }

    [Fact]
    public void Refuses_to_rewrite_a_malformed_resource_packs_line()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(temp.Path, "resourcepacks"));
        WritePack(Path.Combine(temp.Path, "resourcepacks", "MyPack.zip"), 22, "A test pack");
        var options = Path.Combine(temp.Path, "options.txt");
        const string original = "resourcePacks:not-json\n";
        File.WriteAllText(options, original);

        var act = () => MinecraftContentPacks.SetResourceEnabled(
            temp.Path, "MyPack.zip", enabled: true);

        act.Should().Throw<InvalidDataException>();
        File.ReadAllText(options).Should().Be(original);
    }

    [Fact]
    public async Task Adds_replaces_and_removes_a_pack()
    {
        using var temp = new TempDirectory();
        var source = temp.Combine("source.zip");
        WritePack(source, 34, "Source pack");
        Directory.CreateDirectory(Path.Combine(temp.Path, "resourcepacks"));

        var added = await MinecraftContentPacks.AddAsync(
            temp.Path, ContentPackKind.Resource, source, name: "Stored", replace: false);

        added.Name.Should().Be("Stored.zip");
        File.Exists(Path.Combine(temp.Path, "resourcepacks", "Stored.zip")).Should().BeTrue();
        var act = () => MinecraftContentPacks.AddAsync(
            temp.Path, ContentPackKind.Resource, source, name: "Stored", replace: false);
        await act.Should().ThrowAsync<IOException>();

        var replaced = await MinecraftContentPacks.AddAsync(
            temp.Path, ContentPackKind.Resource, source, name: "Stored", replace: true);
        replaced.Name.Should().Be("Stored.zip");

        MinecraftContentPacks.Remove(temp.Path, ContentPackKind.Resource, "Stored.zip");
        File.Exists(Path.Combine(temp.Path, "resourcepacks", "Stored.zip")).Should().BeFalse();
    }

    [Fact]
    public void Lists_shader_packs_and_reads_the_selected_one()
    {
        using var temp = new TempDirectory();
        var directory = Directory.CreateDirectory(Path.Combine(temp.Path, "shaderpacks")).FullName;
        File.WriteAllBytes(Path.Combine(directory, "Complementary.zip"), [1, 2, 3]);
        File.WriteAllText(
            Path.Combine(temp.Path, "optionsshaders.txt"),
            "shaderPack=Complementary.zip\n");

        var packs = MinecraftContentPacks.List(temp.Path, ContentPackKind.Shader);

        packs.Should().ContainSingle();
        packs[0].Name.Should().Be("Complementary.zip");
        packs[0].Enabled.Should().BeTrue();
        packs[0].PackFormat.Should().BeNull();
    }

    [Fact]
    public void Rejects_a_pack_name_that_escapes_the_directory()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(temp.Path, "resourcepacks"));

        var act = () => MinecraftContentPacks.Remove(
            temp.Path, ContentPackKind.Resource, "../escape.zip");

        act.Should().Throw<Re.GameKit.PathSafetyException>();
    }

    private static void WritePack(string path, int format, string description)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("pack.mcmeta");
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(
            "{\"pack\":{\"pack_format\":" + format + ",\"description\":\""
            + description + "\"}}");
    }
}
