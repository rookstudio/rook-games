using System.Text.Json;
using FluentAssertions;
using Re.Eco.Drg;
using UAssetAPI;

namespace Re.Module.Drg.Tests;

public sealed class DrgPlayTests
{
    [Fact]
    public async Task PlayWithoutWriteRefusesAStalePakAndNamesTheFix()
    {
        using var temp = new DrgTestHost.TempLayout();
        var operations = await CreateOperationsAsync(temp.Root);

        var result = await operations.ExecuteAsync(
            "drg.play",
            new DrgPlayInput(false, null, false),
            DrgTestHost.NoContext.Instance,
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().NotBeNull();
        result.Error!.Code.Should().Be("drg.pak-stale");
        result.Error.Next.Should().Be("rl drg play --allow-launch --allow-write");
    }

    [Fact]
    public async Task PlayWithWriteAttemptsTheStaleRebuild()
    {
        using var temp = new DrgTestHost.TempLayout();
        var operations = await CreateOperationsAsync(temp.Root);

        var result = await operations.ExecuteAsync(
            "drg.play",
            new DrgPlayInput(false, null, true),
            DrgTestHost.NoContext.Instance,
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().NotBeNull();
        result.Error!.Message.Should().Contain("FSD-WindowsNoEditor.pak is missing");
    }

    private static async Task<DrgOperations> CreateOperationsAsync(string root)
    {
        var layout = DrgLayout.Create(
            Path.Combine(root, "state"), Path.Combine(root, "game"));
        var profiles = new DrgProfiles(layout);
        profiles.EnsureDefaultActive();
        Func<bool> running = () => false;
        var integrator = new DrgIntegrator(
            layout, running, source: new TestIntegrationSource(), codec: TestPakCodec.Instance);
        var mods = new DrgMods(layout, profiles, integrator, new HttpClient(), running);
        var game = new DrgGame(layout, null, null, profiles, integrator, running);
        var launch = new DrgLaunch(game, null, running);
        var operations = new DrgOperations(game, profiles, mods, integrator, launch, null);

        await mods.AddAsync(
            [new DrgModSource(DrgTestHost.CreatePak(root))], false, CancellationToken.None);
        WriteStalePak(layout);
        return operations;
    }

    private static void WriteStalePak(DrgLayout layout)
    {
        var marker = new DrgIntegrationMarker(
            1,
            "rook",
            DrgIntegrator.IntegrationVersion,
            DrgProfiles.DefaultName,
            new string('0', 64),
            DateTimeOffset.UtcNow,
            []);
        var path = layout.ModsPak!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        var writer = new PakBuilder()
            .Compression([PakCompression.Zlib])
            .Writer(stream, PakVersion.V11, "../../../");
        writer.WriteFile(
            DrgLayout.MarkerPath,
            JsonSerializer.SerializeToUtf8Bytes(
                marker, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        writer.WriteIndex();
    }
}
