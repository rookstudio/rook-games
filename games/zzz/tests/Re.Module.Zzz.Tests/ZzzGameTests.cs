using Re.Module.HoYo.Tests;

namespace Re.Module.Zzz.Tests;

public sealed class ZzzGameTests : HoYoGameTests
{
    protected override HoYoModuleTestProfile Profile => ZzzTestProfile.Instance;

    [Fact]
    public void DescriptorCarriesTheVerifiedGlobalZzzFacts() => AssertDescriptorFacts();

    [Fact]
    public void UserDataIsNotClaimedWhenTheCompanyFolderVaries() => AssertUserDataAndDefaultRoots();
}
