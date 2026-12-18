using System.IO.Compression;
using FluentAssertions;
using Re.Module.Testing;

namespace Re.Module.Minecraft.Tests;

/// <summary>Pack export/inspect and the mod command family. Export is the one product path that
/// writes an arbitrary user file, so its overwrite and atomicity rules are pinned here; mod writes
/// must fail before leaving a requested revision when metadata is unavailable.</summary>
public sealed class MinecraftPackModTests
{
    [Fact]
    public async Task PackExportRefusesAnExistingPathUnlessReplaceIsGiven()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var file = Path.Combine(fixture.Paths.Data, "exports", "demo.mrpack");

        var first = await fixture.Ok(
            "--json", "minecraft", "pack", "export", "Demo", file);
        var firstPayload = MinecraftModuleFixture.Payload(first.StandardOutput);
        firstPayload.GetProperty("format").GetString().Should().Be("mrpack");
        firstPayload.GetProperty("instanceId").GetString().Should().Be("demo");
        File.Exists(file).Should().BeTrue();
        IsZip(file).Should().BeTrue();

        var second = await fixture.Host.RunAsync(
            "minecraft", "pack", "export", "Demo", file);
        second.Succeeded.Should().BeFalse();
        var message = string.Join(
            ' ',
            (second.StandardOutput + second.StandardError)
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        message.Should().Contain("already exists").And.Contain("--replace");
        File.Exists(file).Should().BeTrue();
        Directory.EnumerateFiles(Path.GetDirectoryName(file)!, "*.part-*").Should().BeEmpty();

        var replaced = await fixture.Ok(
            "--json", "minecraft", "pack", "export", "Demo", file, "--replace");
        MinecraftModuleFixture.Payload(replaced.StandardOutput).GetProperty("format").GetString()
            .Should().Be("mrpack");
        IsZip(file).Should().BeTrue();
        Directory.EnumerateFiles(Path.GetDirectoryName(file)!, "*.part-*").Should().BeEmpty();
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ExportedPackIsReadableByPackInspect()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var file = Path.Combine(fixture.Paths.Data, "demo.mrpack");
        await fixture.Ok("minecraft", "pack", "export", "Demo", file);

        var inspect = await fixture.Ok(
            "--json", "minecraft", "pack", "inspect", file);

        var payload = MinecraftModuleFixture.Payload(inspect.StandardOutput);
        payload.GetProperty("format").GetString().Should().Be("mrpack");
        payload.GetProperty("downloads").GetInt32().Should().Be(0);
        payload.GetProperty("overrides").GetInt32().Should().Be(0);
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ModWritesFailCleanlyWhenMetadataIsUnreachableAndLeaveNoRevision()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo", loader: "fabric", loaderVersion: "0.15.11");

        var search = await fixture.Host.RunAsync("minecraft", "mod", "search", "sodium");
        search.Succeeded.Should().BeTrue();
        search.StandardOutput.Should().Contain("none");

        var add = await fixture.Host.RunAsync(
            "minecraft", "mod", "add", "Demo", "modrinth:sodium");
        add.Succeeded.Should().BeFalse();
        (add.StandardOutput + add.StandardError).Should().NotBeEmpty();

        var listed = await fixture.Ok("--json", "minecraft", "mod", "list", "Demo");
        MinecraftModuleFixture.Payload(listed.StandardOutput)
            .GetProperty("mods").GetArrayLength().Should().Be(0);

        var update = await fixture.Host.RunAsync("minecraft", "mod", "update", "Demo");
        update.Succeeded.Should().BeFalse();
        (update.StandardOutput + update.StandardError).Should().Contain("No mods are requested");

        var background = await fixture.Host.RunAsync(
            "--json", "minecraft", "mod", "add", "Demo", "modrinth:sodium",
            "--allow-sources", "all", "--background");
        background.Succeeded.Should().BeFalse();
        MinecraftModuleFixture.Error(background.StandardOutput)
            .GetProperty("code").GetString()
            .Should().Be("minecraft.background-unavailable");

        var enable = await fixture.Host.RunAsync(
            "minecraft", "mod", "enable", "Demo", "modrinth:sodium");
        enable.Succeeded.Should().BeFalse();
        (enable.StandardOutput + enable.StandardError).Should().Contain("not requested");
    }

    [Fact]
    public async Task VanillaModSearchIsRefusedBeforeAnyProviderRead()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");

        var search = await fixture.Host.RunAsync("minecraft", "mod", "search", "sodium");

        search.Succeeded.Should().BeFalse();
        (search.StandardOutput + search.StandardError).Should().Contain("unsupported");
        fixture.Http.Requests.Should().BeEmpty();
    }

    private static bool IsZip(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            return archive.Entries.Count > 0;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}
