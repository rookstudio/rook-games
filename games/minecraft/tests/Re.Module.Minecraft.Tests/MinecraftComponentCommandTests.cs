using System.IO.Compression;
using FluentAssertions;

namespace Re.Module.Minecraft.Tests;

public sealed class MinecraftComponentCommandTests
{
    [Fact]
    public async Task LocalComponentsCanBePinnedListedOrderedDisabledAndRemoved()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var jar = Path.Combine(fixture.Paths.Data, "LegacyPatch.jar");
        Directory.CreateDirectory(fixture.Paths.Data);
        using (var archive = ZipFile.Open(jar, ZipArchiveMode.Create))
        {
            using var entry = archive.CreateEntry("patch.txt").Open();
            entry.WriteByte(1);
        }

        var added = await fixture.Ok(
            "minecraft", "component", "add-local", jar,
            "--name", "LegacyPatch", "--order", "30",
            "--tweak-class", "optifine.OptiFineTweaker",
            "--jvm-args", "-Dexample=1");
        added.StandardOutput.Should().Contain("LegacyPatch").And.Contain("local.");

        var listed = await fixture.Ok("--json", "minecraft", "component", "list");
        var payload = MinecraftModuleFixture.Payload(listed.StandardOutput);
        var component = payload.GetProperty("components").EnumerateArray()
            .Single(item => item.GetProperty("source").GetString() == "local");
        var uid = component.GetProperty("uid").GetString()!;
        component.GetProperty("order").GetInt32().Should().Be(30);
        component.GetProperty("tweakers")[0].GetString().Should().Be("optifine.OptiFineTweaker");
        component.GetProperty("jar").GetString().Should().StartWith("patches/");
        File.Exists(Path.Combine(fixture.StorageRoot("demo"), component.GetProperty("jar").GetString()!))
            .Should().BeTrue();

        var disabled = await fixture.Ok("minecraft", "component", "disable", uid);
        disabled.StandardOutput.Should().Contain("disabled");
        listed = await fixture.Ok("--json", "minecraft", "component", "list");
        MinecraftModuleFixture.Payload(listed.StandardOutput)
            .GetProperty("components").EnumerateArray()
            .Single(item => item.GetProperty("uid").GetString() == uid)
            .GetProperty("enabled").GetBoolean().Should().BeFalse();

        await fixture.Ok("minecraft", "component", "enable", uid);
        await fixture.Ok("minecraft", "component", "order", uid, "5");
        listed = await fixture.Ok("--json", "minecraft", "component", "list");
        MinecraftModuleFixture.Payload(listed.StandardOutput)
            .GetProperty("components").EnumerateArray()
            .Single(item => item.GetProperty("uid").GetString() == uid)
            .GetProperty("order").GetInt32().Should().Be(5);

        var removed = await fixture.Ok("minecraft", "component", "remove", uid);
        removed.StandardOutput.Should().Contain("removed");
        listed = await fixture.Ok("--json", "minecraft", "component", "list");
        MinecraftModuleFixture.Payload(listed.StandardOutput)
            .GetProperty("components").EnumerateArray()
            .Should().NotContain(item => item.GetProperty("uid").GetString() == uid);
    }

    [Fact]
    public async Task AReservedBaseRootCannotBePinned()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");

        var run = await fixture.Host.RunAsync(
            "minecraft", "component", "add", "net.minecraft", "1.20.1");

        run.Succeeded.Should().BeFalse(
            run.StandardOutput + run.StandardError);
        (run.StandardOutput + run.StandardError).Should().Contain("base root");
    }
}
