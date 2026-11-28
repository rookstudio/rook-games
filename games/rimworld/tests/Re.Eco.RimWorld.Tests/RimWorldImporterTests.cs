using FluentAssertions;

namespace Re.Eco.RimWorld.Tests;

/// <summary>Importing is the one place the launcher copies third-party content into the game. It
/// allows one wrapper directory but refuses traversal, absolute paths, links and existing targets.</summary>
public sealed class RimWorldImporterTests : IDisposable
{
    private readonly TestTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public void ImportsAZipWithOneWrapperDirectory()
    {
        var game = _tree.CreateGame();
        var mods = Path.Combine(game, "Mods");
        var zip = _tree.Combine("package.zip");
        TestTree.CreateZip(zip, [
            ("Wrapper/Mod/About/About.xml",
                TestTree.AboutXml("author.zipmod", "Zip Mod")),
            ("Wrapper/Mod/Defs/Thing.xml", "<Defs />"),
        ]);

        var result = new RimWorldModImporter(mods).Import(zip, name: null);

        result.Extracted.Should().BeTrue();
        result.PackageId.Should().Be("author.zipmod");
        result.Name.Should().Be("Zip Mod");
        var target = Path.Combine(mods, "Zip Mod");
        result.TargetDir.Should().Be(Path.GetFullPath(target));
        File.Exists(Path.Combine(target, "About", "About.xml")).Should().BeTrue();
        File.Exists(Path.Combine(target, "Defs", "Thing.xml")).Should().BeTrue();
        Directory.Exists(Path.Combine(mods, "Wrapper")).Should().BeFalse();
    }

    [Fact]
    public void ImportingADirectoryCopiesTheModRootOnly()
    {
        var game = _tree.CreateGame();
        var source = _tree.Combine("downloaded", "Author", "DirectoryMod");
        Directory.CreateDirectory(Path.Combine(source, "About"));
        File.WriteAllText(
            Path.Combine(source, "About", "About.xml"),
            TestTree.AboutXml("author.dirmod", "Directory Mod"));
        File.WriteAllText(Path.Combine(source, "readme.txt"), "hello");

        var result = new RimWorldModImporter(Path.Combine(game, "Mods"))
            .Import(_tree.Combine("downloaded"), name: "Renamed");

        result.Extracted.Should().BeFalse();
        result.TargetDir.Should().Be(Path.GetFullPath(Path.Combine(game, "Mods", "Renamed")));
        File.Exists(Path.Combine(result.TargetDir, "readme.txt")).Should().BeTrue();
        File.Exists(Path.Combine(result.TargetDir, "About", "About.xml")).Should().BeTrue();
    }

    [Fact]
    public void RejectsZipSlipAndWritesNothingOutsideTheModsDirectory()
    {
        var game = _tree.CreateGame();
        var mods = Path.Combine(game, "Mods");
        var zip = _tree.Combine("evil.zip");
        TestTree.CreateZip(zip, [
            ("About/About.xml", TestTree.AboutXml("author.evil", "Evil")),
            ("../escaped.txt", "nope"),
        ]);
        var escape = _tree.Combine("escaped.txt");

        var import = () => new RimWorldModImporter(mods).Import(zip, name: null);

        import.Should().Throw<InvalidOperationException>().WithMessage("*..*");
        File.Exists(escape).Should().BeFalse();
        Directory.Exists(mods).Should().BeFalse();
    }

    [Fact]
    public void RejectsAnAbsoluteArchiveEntry()
    {
        var game = _tree.CreateGame();
        var zip = _tree.Combine("absolute.zip");
        TestTree.CreateZip(zip, [
            ("/tmp/absolute.txt", "nope"),
            ("About/About.xml", TestTree.AboutXml("author.absolute", "Absolute")),
        ]);

        var import = () => new RimWorldModImporter(Path.Combine(game, "Mods"))
            .Import(zip, name: null);

        import.Should().Throw<InvalidOperationException>().WithMessage("*absolute*");
    }

    [Fact]
    public void RefusesAnExistingTarget()
    {
        var game = _tree.CreateGame();
        Directory.CreateDirectory(Path.Combine(game, "Mods", "Existing"));
        var zip = _tree.Combine("package.zip");
        TestTree.CreateZip(zip, [
            ("About/About.xml", TestTree.AboutXml("author.existing", "Existing")),
        ]);

        var import = () => new RimWorldModImporter(Path.Combine(game, "Mods"))
            .Import(zip, name: "Existing");

        import.Should().Throw<InvalidOperationException>().WithMessage("*already exists*");
    }

    [Fact]
    public void RefusesAZipWithMoreThanOneModRoot()
    {
        var game = _tree.CreateGame();
        var zip = _tree.Combine("two.zip");
        TestTree.CreateZip(zip, [
            ("One/About/About.xml", TestTree.AboutXml("author.one", "One")),
            ("Two/About/About.xml", TestTree.AboutXml("author.two", "Two")),
        ]);

        var import = () => new RimWorldModImporter(Path.Combine(game, "Mods"))
            .Import(zip, name: null);

        import.Should().Throw<InvalidOperationException>().WithMessage("*more than one mod root*");
    }
}
