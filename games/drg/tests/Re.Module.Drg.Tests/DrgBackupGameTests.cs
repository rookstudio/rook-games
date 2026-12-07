using FluentAssertions;
using Re.Eco.Drg;
using Re.GameKit;
using Re.Product;

namespace Re.Module.Drg.Tests;

public sealed class DrgBackupGameTests
{
    private const long ModId = 2500275;
    private const long FileId = 5435864;
    private const string Locator = "modio:test-mod:2500275/5435864";

    [Fact]
    public void LocalOnlyProfileIsLocalContent()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(System.IO.Path.Combine(temp.Path, "state"), null);
        var (sha, path) = WritePak(layout, [1, 2, 3, 4]);
        SaveProfile(layout, "default", Mod("Local", sha));

        var set = Describe(layout);

        var item = set.Items.Single(entry => entry.SourcePath == path);
        item.Class.Should().Be(BackupContentClass.LocalContent);
        item.Remote.Should().BeNull();
    }

    [Fact]
    public void MatchingModIoCacheIsRemoteContent()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(System.IO.Path.Combine(temp.Path, "state"), null);
        var (sha, path) = WritePak(layout, [1, 2, 3, 4]);
        RecordCache(layout, ModId, FileId, sha, new FileInfo(path).Length);
        SaveProfile(layout, "default", Mod("Remote", sha, ModId, FileId));

        var set = Describe(layout);

        var item = set.Items.Single(entry => entry.SourcePath == path);
        item.Class.Should().Be(BackupContentClass.RemoteContent);
        item.Remote.Should().NotBeNull();
        item.Remote!.Locator.Should().Be(Locator);
        item.Remote.Sha256.Should().Be(sha);
        set.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void CacheGapKeepsRemoteContentButWarns()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(System.IO.Path.Combine(temp.Path, "state"), null);
        var (sha, path) = WritePak(layout, [1, 2, 3, 4]);
        SaveProfile(layout, "default", Mod("Remote", sha, ModId, FileId));

        var set = Describe(layout);

        var item = set.Items.Single(entry => entry.SourcePath == path);
        item.Class.Should().Be(BackupContentClass.RemoteContent);
        item.Remote!.Locator.Should().Be(Locator);
        set.Warnings.Should().ContainSingle(warning => warning.Contains("mod.io cache"));
    }

    [Fact]
    public void CacheContradictionDowngradesToLocalContent()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(System.IO.Path.Combine(temp.Path, "state"), null);
        var (sha, path) = WritePak(layout, [1, 2, 3, 4]);
        RecordCache(layout, ModId, FileId, new string('f', 64), 4);
        SaveProfile(layout, "default", Mod("Pinned", sha, ModId, FileId));

        var set = Describe(layout);

        var item = set.Items.Single(entry => entry.SourcePath == path);
        item.Class.Should().Be(BackupContentClass.LocalContent);
        item.Remote.Should().BeNull();
    }

    [Fact]
    public void ModifiedFileIsLocalContentWithExpectedAndActualDigests()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(System.IO.Path.Combine(temp.Path, "state"), null);
        var recorded = new string('a', 64);
        var actual = AtomicFile.Sha256([1, 2, 3, 4]);
        Directory.CreateDirectory(layout.LibraryRoot);
        var path = layout.LibraryFile(recorded);
        File.WriteAllBytes(path, [1, 2, 3, 4]);
        SaveProfile(layout, "default", Mod("Modified", recorded));

        var set = Describe(layout);

        var item = set.Items.Single(entry => entry.SourcePath == path);
        item.Class.Should().Be(BackupContentClass.LocalContent);
        item.Reason.Should().Contain("expected aaaaaaaaaaaa");
        item.Reason.Should().Contain("actual " + actual[..12]);
        set.Warnings.Should().ContainSingle(warning =>
            warning.Contains("allow-write") && warning.Contains("repair the profile"));
    }

    [Fact]
    public async Task RestoreRepairsAProfileWhoseFileWasModified()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(System.IO.Path.Combine(temp.Path, "state"), null);
        var recorded = new string('a', 64);
        var bytes = new byte[] { 9, 8, 7, 6 };
        var actual = AtomicFile.Sha256(bytes);
        var path = layout.LibraryFile(recorded);
        Directory.CreateDirectory(layout.LibraryRoot);
        File.WriteAllBytes(path, bytes);
        SaveProfile(layout, "default", Mod("Modified", recorded));

        var result = await new DrgBackupGame(layout).RestoreAsync(
            new BackupRestoreContext(
                DrgGameStatus.EcosystemId,
                [
                    new BackupRestoreSet("state", layout.LauncherRoot, null,
                    [
                        new BackupRestoreItem(
                            path, BackupContentClass.LocalContent, true, "modified", null),
                    ]),
                ],
                AllowNetwork: false),
            CancellationToken.None);

        result.Failures.Should().BeEmpty();
        result.Restored.Should().Be(1);
        File.Exists(path).Should().BeFalse();
        File.Exists(layout.LibraryFile(actual)).Should().BeTrue();
        var profile = new DrgProfiles(layout).Read("default");
        profile.Mods.Single().Sha256.Should().Be(actual);
        profile.Mods.Single().Size.Should().Be(bytes.Length);
    }

    [Fact]
    public void MissingPinnedFileIsRemoteContentWithRecordedDigest()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(System.IO.Path.Combine(temp.Path, "state"), null);
        var recorded = new string('c', 64);
        var path = layout.LibraryFile(recorded);
        SaveProfile(layout, "default", Mod("Pinned", recorded, ModId, FileId));

        var set = Describe(layout);

        var item = set.Items.Single(entry => entry.SourcePath == path);
        item.Class.Should().Be(BackupContentClass.RemoteContent);
        item.Remote!.Locator.Should().Be(Locator);
        item.Remote.Sha256.Should().Be(recorded);
        item.Reason.Should().Contain("re-fetch");
    }

    [Fact]
    public void MissingLocalFileThrows()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(System.IO.Path.Combine(temp.Path, "state"), null);
        SaveProfile(layout, "default", Mod("Missing", new string('b', 64)));
        var provider = new DrgBackupGame(layout);

        var act = () => provider.Describe();

        act.Should().Throw<FileNotFoundException>();
    }

    [Fact]
    public void UnreadableProfileThrows()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(System.IO.Path.Combine(temp.Path, "state"), null);
        var directory = layout.ProfileRoot("broken");
        Directory.CreateDirectory(directory);
        File.WriteAllText(layout.ProfileFile("broken"), "{ this is not json");
        var provider = new DrgBackupGame(layout);

        var act = () => provider.Describe();

        act.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void BuildAndBackupsAreExcludedWithReasons()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(System.IO.Path.Combine(temp.Path, "state"), null);
        SaveProfile(layout, "default", Mod("Local", WritePak(layout, [1, 2, 3]).Sha));
        Directory.CreateDirectory(layout.BuildRoot);
        Directory.CreateDirectory(DrgBackups.Root(layout));

        var set = Describe(layout);

        var build = set.Items.Single(entry => entry.SourcePath == layout.BuildRoot);
        build.Class.Should().Be(BackupContentClass.Excluded);
        build.Reason.Should().NotBeNullOrWhiteSpace();
        var backups = set.Items.Single(entry => entry.SourcePath == DrgBackups.Root(layout));
        backups.Class.Should().Be(BackupContentClass.Excluded);
        backups.Reason.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void SharedLibraryFileIsListedOnce()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(System.IO.Path.Combine(temp.Path, "state"), null);
        var (sha, path) = WritePak(layout, [1, 2, 3, 4]);
        SaveProfile(layout, "default", Mod("Shared", sha));
        SaveProfile(layout, "testing", Mod("Shared", sha));

        var set = Describe(layout);

        set.Items.Where(entry => entry.SourcePath == path).Should().ContainSingle();
    }

    [Fact]
    public void MissingLauncherRootReturnsNoSets()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(System.IO.Path.Combine(temp.Path, "state"), null);

        new DrgBackupGame(layout).Describe().Should().BeEmpty();
    }

    private static BackupSet Describe(DrgLayout layout)
    {
        var sets = new DrgBackupGame(layout).Describe();
        sets.Should().ContainSingle();
        sets[0].Id.Should().Be("state");
        sets[0].Root.Should().Be(layout.LauncherRoot);
        sets[0].RestoreHint.Should().Be("rl drg mods apply --allow-write");
        return sets[0];
    }

    private static void SaveProfile(DrgLayout layout, string name, params DrgProfileMod[] mods)
    {
        new DrgProfiles(layout).Save(new DrgProfileDocument(
            name,
            DrgProfileDocument.CurrentSchema,
            DateTimeOffset.UtcNow,
            [.. mods]));
    }

    private static DrgProfileMod Mod(
        string name,
        string sha256,
        long? modId = null,
        long? fileId = null) =>
        new(
            name,
            true,
            sha256,
            4,
            "/tmp/" + name + ".pak",
            modId is null
                ? null
                : $"https://mod.io/g/drg/m/test-mod#{modId}/{fileId}",
            "V11",
            "../../../",
            [],
            [],
            DateTimeOffset.UtcNow,
            modId,
            fileId);

    private static (string Sha, string Path) WritePak(DrgLayout layout, byte[] bytes)
    {
        var sha = AtomicFile.Sha256(bytes);
        Directory.CreateDirectory(layout.LibraryRoot);
        var path = layout.LibraryFile(sha);
        File.WriteAllBytes(path, bytes);
        return (sha, path);
    }

    private static void RecordCache(
        DrgLayout layout,
        long modId,
        long fileId,
        string sha256,
        long size)
    {
        DrgModIoCache.Load(System.IO.Path.Combine(layout.CacheRoot, "modio-files.json"))
            .Record(
                new DrgModIoFile(
                    modId,
                    "test-mod",
                    "Test Mod",
                    fileId,
                    "test.zip",
                    size,
                    "https://cdn.test/test.zip",
                    "https://mod.io/test"),
                sha256,
                size);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "re-drg-backup-tests-" + Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Test cleanup is best effort.
            }
        }
    }
}
