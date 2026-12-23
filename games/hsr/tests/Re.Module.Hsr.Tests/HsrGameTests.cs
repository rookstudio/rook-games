using Re.Module.HoYo.Tests;

namespace Re.Module.Hsr.Tests;

public sealed class HsrGameTests : HoYoGameTests
{
    protected override HoYoModuleTestProfile Profile => HsrTestProfile.Instance;

    [Fact]
    public void DescriptorCarriesTheVerifiedGlobalHsrFacts() => AssertDescriptorFacts();

    [Fact]
    public void UserDataAndDefaultRootsAreHsrSpecific() => AssertUserDataAndDefaultRoots();
}
