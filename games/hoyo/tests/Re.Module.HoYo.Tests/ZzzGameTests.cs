
namespace Re.Module.HoYo.Tests;

public sealed class ZzzGameTests : HoYoGameTests
{
    protected override HoYoModuleTestProfile Profile => ZzzTestProfile.Instance;

    [Fact]
    public void DescriptorCarriesTheVerifiedGlobalZzzFacts() => AssertDescriptorFacts();

    [Fact]
    public void UserDataIsNotClaimedWhenTheCompanyFolderVaries() => AssertUserDataAndDefaultRoots();
}
