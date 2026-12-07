using FluentAssertions;
using Re.Eco.Valheim;
using Re.Product;

namespace Re.Module.Valheim.Tests;

/// <summary>Valheim backup rules claim IronGate's per-user data directory and exclude diagnostic
/// output; the launcher-owned profile tree is already covered by the generic data root.</summary>
public sealed class ValheimBackupTests
{
    [Fact]
    public async Task DeclaresGameDataAndExcludesDiagnostics()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-valheim-backup-tests", Guid.NewGuid().ToString("n"));
        try
        {
            var layout = ValheimLayout.Create(
                Path.Combine(root, "launcher"),
                gameDirectory: null,
                home: Path.Combine(root, "home"),
                xdgConfigHome: Path.Combine(root, "config"));
            var worlds = Path.Combine(layout.GameDataRoot, "worlds");
            var logs = Path.Combine(layout.GameDataRoot, "logs");
            Directory.CreateDirectory(worlds);
            Directory.CreateDirectory(logs);
            File.WriteAllText(Path.Combine(worlds, "Home.fwl"), "world");
            File.WriteAllText(Path.Combine(logs, "Player.log"), "log");

            var set = (await new ValheimBackupGame(layout).DescribeBackupAsync())
                .Should().ContainSingle().Subject;

            set.Id.Should().Be("state");
            set.Root.Should().Be(layout.GameDataRoot);
            set.Items.Should().Contain(item =>
                item.SourcePath == worlds
                && item.Class == BackupContentClass.LocalContent);
            set.Items.Should().Contain(item =>
                item.SourcePath == logs
                && item.Class == BackupContentClass.Excluded);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
