using System.Net.Http;
using FluentAssertions;
using Re.GameKit;
using UAssetAPI;

namespace Re.Eco.Drg.Tests;

/// <summary>First-party launcher writes are refused when a cache, library, profile or backup
/// directory is a symbolic link; normal backup and profile documents still round-trip.</summary>
public sealed class DrgConfinementTests
{
    [Fact]
    public void LinkedCacheRootIsRefusedAndOutsideStaysEmpty()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var temp = new TempDirectory();
        var outside = Path.Combine(temp.Path, "outside");
        Directory.CreateDirectory(outside);
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), null);
        Directory.CreateDirectory(layout.LauncherRoot);
        Directory.CreateSymbolicLink(layout.CacheRoot, outside);
        var cache = DrgModIoCache.Load(Path.Combine(layout.CacheRoot, "modio-files.json"));

        var record = () => cache.Record(ModIoFile(1), new string('a', 64), 3);

        record.Should().Throw<PathSafetyException>();
        Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty();
    }

    [Fact]
    public async Task LinkedLibraryRootIsRefusedAndOutsideStaysEmpty()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var temp = new TempDirectory();
        var outside = Path.Combine(temp.Path, "outside");
        Directory.CreateDirectory(outside);
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), null);
        Directory.CreateDirectory(layout.LauncherRoot);
        Directory.CreateDirectory(layout.CacheRoot);
        Directory.CreateSymbolicLink(layout.LibraryRoot, outside);
        var pak = CreatePak(temp.Path, "Local.pak");
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), new HttpClient(), () => false);
        profiles.EnsureDefaultActive();

        var add = () => mods.AddAsync(
            [new DrgModSource(pak)], false, CancellationToken.None);

        await add.Should().ThrowAsync<PathSafetyException>();
        Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty();
    }

    [Fact]
    public void LinkedProfileDirectoryIsRefusedAndOutsideStaysEmpty()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var temp = new TempDirectory();
        var outside = Path.Combine(temp.Path, "outside");
        Directory.CreateDirectory(outside);
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), null);
        Directory.CreateDirectory(layout.ProfilesRoot);
        Directory.CreateSymbolicLink(layout.ProfileRoot("broken"), outside);
        var profiles = new DrgProfiles(layout);

        var save = () => profiles.Save(new DrgProfileDocument(
            "broken",
            DrgProfileDocument.CurrentSchema,
            DateTimeOffset.UtcNow,
            []));

        save.Should().Throw<PathSafetyException>();
        Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty();
    }

    [Fact]
    public void LinkedBackupDestinationIsRefusedAndOutsideStaysEmpty()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var temp = new TempDirectory();
        var outside = Path.Combine(temp.Path, "outside");
        Directory.CreateDirectory(outside);
        var game = Path.Combine(temp.Path, "game");
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), game);
        Directory.CreateDirectory(layout.LauncherRoot);
        Directory.CreateDirectory(game);
        var pak = layout.ModsPak!;
        Directory.CreateDirectory(Path.GetDirectoryName(pak)!);
        var bytes = new byte[] { 1, 2, 3 };
        File.WriteAllBytes(pak, bytes);
        Directory.CreateSymbolicLink(DrgBackups.Root(layout), outside);
        var state = State(pak, bytes);

        var capture = () => DrgBackups.Capture(layout, state);

        capture.Should().Throw<PathSafetyException>();
        Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty();
    }

    [Fact]
    public void BackupAndProfileWritesRoundTrip()
    {
        using var temp = new TempDirectory();
        var game = Path.Combine(temp.Path, "game");
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), game);
        Directory.CreateDirectory(game);
        var pak = layout.ModsPak!;
        Directory.CreateDirectory(Path.GetDirectoryName(pak)!);
        var bytes = new byte[] { 4, 5, 6 };
        File.WriteAllBytes(pak, bytes);
        var state = State(pak, bytes);

        DrgBackups.Capture(layout, state);

        var backup = DrgBackups.List(layout).Should().ContainSingle().Subject;
        File.ReadAllBytes(backup.Path).Should().Equal(bytes);
        File.Exists(Path.ChangeExtension(backup.Path, ".json")).Should().BeTrue();

        var profiles = new DrgProfiles(layout);
        profiles.Create(DrgProfiles.DefaultName);
        profiles.Read(DrgProfiles.DefaultName).Name.Should().Be(DrgProfiles.DefaultName);
        File.Exists(layout.ProfileFile(DrgProfiles.DefaultName)).Should().BeTrue();
    }

    [Theory]
    [InlineData("cache")]
    [InlineData("library")]
    [InlineData("profiles")]
    public void SwappedWritableChildIsNotFollowedAtCommit(string child)
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var temp = new TempDirectory();
        var outside = Path.Combine(temp.Path, "outside");
        Directory.CreateDirectory(outside);
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), null);
        Directory.CreateDirectory(layout.LauncherRoot);
        var childPath = Path.Combine(layout.LauncherRoot, child);
        Directory.CreateDirectory(childPath);
        using var set = DrgConfinement.Files(layout.LauncherRoot);
        set.Write(child + "/escaped.txt", new byte[] { 1, 2, 3 });

        Directory.Delete(childPath);
        Directory.CreateSymbolicLink(childPath, outside);

        var commit = () => set.Commit();

        commit.Should().Throw<IOException>();
        Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty();
    }

    [Fact]
    public void DeleteFileDoesNotFollowASwappedParent()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var temp = new TempDirectory();
        var outside = Path.Combine(temp.Path, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "keep.txt"), [9, 9, 9]);
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), null);
        var parent = Path.Combine(layout.CacheRoot, "parent");
        Directory.CreateDirectory(parent);
        var inside = Path.Combine(parent, "keep.txt");
        File.WriteAllBytes(inside, [1, 2, 3]);
        using var set = DrgConfinement.Files(layout.LauncherRoot);
        set.Remove(DrgConfinement.Relative(layout.LauncherRoot, inside));

        File.Delete(inside);
        Directory.Delete(parent);
        Directory.CreateSymbolicLink(parent, outside);

        var commit = () => set.Commit();

        commit.Should().Throw<IOException>();
        File.ReadAllBytes(Path.Combine(outside, "keep.txt")).Should().Equal(9, 9, 9);
    }

    [Fact]
    public void DeleteFileRefusesALinkedComponent()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var temp = new TempDirectory();
        var outside = Path.Combine(temp.Path, "outside");
        Directory.CreateDirectory(outside);
        var victim = Path.Combine(outside, "victim.txt");
        File.WriteAllBytes(victim, [9, 9, 9]);
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), null);
        Directory.CreateDirectory(layout.CacheRoot);
        var parent = Path.Combine(layout.CacheRoot, "linked");
        Directory.CreateSymbolicLink(parent, outside);

        var delete = () => DrgConfinement.DeleteFile(
            layout.LauncherRoot, Path.Combine(parent, "victim.txt"));

        delete.Should().Throw<PathSafetyException>();
        File.ReadAllBytes(victim).Should().Equal(9, 9, 9);
    }

    [Fact]
    public void DeleteDirectoryRefusesALinkedChildBeforeDeletingAnything()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var temp = new TempDirectory();
        var outside = Path.Combine(temp.Path, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "keep.txt"), [9, 9, 9]);
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), null);
        var tree = layout.ProfileRoot("linked");
        Directory.CreateDirectory(tree);
        var inside = Path.Combine(tree, "keep.txt");
        File.WriteAllBytes(inside, [1, 2, 3]);
        Directory.CreateSymbolicLink(Path.Combine(tree, "inner"), outside);

        var delete = () => DrgConfinement.DeleteDirectory(
            layout.LauncherRoot,
            DrgConfinement.Relative(layout.LauncherRoot, tree));

        delete.Should().Throw<PathSafetyException>();
        File.ReadAllBytes(inside).Should().Equal(1, 2, 3);
        File.ReadAllBytes(Path.Combine(outside, "keep.txt")).Should().Equal(9, 9, 9);
    }

    [Fact]
    public void DeleteDirectoryRemovesANestedTree()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), null);
        var tree = Path.Combine(layout.CacheRoot, "tree");
        var nested = Path.Combine(tree, "nested");
        Directory.CreateDirectory(nested);
        File.WriteAllBytes(Path.Combine(tree, "root.txt"), [1]);
        File.WriteAllBytes(Path.Combine(nested, "child.txt"), [2]);

        DrgConfinement.DeleteDirectory(
            layout.LauncherRoot,
            DrgConfinement.Relative(layout.LauncherRoot, tree));

        Directory.Exists(tree).Should().BeFalse();
        Directory.Exists(layout.CacheRoot).Should().BeTrue();
    }

    private static DrgIntegrationState State(string pak, byte[] bytes) =>
        new(
            DrgIntegrationKind.Stale,
            pak,
            bytes.Length,
            AtomicFile.Sha256File(pak),
            "default",
            1,
            ["Test"],
            DateTimeOffset.UtcNow,
            "stale");

    private static DrgModIoFile ModIoFile(long id) =>
        new(id, $"mod-{id}", $"Mod {id}", id, "file.zip", 3,
            "https://cdn.test/file.zip", $"https://mod.io/g/drg/m/mod-{id}");

    private static string CreatePak(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        using var stream = File.Create(path);
        var writer = new PakBuilder()
            .Compression([PakCompression.Zlib])
            .Writer(stream, PakVersion.V11, "../../../");
        writer.WriteFile("FSD/Content/Test/Test.uasset", [1, 2, 3]);
        writer.WriteIndex();
        return path;
    }
}
