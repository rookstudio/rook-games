using FluentAssertions;
using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.Drg.Tests;

public sealed class DrgStorageBoundaryTests
{
    [Fact]
    public async Task DeclaresOnlyThePakDirectoryInsideTheSteamInstall()
    {
        using var temp = new TempDirectory();
        var game = Path.Combine(temp.Path, "Deep Rock Galactic");
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), game);
        var provider = new DrgStorageBoundaryProvider(layout);

        var boundary = await provider.DescribeAsync(
            new EntityRef(DrgPlugin.Kind, "default"), CancellationToken.None);

        boundary.WritableRoots.Select(root => root.Target).Should().BeEquivalentTo(
        [
            Path.GetFullPath(layout.LauncherRoot),
            Path.Combine(Path.GetFullPath(game), "FSD", "Content", "Paks"),
            Path.Combine(Path.GetFullPath(game), "FSD", "Binaries", "Win64"),
        ]);
        boundary.SealedSubtrees.Select(subtree => subtree.Reason).Should().BeEquivalentTo(
            ["drg-user-saves", "drg-game-pak", "drg-game-executable"]);
        boundary.WritableRoots.Select(root => root.Target)
            .Should().Contain(Path.GetDirectoryName(layout.RuntimeFile!));
        boundary.SealedSubtrees.Should().Contain(subtree =>
            subtree.Prefix == layout.Executable && subtree.Reason == "drg-game-executable");
    }

    [Fact]
    public async Task RefusesAnotherSubjectKind()
    {
        using var temp = new TempDirectory();
        var provider = new DrgStorageBoundaryProvider(DrgLayout.Create(temp.Path, null));
        Func<Task> describe = () => provider.DescribeAsync(
            new EntityRef("eco:not-drg/profile", "default"), CancellationToken.None);
        await describe.Should().ThrowAsync<ArgumentException>();
    }
}
