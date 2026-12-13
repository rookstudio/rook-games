using System.IO.Compression;
using System.Text;
using FluentAssertions;

namespace Re.Eco.Sunrise.Tests;

/// <summary>The local content reader follows the game's own installed-mod shapes: a <c>.smod</c>
/// zip or a folder holding <c>sunrise-mod.toml</c>, and <c>sunrise-mods.txt</c> switches where an
/// explicit line wins and a missing line falls back to the manifest default.</summary>
public sealed class SunriseContentTests
{
    [Fact]
    public void ReadsManifestsSwitchesAndUnreadableFiles()
    {
        var root = TestRoot();
        try
        {
            var content = Path.Combine(root, SunriseMods.ContentDirectory);
            var native = Path.Combine(root, SunriseMods.NativeDirectory);
            Directory.CreateDirectory(content);
            Directory.CreateDirectory(native);

            WriteMod(content, "zoom.smod", """
                id = "zoom"
                name = "Zoom"
                version = "1.2.0"
                side = "both"

                [dependencies]
                base = "^1"
                lib = { version = "1.0", optional = true }
                """);

            WriteFolderMod(content, "folder_mod", """
                id = 'folder_mod'
                name = 'Folder Mod'
                version = '0.1'
                side = 'client'
                """);

            WriteFolderMod(native, "native_mod", """
                id = "native_mod"
                name = "Native Mod"
                version = "2.0.0"
                """);

            File.WriteAllText(Path.Combine(content, "broken.smod"), "not a zip");
            File.WriteAllText(
                Path.Combine(root, SunriseMods.EnabledFile),
                """
                # player choices
                mod.zoom:true
                mod.folder_mod:false
                key.zoom.zoom:key.keyboard.z
                """);

            var mods = SunriseMods.Read(root);

            mods.Should().HaveCount(4);
            var zoom = mods.Single(mod => mod.Id == "zoom");
            zoom.Name.Should().Be("Zoom");
            zoom.Version.Should().Be("1.2.0");
            zoom.Source.Should().Be("content");
            zoom.Enabled.Should().BeTrue();
            zoom.Dependencies.Should().Equal("base", "lib");
            zoom.Side.Should().Be("both");

            var folder = mods.Single(mod => mod.Id == "folder_mod");
            folder.Enabled.Should().BeFalse("an explicit false wins over the manifest default");
            folder.Side.Should().Be("client");

            var nativeMod = mods.Single(mod => mod.Id == "native_mod");
            nativeMod.Source.Should().Be("native");
            nativeMod.Enabled.Should().BeTrue(
                "default_enabled is true when the manifest omits it");

            var broken = mods.Single(mod => mod.File == "broken.smod");
            broken.ManifestRead.Should().BeFalse();
            broken.Id.Should().Be("file:content/broken.smod");
            broken.Enabled.Should().BeFalse();

            var switches = SunriseMods.ReadSwitches(root);
            switches.Enabled.Should().Contain("zoom");
            switches.Disabled.Should().Contain("folder_mod");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task WritesSwitchesWithoutDroppingBindingsOrComments()
    {
        var root = TestRoot();
        try
        {
            var content = Path.Combine(root, SunriseMods.ContentDirectory);
            Directory.CreateDirectory(content);
            WriteFolderMod(content, "zoom", """
                id = "zoom"
                name = "Zoom"
                version = "1.0.0"
                """);
            WriteFolderMod(content, "other", """
                id = "other"
                name = "Other"
                version = "2.0.0"
                """);
            var path = Path.Combine(root, SunriseMods.EnabledFile);
            File.WriteAllText(
                path,
                "# keep me\nmod.zoom:true\nkey.zoom.zoom:key.keyboard.z\n",
                Encoding.UTF8);

            await SunriseMods.WriteEnabledAsync(root, ["zoom"], enabled: false);
            var first = await File.ReadAllTextAsync(path);
            first.Should().Contain("# keep me");
            first.Should().Contain("mod.zoom:false");
            first.Should().Contain("key.zoom.zoom:key.keyboard.z");
            first.Should().NotContain("mod.other");

            await SunriseMods.WriteEnabledAsync(root, ["zoom", "other"], enabled: true);
            var second = await File.ReadAllTextAsync(path);
            second.Should().Contain("mod.zoom:true");
            second.Should().Contain("mod.other:true");
            second.Should().Contain("# keep me");
            second.Should().Contain("key.zoom.zoom:key.keyboard.z");
            second.Split("mod.zoom:", StringSplitOptions.None).Should().HaveCount(2,
                "an existing switch is replaced, not appended");

            var mods = SunriseMods.Read(root);
            mods.Single(mod => mod.Id == "zoom").Enabled.Should().BeTrue();
            mods.Single(mod => mod.Id == "other").Enabled.Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string TestRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-content-{Guid.NewGuid():n}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static void WriteFolderMod(string directory, string folder, string manifest)
    {
        var path = Path.Combine(directory, folder);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "sunrise-mod.toml"), manifest);
    }

    private static void WriteMod(string directory, string name, string manifest)
    {
        using var archive = ZipFile.Open(
            Path.Combine(directory, name), ZipArchiveMode.Create);
        var entry = archive.CreateEntry("sunrise-mod.toml", CompressionLevel.NoCompression);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(manifest);
    }
}
