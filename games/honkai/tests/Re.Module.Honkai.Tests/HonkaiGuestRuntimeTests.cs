using System.Text.Json;
using FluentAssertions;
using Re.Module.HoYo.Tests;
using Re.Sandbox.Guest;

namespace Re.Module.Honkai.Tests;

public sealed class HonkaiGuestRuntimeTests : HoYoGuestRuntimeTests
{
    protected override HoYoModuleTestProfile Profile => HonkaiTestProfile.Instance;

    [Fact]
    public async Task GuestRuntime_SteamHandoffFailsClosedWithoutWindowsRegistryDiscovery()
    {
        using var temp = new TempRoot(Profile);
        var transport = new FakeGuestHostTransport(Profile);
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp, isWindows: true).ToJson(), transport);

        var status = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/honkai.status","input":{}}"""));
        status.GetProperty("payload").GetProperty("installation").ValueKind
            .Should().Be(JsonValueKind.Null);
        status.GetProperty("payload").GetProperty("steamInstall").GetBoolean().Should().BeFalse();

        var play = SuccessValue(await runtime.InvokeCommandJsonAsync(
            """{"commandId":"re.product/honkai.play","values":{"allow-launch":true}}"""));
        play.GetProperty("succeeded").GetBoolean().Should().BeFalse();
        play.GetProperty("error").GetProperty("code").GetString().Should().Be("honkai.not-installed");
        transport.Calls.Should().NotContain(call => call.Operation == "external.handoff");
        transport.Calls.Should().NotContain(call => call.Operation == "process-session.start");
    }
}
