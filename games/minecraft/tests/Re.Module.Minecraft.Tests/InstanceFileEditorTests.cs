using System.Buffers.Binary;
using System.IO.Compression;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using Re.Eco.Minecraft.Instances;
using Re.GameKit;
using Re.Kernel;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>The editor's files view and world mutations are confined to the exact inspected
/// instance: missing directories are an empty state, worlds are listed newest first without
/// recursive sizes, copies never overwrite or follow links, imports use the confined world
/// reader with an optional name, and every refusal is a bounded surface rejection that reveals
/// no host path.</summary>
public sealed class InstanceFileEditorTests
{
    private const long OldPlayed = 1_700_000_000_000;
    private const long MiddlePlayed = 1_710_000_000_000;
    private const long NewPlayed = 1_720_000_000_000;

    [Fact]
    public void Read_returns_an_empty_state_until_the_instance_directory_exists()
    {
        using var temp = new TempWorkspace();
        var instance = temp.Instance("demo");
        var editor = temp.Editor;

        var missing = editor.Read(instance);

        missing.Root.Should().BeEmpty();
        missing.Folders.Should().BeEmpty();
        missing.Worlds.Should().BeEmpty();

        Directory.CreateDirectory(temp.InstanceRoot(instance));

        var blank = editor.Read(instance);

        blank.Root.Should().Be(Path.GetFullPath(temp.InstanceRoot(instance)));
        blank.Folders.Should().BeEmpty();
        blank.Worlds.Should().BeEmpty();
    }

    [Fact]
    public void Read_lists_existing_folders_and_worlds_newest_first_without_links()
    {
        using var temp = new TempWorkspace();
        var instance = temp.Instance("demo");
        var root = temp.InstanceRoot(instance);
        var saves = Path.Combine(root, "saves");
        foreach (var folder in new[]
                 {
                     "config", "logs", "mods", "resourcepacks", "shaderpacks", "screenshots",
                     "unimportant",
                 })
        {
            Directory.CreateDirectory(Path.Combine(root, folder));
        }

        WriteWorld(saves, "alpha", "Alpha World", "1.20.1", OldPlayed);
        WriteWorld(saves, "beta", "Beta World", "1.21.1", NewPlayed);
        var broken = WriteBrokenWorld(saves, "broken");
        var brokenStamp = DateTimeOffset.FromUnixTimeMilliseconds(MiddlePlayed).UtcDateTime;
        File.SetLastWriteTimeUtc(Path.Combine(broken, "level.dat"), brokenStamp);
        Directory.SetLastWriteTimeUtc(broken, brokenStamp);

        if (OperatingSystem.IsLinux())
        {
            var outside = Path.Combine(temp.Root, "outside-world");
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "level.dat"), "outside");
            Directory.CreateSymbolicLink(Path.Combine(saves, "linked-world"), outside);

            var outsideLogs = Path.Combine(temp.Root, "outside-logs");
            Directory.CreateDirectory(outsideLogs);
            Directory.Delete(Path.Combine(root, "logs"));
            Directory.CreateSymbolicLink(Path.Combine(root, "logs"), outsideLogs);
        }

        var editor = temp.Editor;
        var files = editor.Read(instance);

        files.Root.Should().Be(Path.GetFullPath(root));
        var expectedLabels = OperatingSystem.IsLinux()
            ? new[] { "Saves", "Config", "Mods", "Resource packs", "Shader packs", "Screenshots" }
            : new[]
            {
                "Saves", "Config", "Mods", "Resource packs", "Shader packs", "Screenshots",
                "Logs",
            };
        files.Folders.Select(folder => folder.Label).Should().Equal(expectedLabels);
        files.Folders.Should().OnlyContain(folder =>
            Path.IsPathFullyQualified(folder.Path)
            && PathSafety.IsWithin(root, folder.Path)
            && Directory.Exists(folder.Path)
            && !folder.Path.EndsWith("unimportant", StringComparison.Ordinal));

        files.Worlds.Select(world => world.Id).Should().Equal("beta", "broken", "alpha");
        var beta = files.Worlds[0];
        beta.Name.Should().Be("Beta World");
        beta.Version.Should().Be("1.21.1");
        beta.LastPlayed.Should().Be(DateTimeOffset.FromUnixTimeMilliseconds(NewPlayed));
        beta.Broken.Should().BeFalse();
        beta.Path.Should().Be(Path.GetFullPath(Path.Combine(saves, "beta")));

        var brokenView = files.Worlds[1];
        brokenView.Name.Should().Be("broken");
        brokenView.Version.Should().Be("unknown");
        brokenView.LastPlayed.Should().BeNull();
        brokenView.Broken.Should().BeTrue();

        var alpha = files.Worlds[2];
        alpha.Name.Should().Be("Alpha World");
        alpha.Version.Should().Be("1.20.1");
        alpha.LastPlayed.Should().Be(DateTimeOffset.FromUnixTimeMilliseconds(OldPlayed));
        alpha.Broken.Should().BeFalse();

        files.Worlds.Should().OnlyContain(world =>
            Path.IsPathFullyQualified(world.Path)
            && PathSafety.IsWithin(root, world.Path)
            && !world.Id.Equals("linked-world", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Copy_duplicates_an_independent_world_without_copying_links()
    {
        using var temp = new TempWorkspace();
        var instance = temp.Instance("demo");
        var saves = temp.Saves(instance);
        var source = WriteWorld(saves, "Alpha", "Alpha World", "1.21.1", OldPlayed);
        var levelBytes = File.ReadAllBytes(Path.Combine(source, "level.dat"));
        File.WriteAllText(Path.Combine(source, "data", "extra.txt"), "extra");

        string? outsideFile = null;
        if (OperatingSystem.IsLinux())
        {
            var outside = Path.Combine(temp.Root, "outside");
            Directory.CreateDirectory(outside);
            outsideFile = Path.Combine(outside, "secret.txt");
            File.WriteAllText(outsideFile, "secret");
            Directory.CreateSymbolicLink(Path.Combine(source, "linked"), outside);
            File.CreateSymbolicLink(Path.Combine(source, "data", "secret.txt"), outsideFile);
        }

        var editor = temp.Editor;
        await editor.CopyAsync(instance, "Alpha", "Beta", CancellationToken.None);

        var beta = Path.Combine(saves, "Beta");
        Directory.Exists(beta).Should().BeTrue();
        File.ReadAllBytes(Path.Combine(beta, "level.dat")).Should().Equal(levelBytes);
        File.ReadAllText(Path.Combine(beta, "data", "extra.txt")).Should().Be("extra");
        File.Exists(Path.Combine(beta, "region", "r.0.0.mca")).Should().BeTrue();
        Directory.EnumerateFileSystemEntries(saves, ".copy-*").Should().BeEmpty();

        if (outsideFile is not null)
        {
            Directory.Exists(Path.Combine(beta, "linked")).Should().BeFalse(
                "a symbolic directory inside the world is never copied");
            File.Exists(Path.Combine(beta, "linked", "secret.txt")).Should().BeFalse();
            File.Exists(Path.Combine(beta, "data", "secret.txt")).Should().BeFalse();
            File.ReadAllText(outsideFile).Should().Be("secret");
        }

        File.WriteAllText(Path.Combine(beta, "data", "extra.txt"), "changed");
        File.ReadAllText(Path.Combine(source, "data", "extra.txt")).Should().Be("extra");

        var files = editor.Read(instance);
        files.Worlds.Select(world => world.Id).Should().BeEquivalentTo("Alpha", "Beta");
    }

    [Fact]
    public async Task Copy_rejects_collisions_traversal_and_linked_sources_without_changes()
    {
        using var temp = new TempWorkspace();
        var instance = temp.Instance("demo");
        var saves = temp.Saves(instance);
        WriteWorld(saves, "Alpha");
        var existing = WriteWorld(saves, "Existing");
        File.WriteAllText(Path.Combine(existing, "keep.txt"), "keep");
        File.WriteAllText(Path.Combine(saves, "FileTarget"), "file");

        var editor = temp.Editor;
        foreach (var target in new[] { "Existing", "Alpha", "FileTarget" })
        {
            var act = () => editor.CopyAsync(instance, "Alpha", target, CancellationToken.None);
            var exception = (await act.Should().ThrowAsync<SurfaceEditException>()).Which;
            exception.Code.Should().Be(SurfaceErrorCodes.SurfaceEditRejected);
            exception.Message.Should().NotContain(temp.Root);
        }

        foreach (var bad in new[]
                 {
                     "../escape", "..\\escape", "/tmp/escape", "nested/name", ".", "..",
                     ".hidden", string.Empty, "   ",
                 })
        {
            var act = () => editor.CopyAsync(instance, "Alpha", bad, CancellationToken.None);
            await act.Should().ThrowAsync<SurfaceEditException>();
        }

        foreach (var bad in new[] { "../Alpha", "Alpha/../Beta", "nested/Alpha", string.Empty })
        {
            var act = () => editor.CopyAsync(instance, bad, "New", CancellationToken.None);
            await act.Should().ThrowAsync<SurfaceEditException>();
        }

        File.ReadAllText(Path.Combine(existing, "keep.txt")).Should().Be("keep");
        File.ReadAllText(Path.Combine(saves, "FileTarget")).Should().Be("file");
        Directory.EnumerateFileSystemEntries(saves)
            .Select(Path.GetFileName)
            .Should().BeEquivalentTo("Alpha", "Existing", "FileTarget");
        Directory.EnumerateFileSystemEntries(saves, ".copy-*").Should().BeEmpty();

        if (OperatingSystem.IsLinux())
        {
            var outside = Path.Combine(temp.Root, "outside-world");
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "secret.txt"), "secret");
            Directory.CreateSymbolicLink(Path.Combine(saves, "LinkedWorld"), outside);

            var linked = () => editor.CopyAsync(
                instance, "LinkedWorld", "Copy", CancellationToken.None);
            var linkedException = (await linked.Should().ThrowAsync<SurfaceEditException>()).Which;
            linkedException.Code.Should().Be(SurfaceErrorCodes.SurfaceEditRejected);
            Directory.Exists(Path.Combine(saves, "Copy")).Should().BeFalse();
            File.ReadAllText(Path.Combine(outside, "secret.txt")).Should().Be("secret");

            var missing = Path.Combine(temp.Root, "missing-target");
            Directory.CreateSymbolicLink(Path.Combine(saves, "Dangling"), missing);
            var dangling = () => editor.CopyAsync(
                instance, "Alpha", "Dangling", CancellationToken.None);
            await dangling.Should().ThrowAsync<SurfaceEditException>();
            new DirectoryInfo(Path.Combine(saves, "Dangling")).LinkTarget.Should().NotBeNull();
            Directory.Exists(missing).Should().BeFalse();
            File.Exists(missing).Should().BeFalse();
        }
    }

    [Fact]
    public async Task Copy_does_not_publish_or_leave_staging_when_cancelled_or_failing()
    {
        using var temp = new TempWorkspace();
        var instance = temp.Instance("demo");
        var saves = temp.Saves(instance);
        WriteWorld(saves, "Alpha");
        var editor = temp.Editor;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        var cancel = () => editor.CopyAsync(
            instance, "Alpha", "Cancelled", cancelled.Token);
        await cancel.Should().ThrowAsync<OperationCanceledException>();
        Directory.Exists(Path.Combine(saves, "Cancelled")).Should().BeFalse();
        Directory.EnumerateFileSystemEntries(saves, ".copy-*").Should().BeEmpty();

        if (!OperatingSystem.IsLinux())
            return;

        var root = Path.Combine(
            Path.GetTempPath(), "re-mce-" + Guid.NewGuid().ToString("N"));
        try
        {
            var workspace = new KernelWorkspace(Path.Combine(root, "k"));
            var shortInstance = new MinecraftInstance
            {
                Id = "d",
                DisplayName = "D",
                GameVersion = "1.21.1",
                StorageRoot = "w",
            };
            var shortSaves = Path.Combine(workspace.World, "w", "saves");
            var source = WriteWorld(shortSaves, "A");
            using var socket = new Socket(
                AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            var socketPath = Path.Combine(source, "not-a-regular-file");
            socketPath.Length.Should().BeLessThan(100);
            socket.Bind(new UnixDomainSocketEndPoint(socketPath));

            var shortEditor = new InstanceFileEditor(workspace);
            var failure = () => shortEditor.CopyAsync(
                shortInstance, "A", "B", CancellationToken.None);
            var exception = (await failure.Should().ThrowAsync<SurfaceEditException>()).Which;
            exception.Code.Should().Be(SurfaceErrorCodes.SurfaceEditRejected);
            exception.Message.Should().NotContain(root);
            Directory.Exists(Path.Combine(shortSaves, "B")).Should().BeFalse();
            Directory.EnumerateFileSystemEntries(shortSaves, ".copy-*").Should().BeEmpty();
        }
        finally
        {
            try
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public async Task Import_uses_confined_import_and_allows_an_empty_name()
    {
        using var temp = new TempWorkspace();
        var first = temp.Instance("first");
        var second = temp.Instance("second");
        var third = temp.Instance("third");
        var archives = Path.Combine(temp.Root, "archives");
        var archive = WriteArchive(
            archives, "Imported Pack.zip", "ArchiveWorld", "Imported World", "1.21.1", NewPlayed);
        var fallback = WriteArchive(
            archives, "fallback.zip", null, string.Empty, "1.20.1", OldPlayed);

        var editor = temp.Editor;
        await editor.ImportAsync(first, archive, "Explicit", CancellationToken.None);
        var firstSaves = temp.Saves(first);
        var explicitWorld = Path.Combine(firstSaves, "Explicit");
        File.Exists(Path.Combine(explicitWorld, "level.dat")).Should().BeTrue();
        File.Exists(Path.Combine(explicitWorld, "region", "r.0.0.mca")).Should().BeTrue();
        File.WriteAllText(Path.Combine(explicitWorld, "keep.txt"), "keep");

        var collision = () => editor.ImportAsync(
            first, archive, "Explicit", CancellationToken.None);
        var collisionException = (await collision.Should().ThrowAsync<SurfaceEditException>()).Which;
        collisionException.Code.Should().Be(SurfaceErrorCodes.SurfaceEditRejected);
        collisionException.Message.Should().NotContain(temp.Root);
        File.ReadAllText(Path.Combine(explicitWorld, "keep.txt")).Should().Be("keep");

        await editor.ImportAsync(second, archive, string.Empty, CancellationToken.None);
        var secondWorld = Path.Combine(temp.Saves(second), "Imported World");
        Directory.Exists(secondWorld).Should().BeTrue();
        File.WriteAllText(Path.Combine(secondWorld, "keep.txt"), "keep");

        var emptyCollision = () => editor.ImportAsync(
            second, archive, "", CancellationToken.None);
        await AssertRefusalAsync(emptyCollision, temp.Root);
        File.ReadAllText(Path.Combine(secondWorld, "keep.txt")).Should().Be("keep");
        Directory.EnumerateFileSystemEntries(temp.Saves(second), ".import-*").Should().BeEmpty();

        await editor.ImportAsync(third, fallback, "   ", CancellationToken.None);
        Directory.Exists(Path.Combine(temp.Saves(third), "fallback")).Should().BeTrue();

        var files = editor.Read(first);
        files.Worlds.Should().ContainSingle(world =>
            world.Id == "Explicit"
            && world.Name == "Imported World"
            && world.Version == "1.21.1"
            && world.LastPlayed == DateTimeOffset.FromUnixTimeMilliseconds(NewPlayed)
            && !world.Broken
            && Path.IsPathFullyQualified(world.Path));
        editor.Read(second).Worlds.Select(world => world.Id).Should().Equal("Imported World");
        editor.Read(third).Worlds.Select(world => world.Id).Should().Equal("fallback");

        if (OperatingSystem.IsLinux())
        {
            var missing = Path.Combine(temp.Root, "missing-target");
            var linked = Path.Combine(firstSaves, "Linked");
            Directory.CreateSymbolicLink(linked, missing);
            var linkedImport = () => editor.ImportAsync(
                first, archive, "Linked", CancellationToken.None);
            var linkedException = (await linkedImport.Should().ThrowAsync<SurfaceEditException>())
                .Which;
            linkedException.Code.Should().Be(SurfaceErrorCodes.SurfaceEditRejected);
            new DirectoryInfo(linked).LinkTarget.Should().NotBeNull();
            Directory.Exists(missing).Should().BeFalse();
            File.Exists(missing).Should().BeFalse();
        }
    }

    [Fact]
    public async Task Import_refuses_unsafe_or_unselected_archives_and_cleans_up()
    {
        using var temp = new TempWorkspace();
        var instance = temp.Instance("demo");
        var archives = Path.Combine(temp.Root, "archives");
        var valid = WriteArchive(
            archives, "valid.zip", "World", "World", "1.21.1", OldPlayed);
        var text = Path.Combine(archives, "not-really.zip");
        File.WriteAllText(text, "not a zip");
        var wrongExtension = Path.Combine(archives, "world.tar");
        File.WriteAllText(wrongExtension, "not a zip");
        var traversal = Path.Combine(archives, "traversal.zip");
        using (var zip = ZipFile.Open(traversal, ZipArchiveMode.Create))
        {
            AddEntry(zip, "level.dat", LevelDat("World", "1.21.1", OldPlayed));
            AddEntry(zip, "../escape.txt", Encoding.UTF8.GetBytes("escape"));
        }

        var linkEntry = Path.Combine(archives, "link-entry.zip");
        using (var zip = ZipFile.Open(linkEntry, ZipArchiveMode.Create))
        {
            AddEntry(zip, "level.dat", LevelDat("World", "1.21.1", OldPlayed));
            var entry = zip.CreateEntry("linked");
            entry.ExternalAttributes = unchecked((int)(0xA1FFu << 16));
            using var output = entry.Open();
            output.Write(Encoding.UTF8.GetBytes("outside"));
        }

        string? linkedArchive = null;
        if (OperatingSystem.IsLinux())
        {
            linkedArchive = Path.Combine(archives, "linked.zip");
            File.CreateSymbolicLink(linkedArchive, valid);
        }

        var editor = temp.Editor;
        Func<Task> nullPath = () =>
            editor.ImportAsync(instance, null!, "Attempt", CancellationToken.None);
        await AssertRefusalAsync(nullPath, temp.Root);

        var candidates = new List<string>
        {
            string.Empty,
            "   ",
            "valid.zip",
            text,
            wrongExtension,
            archives,
            traversal,
            linkEntry,
        };
        if (linkedArchive is not null)
            candidates.Add(linkedArchive);

        foreach (var candidate in candidates)
        {
            Func<Task> act = () =>
                editor.ImportAsync(instance, candidate, "Attempt", CancellationToken.None);
            await AssertRefusalAsync(act, temp.Root);
        }

        foreach (var badName in new[]
                 {
                     "../escape", "a/b", "a\\b", ".", "..", ".hidden",
                 })
        {
            Func<Task> act = () =>
                editor.ImportAsync(instance, valid, badName, CancellationToken.None);
            await AssertRefusalAsync(act, temp.Root);
        }

        File.Exists(Path.Combine(temp.Root, "escape.txt")).Should().BeFalse();
        var saves = temp.Saves(instance);
        if (Directory.Exists(saves))
            Directory.EnumerateFileSystemEntries(saves).Should().BeEmpty();
        Directory.Exists(temp.InstanceRoot(instance)).Should().BeFalse();

        await editor.ImportAsync(instance, valid, "Success", CancellationToken.None);
        Directory.Exists(Path.Combine(saves, "Success")).Should().BeTrue();
    }

    [Fact]
    public async Task Mutations_are_scoped_to_the_named_instance_and_not_siblings()
    {
        using var temp = new TempWorkspace();
        var first = temp.Instance("first");
        var second = temp.Instance("second");
        WriteWorld(temp.Saves(first), "Alpha", "Alpha", "1.21.1", OldPlayed);
        WriteWorld(temp.Saves(second), "Beta", "Beta", "1.21.1", NewPlayed);
        var archive = WriteArchive(
            Path.Combine(temp.Root, "archives"), "world.zip", "World", "Imported", "1.21.1", MiddlePlayed);

        var editor = temp.Editor;
        await editor.CopyAsync(first, "Alpha", "Copy", CancellationToken.None);
        await editor.ImportAsync(second, archive, "Imported", CancellationToken.None);

        var firstFiles = editor.Read(first);
        var secondFiles = editor.Read(second);
        firstFiles.Root.Should().Be(Path.GetFullPath(temp.InstanceRoot(first)));
        secondFiles.Root.Should().Be(Path.GetFullPath(temp.InstanceRoot(second)));
        firstFiles.Worlds.Select(world => world.Id).Should().BeEquivalentTo("Alpha", "Copy");
        secondFiles.Worlds.Select(world => world.Id).Should().BeEquivalentTo("Beta", "Imported");
        Directory.Exists(Path.Combine(temp.Saves(first), "Imported")).Should().BeFalse();
        Directory.Exists(Path.Combine(temp.Saves(second), "Copy")).Should().BeFalse();
    }

    [Fact]
    public async Task Read_and_mutations_refuse_a_linked_instance_root()
    {
        if (!OperatingSystem.IsLinux())
            return;

        using var temp = new TempWorkspace();
        var instance = temp.Instance("demo");
        var instanceParent = Path.Combine(
            temp.Workspace.World, "eco.minecraft", "instance");
        Directory.CreateDirectory(instanceParent);
        var outside = Path.Combine(temp.Root, "outside");
        Directory.CreateDirectory(Path.Combine(outside, "saves", "Alpha", "region"));
        File.WriteAllText(Path.Combine(outside, "saves", "Alpha", "level.dat"), "outside");
        Directory.CreateSymbolicLink(Path.Combine(instanceParent, "demo"), outside);

        var editor = temp.Editor;
        var read = () => editor.Read(instance);
        var readException = read.Should().Throw<SurfaceEditException>().Which;
        readException.Code.Should().Be(SurfaceErrorCodes.SurfaceEditRejected);
        readException.Message.Should().NotContain(temp.Root);

        var copy = () => editor.CopyAsync(instance, "Alpha", "Beta", CancellationToken.None);
        await AssertRefusalAsync(copy, temp.Root);

        var archive = WriteArchive(
            Path.Combine(temp.Root, "archives"), "world.zip", "World", "World", "1.21.1", OldPlayed);
        var import = () => editor.ImportAsync(instance, archive, "Imported", CancellationToken.None);
        await AssertRefusalAsync(import, temp.Root);

        Directory.EnumerateFileSystemEntries(Path.Combine(outside, "saves"))
            .Select(Path.GetFileName)
            .Should().Equal("Alpha");
    }

    [Fact]
    public async Task A_linked_saves_folder_is_hidden_from_reads_and_refused_by_mutations()
    {
        if (!OperatingSystem.IsLinux())
            return;

        using var temp = new TempWorkspace();
        var instance = temp.Instance("demo");
        var root = temp.InstanceRoot(instance);
        Directory.CreateDirectory(root);
        var outside = Path.Combine(temp.Root, "outside-saves");
        WriteWorld(outside, "Alpha", "Alpha", "1.21.1", OldPlayed);
        Directory.CreateSymbolicLink(Path.Combine(root, "saves"), outside);

        var editor = temp.Editor;
        var files = editor.Read(instance);

        files.Root.Should().Be(Path.GetFullPath(root));
        files.Folders.Should().NotContain(folder => folder.Label == "Saves");
        files.Worlds.Should().BeEmpty();

        var copy = () => editor.CopyAsync(instance, "Alpha", "Beta", CancellationToken.None);
        await AssertRefusalAsync(copy, temp.Root);

        var archive = WriteArchive(
            Path.Combine(temp.Root, "archives"), "world.zip", "World", "World", "1.21.1", OldPlayed);
        var import = () => editor.ImportAsync(instance, archive, "Imported", CancellationToken.None);
        await AssertRefusalAsync(import, temp.Root);

        Directory.EnumerateFileSystemEntries(outside)
            .Select(Path.GetFileName)
            .Should().Equal("Alpha");
    }

    private static async Task AssertRefusalAsync(Func<Task> action, string forbiddenPath)
    {
        var exception = (await action.Should().ThrowAsync<SurfaceEditException>()).Which;
        exception.Code.Should().Be(SurfaceErrorCodes.SurfaceEditRejected);
        exception.Message.Should().NotBeNullOrWhiteSpace();
        exception.Message.Should().NotContain(forbiddenPath);
    }

    private static string WriteWorld(
        string saves,
        string folder,
        string levelName = "Test World",
        string version = "1.21.1",
        long lastPlayed = OldPlayed)
    {
        var root = Path.Combine(saves, folder);
        Directory.CreateDirectory(Path.Combine(root, "region"));
        Directory.CreateDirectory(Path.Combine(root, "data"));
        File.WriteAllBytes(
            Path.Combine(root, "level.dat"), LevelDat(levelName, version, lastPlayed));
        File.WriteAllBytes(
            Path.Combine(root, "region", "r.0.0.mca"), [1, 2, 3, 4, 5, 6, 7, 8]);
        File.WriteAllText(Path.Combine(root, "data", "map.dat"), "map-data");
        return root;
    }

    private static string WriteBrokenWorld(string saves, string folder)
    {
        var root = Path.Combine(saves, folder);
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "level.dat"), "not valid nbt");
        return root;
    }

    private static string WriteArchive(
        string directory,
        string fileName,
        string? root,
        string levelName,
        string version,
        long lastPlayed)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var prefix = string.IsNullOrEmpty(root) ? string.Empty : root + "/";
        AddEntry(archive, prefix + "level.dat", LevelDat(levelName, version, lastPlayed));
        AddEntry(archive, prefix + "region/r.0.0.mca", [1, 2, 3, 4]);
        AddEntry(archive, prefix + "data/map.dat", Encoding.UTF8.GetBytes("map"));
        return path;
    }

    private static void AddEntry(ZipArchive archive, string name, byte[] bytes)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Fastest);
        using var output = entry.Open();
        output.Write(bytes);
    }

    private static byte[] LevelDat(string levelName, string version, long lastPlayed)
    {
        using var raw = new MemoryStream();
        raw.WriteByte(10); // TAG_Compound root
        WriteString(raw, string.Empty);
        raw.WriteByte(10); // TAG_Compound Data
        WriteString(raw, "Data");
        WriteStringTag(raw, "LevelName", levelName);
        WriteLongTag(raw, "LastPlayed", lastPlayed);
        raw.WriteByte(10); // TAG_Compound Version
        WriteString(raw, "Version");
        WriteStringTag(raw, "Name", version);
        raw.WriteByte(0); // end Version
        raw.WriteByte(0); // end Data
        raw.WriteByte(0); // end root

        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
            gzip.Write(raw.ToArray());
        return output.ToArray();
    }

    private static void WriteStringTag(MemoryStream stream, string name, string value)
    {
        stream.WriteByte(8);
        WriteString(stream, name);
        WriteString(stream, value);
    }

    private static void WriteLongTag(MemoryStream stream, string name, long value)
    {
        stream.WriteByte(4);
        WriteString(stream, name);
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteString(MemoryStream stream, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        Span<byte> length = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)bytes.Length);
        stream.Write(length);
        stream.Write(bytes);
    }

    private sealed class TempWorkspace : IDisposable
    {
        public TempWorkspace()
        {
            Root = Path.Combine(
                Path.GetTempPath(), "re-minecraft-editor-tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Workspace = new KernelWorkspace(Path.Combine(Root, "kernel"));
        }

        public string Root { get; }

        public KernelWorkspace Workspace { get; }

        public InstanceFileEditor Editor => new(Workspace);

        public MinecraftInstance Instance(string id, string? storageRoot = null) => new()
        {
            Id = id,
            DisplayName = id,
            GameVersion = "1.21.1",
            StorageRoot = storageRoot ?? $"eco.minecraft/instance/{id}",
        };

        public string InstanceRoot(MinecraftInstance instance) => Path.Combine(
            Workspace.World,
            instance.StorageRoot.Replace('/', Path.DirectorySeparatorChar));

        public string Saves(MinecraftInstance instance) =>
            Path.Combine(InstanceRoot(instance), "saves");

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
