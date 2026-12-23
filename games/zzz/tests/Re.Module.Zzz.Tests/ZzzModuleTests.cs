using Re.Module.HoYo.Tests;

namespace Re.Module.Zzz.Tests;

public sealed class ZzzModuleTests : HoYoModuleTests
{
    protected override HoYoModuleTestProfile Profile => ZzzTestProfile.Instance;

    [Fact]
    public void DeclaresTheZzzCommandRoot() => AssertCommandRoot();

    [Fact]
    public void EveryCommandUsesTheZzzProductNamespace() => AssertProductNamespace();

    [Fact]
    public Task GameStatusPublishesTheMandatoryHoyoCapability() => AssertGameStatusAsync();

    [Fact]
    public Task TheHypBranchSuppliesTheAvailableVersion() =>
        AssertHypBranchSuppliesTheAvailableVersionAsync();
}
