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
        var order = () => MinecraftContentPacks.SetResourceIndex(temp.Path, "MyPack.zip", 0);
        order.Should().Throw<InvalidDataException>();
        File.ReadAllText(options).Should().Be(original);
    }

    [Fact]
    public void Reorders_resource_packs_and_preserves_unknown_entries()
    {
        using var temp = new TempDirectory();
        var directory = Directory.CreateDirectory(
            Path.Combine(temp.Path, "resourcepacks")).FullName;
        WritePack(Path.Combine(directory, "First.zip"), 22, "First");
        WritePack(Path.Combine(directory, "Second.zip"), 22, "Second");
        var options = Path.Combine(temp.Path, "options.txt");
        File.WriteAllText(
            options,
            "fov:0.5\nresourcePacks:[\"vanilla\",\"file/First.zip\",\"feature/one\","
            + "\"file/Second.zip\",\"feature/two\"]\n");

        MinecraftContentPacks.SetResourceIndex(temp.Path, "Second.zip", 1);

        File.ReadAllText(options).Should().Be(
            "fov:0.5\nresourcePacks:[\"vanilla\",\"file/Second.zip\",\"file/First.zip\","
            + "\"feature/one\",\"feature/two\"]\n");

        var outOfRange = () => MinecraftContentPacks.SetResourceIndex(
            temp.Path, "First.zip", 5);
        outOfRange.Should().Throw<ArgumentOutOfRangeException>();
        File.ReadAllText(options).Should().Be(
            "fov:0.5\nresourcePacks:[\"vanilla\",\"file/Second.zip\",\"file/First.zip\","
            + "\"feature/one\",\"feature/two\"]\n");
    }

    [Fact]
    public void Refuses_to_order_a_resource_pack_that_is_disabled_or_missing()
    {
        using var temp = new TempDirectory();
        var directory = Directory.CreateDirectory(
            Path.Combine(temp.Path, "resourcepacks")).FullName;
        WritePack(Path.Combine(directory, "First.zip"), 22, "First");
        WritePack(Path.Combine(directory, "Second.zip"), 22, "Second");
        var options = Path.Combine(temp.Path, "options.txt");
        const string original = "resourcePacks:[\"vanilla\",\"file/First.zip\"]\n";
        File.WriteAllText(options, original);

        var disabled = () => MinecraftContentPacks.SetResourceIndex(
            temp.Path, "Second.zip", 0);
        disabled.Should().Throw<InvalidOperationException>();

        var missing = () => MinecraftContentPacks.SetResourceIndex(
            temp.Path, "Missing.zip", 0);
        missing.Should().Throw<FileNotFoundException>();
        File.ReadAllText(options).Should().Be(original);
    }

    [Fact]
    public void Refuses_to_order_when_resource_packs_is_not_an_array()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(temp.Path, "resourcepacks"));
        WritePack(Path.Combine(temp.Path, "resourcepacks", "MyPack.zip"), 22, "A test pack");
        var options = Path.Combine(temp.Path, "options.txt");
        const string original = "resourcePacks:\"not-an-array\"\n";
        File.WriteAllText(options, original);

        var order = () => MinecraftContentPacks.SetResourceIndex(temp.Path, "MyPack.zip", 0);

        order.Should().Throw<InvalidDataException>();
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
    public void Selects_and_disables_shaders_through_iris()
    {
        using var temp = new TempDirectory();
        var directory = Directory.CreateDirectory(Path.Combine(temp.Path, "shaderpacks")).FullName;
        File.WriteAllBytes(Path.Combine(directory, "Complementary.zip"), [1, 2, 3]);
        var config = Directory.CreateDirectory(Path.Combine(temp.Path, "config")).FullName;
        var iris = Path.Combine(config, "iris.properties");
        File.WriteAllText(iris, "shaderPack=Old.zip\r\nenableShaders=false\r\nother=keep\r\n");

        MinecraftContentPacks.SelectShader(temp.Path, "Complementary.zip");

        File.ReadAllText(iris).Should().Be(
            "shaderPack=Complementary.zip\r\nenableShaders=true\r\nother=keep\r\n");
        MinecraftContentPacks.List(temp.Path, ContentPackKind.Shader)
            .Single(pack => pack.Name == "Complementary.zip").Enabled.Should().BeTrue();

        MinecraftContentPacks.DisableShader(temp.Path);

        File.ReadAllText(iris).Should().Be(
            "shaderPack=Complementary.zip\r\nenableShaders=false\r\nother=keep\r\n");
        MinecraftContentPacks.List(temp.Path, ContentPackKind.Shader)
            .Single(pack => pack.Name == "Complementary.zip").Enabled.Should().BeFalse();
    }

    [Fact]
    public void Selects_and_disables_shaders_through_optifine()
    {
        using var temp = new TempDirectory();
        var directory = Directory.CreateDirectory(Path.Combine(temp.Path, "shaderpacks")).FullName;
        File.WriteAllBytes(Path.Combine(directory, "Complementary.zip"), [1, 2, 3]);
        var options = Path.Combine(temp.Path, "optionsshaders.txt");
        File.WriteAllText(options, "shaderPack=Old.zip\nother=keep\n");

        MinecraftContentPacks.SelectShader(temp.Path, "Complementary.zip");

        File.ReadAllText(options).Should().Be(
            "shaderPack=Complementary.zip\nother=keep\n");
        MinecraftContentPacks.List(temp.Path, ContentPackKind.Shader)
            .Single(pack => pack.Name == "Complementary.zip").Enabled.Should().BeTrue();

        MinecraftContentPacks.DisableShader(temp.Path);

        File.ReadAllText(options).Should().Be("shaderPack=\nother=keep\n");
        MinecraftContentPacks.List(temp.Path, ContentPackKind.Shader)
            .Single(pack => pack.Name == "Complementary.zip").Enabled.Should().BeFalse();
    }

    [Fact]
    public void Prefers_iris_when_both_shader_options_exist()
    {
        using var temp = new TempDirectory();
        var directory = Directory.CreateDirectory(Path.Combine(temp.Path, "shaderpacks")).FullName;
        File.WriteAllBytes(Path.Combine(directory, "Iris.zip"), [1]);
        File.WriteAllBytes(Path.Combine(directory, "OptiFine.zip"), [2]);
        var optifine = Path.Combine(temp.Path, "optionsshaders.txt");
        File.WriteAllText(optifine, "shaderPack=OptiFine.zip\n");
        var config = Directory.CreateDirectory(Path.Combine(temp.Path, "config")).FullName;
        var iris = Path.Combine(config, "iris.properties");
        File.WriteAllText(iris, "shaderPack=Iris.zip\nenableShaders=true\n");

        var packs = MinecraftContentPacks.List(temp.Path, ContentPackKind.Shader);

        packs.Single(pack => pack.Name == "Iris.zip").Enabled.Should().BeTrue();
        packs.Single(pack => pack.Name == "OptiFine.zip").Enabled.Should().BeFalse();

        MinecraftContentPacks.SelectShader(temp.Path, "Iris.zip");

        File.ReadAllText(iris).Should().Be(
            "shaderPack=Iris.zip\nenableShaders=true\n");
        File.ReadAllText(optifine).Should().Be("shaderPack=OptiFine.zip\n");
    }

    [Fact]
    public void Refuses_to_select_a_shader_without_an_options_file()
    {
        using var temp = new TempDirectory();
        var directory = Directory.CreateDirectory(Path.Combine(temp.Path, "shaderpacks")).FullName;
        File.WriteAllBytes(Path.Combine(directory, "Complementary.zip"), [1, 2, 3]);

        var select = () => MinecraftContentPacks.SelectShader(temp.Path, "Complementary.zip");

        var refusal = select.Should().Throw<MinecraftShaderSelectionException>().Which;
        refusal.Code.Should().Be(MinecraftContentPacks.ShaderSelectionErrorCode);
        refusal.Message.Should().Contain("Iris").And.Contain("OptiFine");
        Directory.Exists(Path.Combine(temp.Path, "config")).Should().BeFalse();
        File.Exists(Path.Combine(temp.Path, "optionsshaders.txt")).Should().BeFalse();

        var disable = () => MinecraftContentPacks.DisableShader(temp.Path);
        disable.Should().Throw<MinecraftShaderSelectionException>();
    }

    [Fact]
    public void Refuses_to_select_a_missing_shader_pack()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(temp.Path, "shaderpacks"));
        var options = Path.Combine(temp.Path, "optionsshaders.txt");
        const string original = "shaderPack=Old.zip\n";
        File.WriteAllText(options, original);

        var select = () => MinecraftContentPacks.SelectShader(temp.Path, "Missing.zip");

        select.Should().Throw<FileNotFoundException>();
        File.ReadAllText(options).Should().Be(original);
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
