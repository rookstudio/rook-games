using Re.Module.HoYo.Tests;

namespace Re.Module.Genshin.Tests;

public sealed class GenshinPlayTests : HoYoPlayTests
{
    protected override HoYoModuleTestProfile Profile => GenshinTestProfile.Instance;
}
