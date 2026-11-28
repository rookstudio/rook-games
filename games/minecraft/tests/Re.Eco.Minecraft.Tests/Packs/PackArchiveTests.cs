using FluentAssertions;
using Re.Eco.Minecraft.Packs;

namespace Re.Eco.Minecraft.Tests.Packs;

public sealed class PackArchiveTests
{
    [Fact]
    public async Task InspectingAPathThatDoesNotExistIsRefusedWithACleanMessage()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"no-such-pack-{Guid.NewGuid():N}.mrpack");

        var act = async () => await PackArchive.InspectAsync(missing);

        await act.Should().ThrowAsync<PackResolutionException>()
            .WithMessage("*does not exist*");
    }
}
