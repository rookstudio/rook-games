using FluentAssertions;
using Re.GameKit;

namespace Re.Eco.Drg.Tests;

public sealed class DrgBackupsTests
{
    [Fact]
    public async Task CaptureAndRollbackRestoreThePreviousPak()
    {
        using var temp = new TempDirectory();
        var game = Path.Combine(temp.Path, "game");
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), game);
        var pak = layout.ModsPak!;
        Directory.CreateDirectory(Path.GetDirectoryName(pak)!);
        var bytes = new byte[] { 1, 2, 3, 4 };
        await File.WriteAllBytesAsync(pak, bytes);
        var state = new DrgIntegrationState(
            DrgIntegrationKind.Stale,
            pak,
            bytes.Length,
            AtomicFile.Sha256File(pak),
            "default",
            1,
            ["Test"],
            DateTimeOffset.UtcNow,
            "stale");

        DrgBackups.Capture(layout, state);
        var backups = DrgBackups.List(layout);
        backups.Should().ContainSingle();

        await File.WriteAllBytesAsync(pak, [9, 9, 9]);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, () => false, source: new TestIntegrationProvider(), codec: TestPakCodec.Instance), new HttpClient(), () => false);
        var result = await mods.RollbackAsync(null, CancellationToken.None);

        result.Restored.Should().BeTrue();
        (await File.ReadAllBytesAsync(pak)).Should().Equal(bytes);
        File.Exists(layout.RuntimeFile).Should().BeTrue();
    }
}
