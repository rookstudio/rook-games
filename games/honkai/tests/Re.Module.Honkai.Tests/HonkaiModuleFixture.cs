using System.Text.Json;
using Re.Module.HoYo.Tests;
using Re.Module.Testing;

namespace Re.Module.Honkai.Tests;

internal static class HonkaiModuleFixture
{
    public static Task<HoYoModuleFixture> StartAsync(bool install = true) =>
        HoYoModuleFixture.StartAsync(HonkaiTestProfile.Instance, install);

    public static JsonElement Data(ModuleRun run) => HoYoModuleFixture.Data(run);

    public static JsonElement Payload(ModuleRun run) => HoYoModuleFixture.Payload(run);

    public static JsonElement Error(ModuleRun run) => HoYoModuleFixture.Error(run);

    public static string? ErrorCode(ModuleRun run) => HoYoModuleFixture.ErrorCode(run);

    public static string? ErrorMessage(ModuleRun run) => HoYoModuleFixture.ErrorMessage(run);
}
