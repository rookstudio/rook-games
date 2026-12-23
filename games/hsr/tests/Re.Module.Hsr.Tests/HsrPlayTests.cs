using Re.Module.HoYo.Tests;

namespace Re.Module.Hsr.Tests;

public sealed class HsrPlayTests : HoYoPlayTests
{
    protected override HoYoModuleTestProfile Profile => HsrTestProfile.Instance;
}
