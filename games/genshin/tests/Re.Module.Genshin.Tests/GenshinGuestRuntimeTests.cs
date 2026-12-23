using Re.Module.HoYo.Tests;

namespace Re.Module.Genshin.Tests;

public sealed class GenshinGuestRuntimeTests : HoYoGuestRuntimeTests
{
    protected override HoYoModuleTestProfile Profile => GenshinTestProfile.Instance;
}
