using Re.Module.HoYo.Tests;

namespace Re.Module.Zzz.Tests;

public sealed class ZzzGuestRuntimeTests : HoYoGuestRuntimeTests
{
    protected override HoYoModuleTestProfile Profile => ZzzTestProfile.Instance;
}
