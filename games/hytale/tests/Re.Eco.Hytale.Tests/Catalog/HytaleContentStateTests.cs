using FluentAssertions;

namespace Re.Eco.Hytale.Tests.Catalog;

public sealed class HytaleContentStateTests
{
    [Fact]
    public void WriteRefusesACorruptLock()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, _, _) = TestTree.Instance(root);
            var store = new HytaleContentState(state);
            var path = store.PathFor("play");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{ not json");

            var write = () => store.Write("play", HytaleContentLock.Empty);

            write.Should().Throw<HytaleException>().WithMessage("*cannot be read*");
            File.ReadAllText(path).Should().Be("{ not json");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void WriteReplacesAMissingLock()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, _, _) = TestTree.Instance(root);
            var store = new HytaleContentState(state);

            store.Write("play", HytaleContentLock.Empty);

            var (document, status, _) = store.ReadWithStatus("play");
            status.Should().Be(HytaleContentLockStatus.Valid);
            document.Entries.Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
