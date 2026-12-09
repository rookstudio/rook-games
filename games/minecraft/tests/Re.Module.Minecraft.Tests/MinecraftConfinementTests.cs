using System.IO.Compression;
using FluentAssertions;
using Re.Eco.Minecraft;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>Icon and pack writes are confined to the directory the module declares: a directory
/// swapped for a symbolic link is refused instead of followed, and the files outside stay
/// untouched.</summary>
public sealed class MinecraftConfinementTests
{
    [Fact]
    public void IconWriteThroughASymbolicLinkIsRefusedAndOutsideIsUnchanged()
    {
        if (!OperatingSystem.IsLinux())
            return;

        using var tree = new TempTree();
        var outside = Path.Combine(tree.Root, "outside");
        Directory.CreateDirectory(outside);
        var icons = Path.Combine(tree.Root, "icons");
        Directory.CreateSymbolicLink(icons, outside);
        var archive = CreateIconArchive(Path.Combine(tree.Root, "fixtures"), [1, 2, 3]);

        var store = new InstanceIconStore(icons);
        store.ExtractFromArchive("demo", archive);

        Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty();
        File.Exists(Path.Combine(outside, "demo.png")).Should().BeFalse();
    }

    [Fact]
    public void IconWriteAndDeleteStayInsideTheIconDirectory()
    {
        using var tree = new TempTree();
        var icons = Path.Combine(tree.Root, "icons");
        byte[] icon = [137, 80, 78, 71, 13, 10, 26, 10];
        var archive = CreateIconArchive(Path.Combine(tree.Root, "fixtures"), icon);

        var store = new InstanceIconStore(icons);
        store.ExtractFromArchive("demo", archive);

        var path = store.PathFor("demo");
        File.ReadAllBytes(path).Should().Equal(icon);
        path.Should().StartWith(Path.GetFullPath(icons) + Path.DirectorySeparatorChar);

        store.Remove("demo");

        File.Exists(path).Should().BeFalse();
    }

    [Fact]
    public void IconWriteSupportsWindowsReservedInstanceStems()
    {
        using var tree = new TempTree();
        var icons = Path.Combine(tree.Root, "icons");
        byte[] icon = [137, 80, 78, 71, 13, 10, 26, 10];
        var archive = CreateIconArchive(Path.Combine(tree.Root, "fixtures"), icon);
        var store = new InstanceIconStore(icons);

        foreach (var id in new[] { "con", "con.backup", "demo" })
        {
            store.ExtractFromArchive(id, archive);
            var path = store.PathFor(id);
            File.Exists(path).Should().BeTrue();
            File.ReadAllBytes(path).Should().Equal(icon);
            Path.GetFullPath(path).Should().StartWith(
                Path.GetFullPath(icons) + Path.DirectorySeparatorChar);
        }

        Path.GetFileName(store.PathFor("con")).Should().Be("_con.png");
        Path.GetFileName(store.PathFor("con.backup")).Should().Be("_con.backup.png");
        Path.GetFileName(store.PathFor("demo")).Should().Be("demo.png");
    }

    [Fact]
    public async Task PackExportThroughASymbolicLinkDirectoryIsRefused()
    {
        if (!OperatingSystem.IsLinux())
            return;

        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var sandbox = Path.Combine(fixture.Paths.Data, "pack-confinement");
        var outside = Path.Combine(sandbox, "outside");
        Directory.CreateDirectory(outside);
        var packs = Path.Combine(sandbox, "packs");
        Directory.CreateSymbolicLink(packs, outside);

        var run = await fixture.Host.RunAsync(
            "minecraft", "pack", "export", "Demo", Path.Combine(packs, "demo.mrpack"));

        run.Succeeded.Should().BeFalse();
        Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty();
    }

    [Fact]
    public async Task PackExportDoesNotReplaceADestinationThatAppearsAfterTheCheck()
    {
        if (!OperatingSystem.IsLinux())
            return;

        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var directory = Path.Combine(fixture.Paths.Data, "pack-race");
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, "demo.mrpack");
        // A dangling link is invisible to the friendly File.Exists pre-check but is still a
        // directory entry when the confined write renames; --replace must not clobber it.
        Directory.CreateSymbolicLink(target, Path.Combine(directory, "missing-target"));

        var run = await fixture.Host.RunAsync(
            "minecraft", "pack", "export", "Demo", target);

        run.Succeeded.Should().BeFalse();
        new FileInfo(target).LinkTarget.Should().NotBeNull();
    }

    [Fact]
    public async Task RestoreRefusesATargetOutsideEveryDeclaredSetRoot()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        using var tree = new TempTree();
        var declared = Path.Combine(tree.Root, "instance");
        var outside = Path.Combine(tree.Root, "outside");
        Directory.CreateDirectory(outside);
        var target = Path.Combine(outside, "remote.jar");
        var game = new MinecraftBackupGame(
            () => fixture.Host.ModuleStore,
            fixture.Workspace,
            new NoSaves());

        var result = await game.RestoreAsync(new BackupRestoreContext(
            MinecraftReadiness.EcosystemId,
            [
                new BackupRestoreSet("instance", declared, null,
                [
                    new BackupRestoreItem(
                        target,
                        BackupContentClass.RemoteContent,
                        Bundled: false,
                        "remote",
                        new BackupRemoteArtifact(
                            "https://cdn.example.invalid/remote.jar", new string('a', 64))),
                ]),
            ],
            AllowNetwork: true));

        result.Fetched.Should().Be(0);
        result.Failures.Should().ContainSingle()
            .Which.Should().Contain("outside every declared backup set root");
        File.Exists(target).Should().BeFalse();
    }

    private static string CreateIconArchive(string directory, byte[] icon)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "pack.mrpack");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using var entry = archive.CreateEntry("icon.png").Open();
        entry.Write(icon);
        return path;
    }

    private sealed class NoSaves : ISaveGame
    {
        public string GameId => MinecraftReadiness.EcosystemId;

        public Task<IReadOnlyList<SaveSet>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SaveSet>>([]);

        public Task<SaveSet?> GetAsync(string instanceId, CancellationToken ct = default) =>
            Task.FromResult<SaveSet?>(null);
    }

    private sealed class TempTree : IDisposable
    {
        public TempTree()
        {
            Root = Path.Combine(
                Path.GetTempPath(), "re-minecraft-confinement-tests",
                Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
