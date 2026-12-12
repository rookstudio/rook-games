using System.Text.Json;
using FluentAssertions;

namespace Re.Module.Minecraft.Tests;

/// <summary>The durable defaults surface: a fresh install reports the built-ins, a saved set is
/// what every new instance inherits, and the same validation an instance's launch settings go
/// through refuses an impossible default instead of storing it.</summary>
public sealed class MinecraftDefaultsTests
{
    [Fact]
    public async Task Show_reports_the_built_ins_before_any_default_is_stored()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var run = await fixture.Ok("--json", "minecraft", "defaults", "show");

        var payload = MinecraftModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("minimumMemoryMiB").GetInt32().Should().Be(512);
        payload.GetProperty("maximumMemoryMiB").GetInt32().Should().Be(4096);
        payload.GetProperty("width").GetInt32().Should().Be(854);
        payload.GetProperty("height").GetInt32().Should().Be(480);
        payload.GetProperty("fullscreen").GetBoolean().Should().BeFalse();
        payload.GetProperty("extraJvmArguments").GetArrayLength().Should().Be(0);
        payload.GetProperty("javaMode").GetString().Should().Be("automatic");
        payload.GetProperty("javaTarget").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Set_then_create_inherits_the_stored_defaults()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var set = await fixture.Ok(
            "--json", "minecraft", "defaults", "set",
            "--min-memory", "1024",
            "--max-memory", "8192",
            "--width", "1280",
            "--height", "720",
            "--fullscreen",
            "--jvm-args", "-XX:+UseZGC -Dexample=true",
            "--java", "managed");

        // The set result carries the settled values, so a caller does not have to run show after it.
        var saved = MinecraftModuleFixture.Payload(set.StandardOutput);
        saved.GetProperty("minimumMemoryMiB").GetInt32().Should().Be(1024);
        saved.GetProperty("maximumMemoryMiB").GetInt32().Should().Be(8192);
        saved.GetProperty("width").GetInt32().Should().Be(1280);
        saved.GetProperty("height").GetInt32().Should().Be(720);
        saved.GetProperty("fullscreen").GetBoolean().Should().BeTrue();
        saved.GetProperty("extraJvmArguments").EnumerateArray()
            .Select(argument => argument.GetString())
            .Should().Equal("-XX:+UseZGC", "-Dexample=true");
        saved.GetProperty("javaMode").GetString().Should().Be("managed");
        saved.GetProperty("javaTarget").ValueKind.Should().Be(JsonValueKind.Null);

        await fixture.CreateInstanceAsync("Demo");
        var show = await fixture.Ok("--json", "minecraft", "instance", "show", "Demo");
        var instance = MinecraftModuleFixture.Payload(show.StandardOutput);
        var facts = instance.GetProperty("facts");
        facts.GetProperty("memory").GetString().Should().Be("1024-8192 MiB");
        facts.GetProperty("window").GetString().Should().Be("1280x720 (fullscreen)");
        facts.GetProperty("jvmArgs").GetString().Should().Be("-XX:+UseZGC -Dexample=true");
        facts.GetProperty("java").GetString().Should().Be("managed");
    }

    [Fact]
    public async Task Set_keeps_every_omitted_default_and_clears_jvm_args_only_when_empty()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.Ok(
            "minecraft", "defaults", "set",
            "--max-memory", "8192", "--jvm-args", "-XX:+UseZGC");

        var partial = await fixture.Ok(
            "--json", "minecraft", "defaults", "set", "--width", "1024");

        var payload = MinecraftModuleFixture.Payload(partial.StandardOutput);
        payload.GetProperty("maximumMemoryMiB").GetInt32().Should().Be(8192);
        payload.GetProperty("width").GetInt32().Should().Be(1024);
        payload.GetProperty("height").GetInt32().Should().Be(480);
        payload.GetProperty("extraJvmArguments").GetArrayLength().Should().Be(1);

        var cleared = await fixture.Ok(
            "--json", "minecraft", "defaults", "set", "--jvm-args", "");

        MinecraftModuleFixture.Payload(cleared.StandardOutput)
            .GetProperty("extraJvmArguments").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Set_refuses_impossible_values_without_changing_the_stored_defaults()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.Ok("minecraft", "defaults", "set", "--max-memory", "8192");

        var inverted = await fixture.Host.RunAsync(
            "minecraft", "defaults", "set", "--min-memory", "8192", "--max-memory", "4096");
        var badJava = await fixture.Host.RunAsync(
            "minecraft", "defaults", "set", "--java", "relative/java");
        var bothModes = await fixture.Host.RunAsync(
            "minecraft", "defaults", "set", "--fullscreen", "--windowed");

        inverted.Succeeded.Should().BeFalse();
        (inverted.StandardOutput + inverted.StandardError)
            .Should().Contain("memory and dimensions");
        badJava.Succeeded.Should().BeFalse();
        (badJava.StandardOutput + badJava.StandardError)
            .Should().Contain("absolute path");
        bothModes.Succeeded.Should().BeFalse();
        (bothModes.StandardOutput + bothModes.StandardError)
            .Should().Contain("--fullscreen or --windowed");

        var show = await fixture.Ok("--json", "minecraft", "defaults", "show");
        var payload = MinecraftModuleFixture.Payload(show.StandardOutput);
        payload.GetProperty("maximumMemoryMiB").GetInt32().Should().Be(8192);
        payload.GetProperty("minimumMemoryMiB").GetInt32().Should().Be(512);
        payload.GetProperty("javaMode").GetString().Should().Be("automatic");
    }
}
