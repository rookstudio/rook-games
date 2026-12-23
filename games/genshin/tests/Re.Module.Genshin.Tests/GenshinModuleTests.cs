using Re.Module.HoYo.Tests;

namespace Re.Module.Genshin.Tests;

public sealed class GenshinModuleTests : HoYoModuleTests
{
    protected override HoYoModuleTestProfile Profile => GenshinTestProfile.Instance;

    [Fact]
    public void DeclaresTheGenshinCommandRoot() => AssertCommandRoot();

    [Fact]
    public void EveryCommandUsesTheGenshinProductNamespace() => AssertProductNamespace();

    [Fact]
    public Task GameStatusPublishesTheMandatoryHoyoCapability() => AssertGameStatusAsync();

    [Fact]
    public Task TheHypBranchSuppliesTheAvailableVersion() =>
        AssertHypBranchSuppliesTheAvailableVersionAsync();
}
