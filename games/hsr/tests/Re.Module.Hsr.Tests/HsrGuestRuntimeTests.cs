using Re.Module.HoYo.Tests;

namespace Re.Module.Hsr.Tests;

public sealed class HsrGuestRuntimeTests : HoYoGuestRuntimeTests
{
    protected override HoYoModuleTestProfile Profile => HsrTestProfile.Instance;
}
