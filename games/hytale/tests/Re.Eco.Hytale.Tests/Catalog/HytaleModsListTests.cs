using FluentAssertions;

namespace Re.Eco.Hytale.Tests.Catalog;

public sealed class HytaleModsListTests
{
    [Fact]
    public void ListsDisabledFilesAndDirectoriesAsDisabled()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var mods = HytaleLayout.Mods(instance.UserDataDirectory);
            Directory.CreateDirectory(mods);
            File.WriteAllBytes(
                Path.Combine(mods, "alpha.jar.disabled"),
                CatalogFixtures.Archive("Test", "Alpha", "1.0"));
            var folder = Path.Combine(mods, "Beta.disabled");
            Directory.CreateDirectory(folder);
            File.WriteAllText(
                Path.Combine(folder, "manifest.json"),
                """{"Group":"Test","Name":"Beta","Version":"1.0"}""");

            var listed = new HytaleMods(game).List(instance);

            listed.Should().HaveCount(2);
            listed.Should().ContainSingle(mod =>
                mod.File == "alpha.jar.disabled" && !mod.Enabled && mod.Readable);
            listed.Should().ContainSingle(mod =>
                mod.File == "Beta.disabled" && !mod.Enabled && mod.Readable);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
