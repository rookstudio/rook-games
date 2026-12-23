using Re.Module.HoYo.Tests;

namespace Re.Module.Hsr.Tests;

public sealed class HsrModuleTests : HoYoModuleTests
{
    protected override HoYoModuleTestProfile Profile => HsrTestProfile.Instance;

    [Fact]
    public void DeclaresTheHsrCommandRoot() => AssertCommandRoot();

    [Fact]
    public void EveryCommandUsesTheHsrProductNamespace() => AssertProductNamespace();

    [Fact]
    public Task GameStatusPublishesTheMandatoryHoyoCapability() => AssertGameStatusAsync();

    [Fact]
    public Task TheHypBranchSuppliesTheAvailableVersion() =>
        AssertHypBranchSuppliesTheAvailableVersionAsync();
}
