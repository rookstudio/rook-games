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

    [Fact]
    public async Task CapturePrunesBackupsToTheConfiguredMaximum()
    {
        using var temp = new TempDirectory();
        var game = Path.Combine(temp.Path, "game");
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), game);
        var pak = layout.ModsPak!;
        Directory.CreateDirectory(Path.GetDirectoryName(pak)!);

        var hashes = new List<string>();
        string? oldestPak = null;
        string? oldestJson = null;
        var previousCreatedAt = DateTimeOffset.MinValue;
        for (var index = 0; index <= DrgBackups.Keep; index++)
        {
            while (DateTimeOffset.UtcNow <= previousCreatedAt)
                await Task.Delay(1);
            var bytes = new byte[] { (byte)index, 1, 2, 3 };
            await File.WriteAllBytesAsync(pak, bytes);
            var state = new DrgIntegrationState(
                DrgIntegrationKind.Stale,
                pak,
                bytes.Length,
                AtomicFile.Sha256File(pak),
                "default",
                index,
                ["Test"],
                DateTimeOffset.UtcNow,
                "stale");
            DrgBackups.Capture(layout, state);
            hashes.Add(state.Sha256!);
            var latest = DrgBackups.List(layout).First();
            previousCreatedAt = latest.CreatedAt;
            if (index == 0)
            {
                oldestPak = latest.Path;
                oldestJson = Path.ChangeExtension(latest.Path, ".json");
            }
        }

        var backups = DrgBackups.List(layout);
        backups.Should().HaveCount(DrgBackups.Keep);
        backups.Select(backup => backup.Sha256).Should().Equal(
            hashes.Skip(1).Reverse());
        var retained = backups.Select(backup => backup.Path).ToHashSet();
        Directory.EnumerateFiles(DrgBackups.Root(layout), "*.pak")
            .Should().HaveCount(DrgBackups.Keep).And.BeSubsetOf(retained);
        Directory.EnumerateFiles(DrgBackups.Root(layout), "*.json")
            .Should().HaveCount(DrgBackups.Keep);
        File.Exists(oldestPak).Should().BeFalse();
        File.Exists(oldestJson).Should().BeFalse();
    }
}
