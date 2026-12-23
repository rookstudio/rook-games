using Re.Module.HoYo.Tests;

namespace Re.Module.Genshin.Tests;

public sealed class GenshinGameTests : HoYoGameTests
{
    protected override HoYoModuleTestProfile Profile => GenshinTestProfile.Instance;

    [Fact]
    public void DescriptorCarriesTheVerifiedGlobalGenshinFacts() => AssertDescriptorFacts();

    [Fact]
    public void UserDataAndDefaultRootsAreGenshinSpecific() => AssertUserDataAndDefaultRoots();
}
