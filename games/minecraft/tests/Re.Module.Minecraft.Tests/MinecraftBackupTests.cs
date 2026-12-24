using System.Net;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Mods;
using Re.Module.Sdk;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>The backup contribution must classify every durable instance against the local state a
/// restore actually needs: the active mod generation, sealed user data, and a Prism instance's own
/// index. Nothing here touches the network or writes a file.</summary>
public sealed class MinecraftBackupTests
{
    [Fact]
    public async Task RookInstanceClassifiesGenerationUserDataAndGeneratedTrees()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync(
            configuration: NoPrism());
        var instance = await fixture.CreateInstanceAsync("Demo");
        var storage = fixture.StorageRoot(instance);
        var generation = "generation-one";

        var remoteBytes = Encoding.UTF8.GetBytes("remote mod bytes");
        var modifiedExpected = Encoding.UTF8.GetBytes("expected mod bytes");
        var modifiedActual = Encoding.UTF8.GetBytes("tampered mod bytes");

        var remote = Artifact("sodium", "file-remote", "remote.jar", remoteBytes);
        var modified = Artifact("lithium", "file-modified", "modified.jar", modifiedExpected);
        var activeOnly = Artifact("active", "file-active", "active.jar", "active"u8.ToArray());
        var recipe = new ModGenerationRecipe(
            generation,
            [
                Item(generation, remote),
                Item(generation, modified),
            ]);
        var activeRecipe = new ModGenerationRecipe(
            "generation-active",
            [Item("generation-active", activeOnly)]);
        var state = new MinecraftModDesiredState
        {
            Revision = 2,
            Requested = [new RequestedModRoot("modrinth", "sodium")],
            Pending = new ResolvedModLock(
                2, [new ModPin(remote), new ModPin(modified)], recipe),
            Active = new ResolvedModLock(
                1, [new ModPin(activeOnly)], activeRecipe),
        };

        await fixture.Host.ModuleStore.SetAsync(
            new EntityRef(MinecraftModDesiredState.ComponentId, instance), state);

        WriteBytes(storage, $"mod-generations/{generation}/mods/remote.jar", remoteBytes);
        var game = (await fixture.Host.ListGamesAsync()).Single(status => status.Id == MinecraftPlugin.EcosystemId);
        var target = (await game.InspectAsync()).Targets.Single(row => row.Id == instance);
        target.HasCapability(GameTargetCapabilities.Backup).Should().BeTrue(
            "a loader can use the generation directly without a top-level mods directory");
        WriteBytes(storage, $"mod-generations/{generation}/mods/modified.jar", modifiedActual);
        WriteBytes(
            storage,
            $"mod-generations/{activeRecipe.Generation}/mods/active.jar",
            "active"u8.ToArray());
        WriteBytes(storage, "mods/legacy.jar", Encoding.UTF8.GetBytes("manual jar"));
        // A Forge-like instance projects the generation into mods/ as well. It is the same mod,
        // so the projected copy must not appear twice in the backup.
        WriteBytes(storage, "mods/remote.jar", remoteBytes);
        WriteBytes(storage, "saves/World/level.dat", Encoding.UTF8.GetBytes("world"));
        WriteBytes(storage, "config/settings.txt", Encoding.UTF8.GetBytes("config"));
        WriteBytes(storage, "resourcepacks/rp.zip", Encoding.UTF8.GetBytes("rp"));
        WriteBytes(storage, "shaderpacks/shader.zip", Encoding.UTF8.GetBytes("shader"));
        WriteBytes(storage, "screenshots/shot.png", Encoding.UTF8.GetBytes("shot"));
        WriteBytes(storage, "options.txt", Encoding.UTF8.GetBytes("options"));
        WriteBytes(storage, "servers.dat", Encoding.UTF8.GetBytes("servers"));
        WriteBytes(storage, "logs/latest.log", Encoding.UTF8.GetBytes("log"));
        WriteBytes(storage, "assets/objects/ab/hash", Encoding.UTF8.GetBytes("asset"));
        WriteBytes(storage, "libraries/lib.jar", Encoding.UTF8.GetBytes("library"));
        WriteBytes(storage, "versions/1.20.1/1.20.1.json", Encoding.UTF8.GetBytes("version"));

        var backup = await BackupAsync(fixture);
        var set = backup.Should().ContainSingle().Subject;
        set.Id.Should().Be("demo");
        set.DisplayName.Should().Be("Demo");
        set.Root.Should().Be(Path.GetFullPath(storage));
        set.RestoreHint.Should().Contain("instance repair");

        var remoteItem = set.Items.Single(item =>
            item.SourcePath.EndsWith(
                Path.Combine("mod-generations", generation, "mods", "remote.jar"),
                StringComparison.Ordinal));
        remoteItem.Class.Should().Be(BackupContentClass.RemoteContent);
        remoteItem.Remote!.Locator.Should().Be("modrinth:sodium:file-remote");
        remoteItem.Remote.Sha256.Should().Be(Sha256(remoteBytes));

        var modifiedItem = set.Items.Single(item =>
            item.SourcePath.EndsWith(
                Path.Combine("mod-generations", generation, "mods", "modified.jar"),
                StringComparison.Ordinal));
        modifiedItem.Class.Should().Be(BackupContentClass.LocalContent);
        modifiedItem.Reason.Should().Contain("differs");
        set.Warnings.Should().Contain(warning => warning.Contains("modified.jar"));

        set.Items.Should().ContainSingle(item =>
            item.SourcePath.EndsWith(
                Path.Combine("mods", "legacy.jar"), StringComparison.Ordinal)
            && item.Class == BackupContentClass.LocalContent);
        set.Items.Should().NotContain(item =>
            item.SourcePath == Path.Combine(storage, "mods", "remote.jar"));
        set.Items.Should().NotContain(item =>
            item.SourcePath.EndsWith(
                Path.Combine("mod-generations", activeRecipe.Generation, "mods", "active.jar"),
                StringComparison.Ordinal));

        set.Items.Should().Contain(item =>
            item.SourcePath == Path.Combine(storage, "saves")
            && item.Class == BackupContentClass.LocalContent);
        set.Items.Should().Contain(item =>
            item.SourcePath == Path.Combine(storage, "config")
            && item.Class == BackupContentClass.LocalContent);
        set.Items.Should().Contain(item =>
            item.SourcePath == Path.Combine(storage, "resourcepacks"));
        set.Items.Should().Contain(item =>
            item.SourcePath == Path.Combine(storage, "shaderpacks"));
        set.Items.Should().Contain(item =>
            item.SourcePath == Path.Combine(storage, "screenshots"));
        set.Items.Should().Contain(item =>
            item.SourcePath == Path.Combine(storage, "options.txt"));
        set.Items.Should().Contain(item =>
            item.SourcePath == Path.Combine(storage, "servers.dat"));

        set.Items.Should().NotContain(item =>
            item.Class == BackupContentClass.LocalContent
            && (Normalize(item.SourcePath).Contains("/logs/", StringComparison.Ordinal)
                || Normalize(item.SourcePath).Contains("/assets/", StringComparison.Ordinal)
                || Normalize(item.SourcePath).Contains("/libraries/", StringComparison.Ordinal)
                || Normalize(item.SourcePath).Contains("/versions/", StringComparison.Ordinal)));
        set.Items.Should().Contain(item =>
            item.Class == BackupContentClass.Excluded
            && item.SourcePath == Path.Combine(storage, "logs")
            && !string.IsNullOrWhiteSpace(item.Reason));
        set.Items.Should().Contain(item =>
            item.Class == BackupContentClass.Excluded
            && item.SourcePath == Path.Combine(storage, "assets"));
    }

    [Fact]
    public async Task RookMissingGenerationItemUsesKnownSha256OrWarns()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync(
            configuration: NoPrism());
        var instance = await fixture.CreateInstanceAsync("Missing");
        Directory.CreateDirectory(fixture.StorageRoot(instance));
        const string generation = "generation-missing";

        var known = Artifact("sodium", "file-known", "known.jar", "known bytes"u8.ToArray());
        var unknown = Artifact(
            "lithium",
            "file-unknown",
            "unknown.jar",
            "unknown bytes"u8.ToArray(),
            sha256: false);
        var recipe = new ModGenerationRecipe(
            generation,
            [
                Item(generation, known),
                Item(generation, unknown),
            ]);
        await fixture.Host.ModuleStore.SetAsync(
            new EntityRef(MinecraftModDesiredState.ComponentId, instance),
            new MinecraftModDesiredState
            {
                Revision = 1,
                Active = new ResolvedModLock(
                    1, [new ModPin(known), new ModPin(unknown)], recipe),
            });

        var backup = await BackupAsync(fixture);
        var set = backup.Should().ContainSingle().Subject;

        var knownItem = set.Items.Single(item =>
            item.SourcePath.EndsWith(
                Path.Combine("mods", "known.jar"), StringComparison.Ordinal));
        knownItem.Class.Should().Be(BackupContentClass.RemoteContent);
        knownItem.Remote!.Locator.Should().Be("modrinth:sodium:file-known");
        knownItem.Remote.Sha256.Should().Be(Sha256("known bytes"u8.ToArray()));

        set.Items.Should().NotContain(item =>
            item.SourcePath.EndsWith(
                Path.Combine("mods", "unknown.jar"), StringComparison.Ordinal));
        set.Warnings.Should().Contain(warning => warning.Contains("SHA-256"));
    }

    [Fact]
    public async Task PrismInstanceClassifiesIndexModsAndMetadataFromConfiguredRoot()
    {
        var prismData = Path.Combine(
            Path.GetTempPath(),
            "re-minecraft-prism-tests",
            Guid.NewGuid().ToString("n"));
        var instance = Path.Combine(prismData, "instances", "MyPack");
        Directory.CreateDirectory(Path.Combine(instance, "mods"));
        Directory.CreateDirectory(Path.Combine(instance, ".index"));
        Directory.CreateDirectory(Path.Combine(instance, ".minecraft", "saves", "World"));
        File.WriteAllText(Path.Combine(instance, "instance.cfg"), "name=My Pack\nInstanceType=OneSix\n");
        File.WriteAllText(Path.Combine(instance, "mmc-pack.json"), "{}");

        var remoteBytes = Encoding.UTF8.GetBytes("prism remote mod");
        WriteFile(instance, ".minecraft/mods/remote.jar", remoteBytes);
        WriteFile(instance, ".minecraft/mods/modified.jar", "tampered"u8.ToArray());
        WriteFile(instance, ".minecraft/mods/local.jar", "manual"u8.ToArray());
        WriteFile(instance, ".minecraft/mods/bad.jar", "bad"u8.ToArray());
        WriteFile(instance, ".minecraft/mods/disabled.jar.disabled", "disabled mod"u8.ToArray());
        WriteFile(instance, ".minecraft/saves/World/level.dat", "world"u8.ToArray());
        WriteFile(instance, ".minecraft/options.txt", "options"u8.ToArray());

        WriteIndex(
            instance, "remote.pw.toml", "remote.jar", remoteBytes,
            url: "https://example.invalid/remote.jar", modId: "sodium", version: "1.0");
        WriteIndex(
            instance, "modified.pw.toml", "modified.jar",
            "expected"u8.ToArray(), url: "https://example.invalid/modified.jar");
        // The file is indexed under its enabled name, while the file on disk keeps .disabled.
        WriteIndex(
            instance, "disabled.pw.toml", "disabled.jar", "disabled mod"u8.ToArray(),
            url: "https://example.invalid/disabled.jar");
        File.WriteAllText(
            Path.Combine(instance, ".index", "bad.pw.toml"),
            "filename = \"bad.jar\"\n[download]\nhash-format = \"sha512\"\nhash = \"not-a-digest\"\n");

        try
        {
            await using var fixture = await MinecraftModuleFixture.StartAsync(
                configuration: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [MinecraftBackupGame.PrismInstancesSetting] = prismData,
                });

            var backup = await BackupAsync(fixture);
            var set = backup.Should().ContainSingle().Subject;
            set.Id.Should().Be("prism-mypack");
            set.DisplayName.Should().Be("My Pack");
            set.Root.Should().Be(Path.GetFullPath(instance));
            set.Warnings.Should().Contain(warning => warning.Contains("bad.pw.toml"));

            set.Items.Should().Contain(item =>
                item.Class == BackupContentClass.Metadata
                && item.SourcePath == Path.Combine(instance, "instance.cfg"));
            set.Items.Should().Contain(item =>
                item.Class == BackupContentClass.Metadata
                && item.SourcePath == Path.Combine(instance, "mmc-pack.json"));
            set.Items.Should().Contain(item =>
                item.Class == BackupContentClass.Metadata
                && item.SourcePath == Path.Combine(instance, ".index"));

            var remote = set.Items.Single(item =>
                item.SourcePath == Path.Combine(instance, ".minecraft", "mods", "remote.jar"));
            remote.Class.Should().Be(BackupContentClass.RemoteContent);
            remote.Remote!.Locator.Should().Be("https://example.invalid/remote.jar");
            remote.Remote.Sha256.Should().Be(Sha256(remoteBytes));

            var modified = set.Items.Single(item =>
                item.SourcePath == Path.Combine(instance, ".minecraft", "mods", "modified.jar"));
            modified.Class.Should().Be(BackupContentClass.LocalContent);
            modified.Reason.Should().Contain("differs");

            set.Items.Should().ContainSingle(item =>
                item.SourcePath == Path.Combine(instance, ".minecraft", "mods", "local.jar")
                && item.Class == BackupContentClass.LocalContent);
            set.Items.Should().ContainSingle(item =>
                item.SourcePath == Path.Combine(instance, ".minecraft", "mods", "bad.jar")
                && item.Class == BackupContentClass.LocalContent);

            var disabled = set.Items.Single(item =>
                item.SourcePath == Path.Combine(instance, ".minecraft", "mods", "disabled.jar.disabled"));
            disabled.Class.Should().Be(BackupContentClass.RemoteContent);
            disabled.Reason.Should().Contain("disabled");

            set.Items.Should().Contain(item =>
                item.SourcePath == Path.Combine(instance, ".minecraft", "saves")
                && item.Class == BackupContentClass.LocalContent);
            set.Items.Should().Contain(item =>
                item.SourcePath == Path.Combine(instance, ".minecraft", "options.txt")
                && item.Class == BackupContentClass.LocalContent);
        }
        finally
        {
            DeleteTree(prismData);
        }
    }

    [Fact]
    public async Task RestoreFetchesADirectRemoteJarAndVerifiesItsDigest()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync(
            configuration: NoPrism());
        var root = Path.Combine(
            Path.GetTempPath(), "re-minecraft-restore-tests", Guid.NewGuid().ToString("n"));
        var target = Path.Combine(root, "mods", "remote.jar");
        var bytes = Encoding.UTF8.GetBytes("remote jar bytes");
        try
        {
            using var http = new HttpClient(new BytesHandler(bytes));
            var game = new MinecraftBackupGame(
                () => fixture.Host.ModuleStore,
                fixture.Workspace,
                new EmptySaves(),
                http: http);
            var result = await game.RestoreAsync(new BackupRestoreContext(
                MinecraftReadiness.EcosystemId,
                [
                    new BackupRestoreSet("instance", root, null,
                    [
                        new BackupRestoreItem(
                            target,
                            BackupContentClass.RemoteContent,
                            Bundled: false,
                            "remote",
                            new BackupRemoteArtifact(
                                "https://cdn.example.invalid/remote.jar", Sha256(bytes))),
                    ]),
                ],
                AllowNetwork: true));

            result.Failures.Should().BeEmpty();
            result.Fetched.Should().Be(1);
            File.ReadAllBytes(target).Should().Equal(bytes);
        }
        finally
        {
            DeleteTree(root);
        }
    }

    [Fact]
    public async Task RestoreWithoutNetworkSkipsRemoteItemsWithAWarning()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync(
            configuration: NoPrism());
        var root = Path.Combine(
            Path.GetTempPath(), "re-minecraft-restore-tests", Guid.NewGuid().ToString("n"));
        var target = Path.Combine(root, "mods", "remote.jar");
        var bytes = Encoding.UTF8.GetBytes("remote jar bytes");
        try
        {
            using var handler = new CountingHandler(bytes);
            using var http = new HttpClient(handler);
            var game = new MinecraftBackupGame(
                () => fixture.Host.ModuleStore,
                fixture.Workspace,
                new EmptySaves(),
                http: http);
            var result = await game.RestoreAsync(new BackupRestoreContext(
                MinecraftReadiness.EcosystemId,
                [
                    new BackupRestoreSet("instance", root, null,
                    [
                        new BackupRestoreItem(
                            target,
                            BackupContentClass.RemoteContent,
                            Bundled: false,
                            "remote",
                            new BackupRemoteArtifact(
                                "https://cdn.example.invalid/remote.jar", Sha256(bytes))),
                    ]),
                ],
                AllowNetwork: false));

            result.Fetched.Should().Be(0);
            result.Failures.Should().BeEmpty();
            result.Warnings.Should().ContainSingle(warning =>
                warning.Contains("network access is disabled", StringComparison.Ordinal)
                && warning.Contains("instance repair --allow-sources", StringComparison.Ordinal));
            handler.Requests.Should().Be(0);
            File.Exists(target).Should().BeFalse();
        }
        finally
        {
            DeleteTree(root);
        }
    }

    [Fact]
    public async Task PrismReadsTheGameModsIndexUsedByTheLauncher()
    {
        var prismData = Path.Combine(
            Path.GetTempPath(),
            "re-minecraft-prism-tests",
            Guid.NewGuid().ToString("n"));
        var instance = Path.Combine(prismData, "instances", "RealLayout");
        try
        {
            var remoteBytes = Encoding.UTF8.GetBytes("real layout mod");
            WriteFile(instance, "minecraft/mods/remote.jar", remoteBytes);
            WriteFile(
                instance,
                "minecraft/mods/.index/remote.pw.toml",
                Encoding.UTF8.GetBytes(
                    Index("remote.jar", "https://example.invalid/remote.jar", remoteBytes)));
            File.WriteAllText(Path.Combine(instance, "instance.cfg"), "name=Real Layout\n");
            File.WriteAllText(Path.Combine(instance, "mmc-pack.json"), "{}");

            await using var fixture = await MinecraftModuleFixture.StartAsync(
                configuration: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [MinecraftBackupGame.PrismInstancesSetting] = prismData,
                });

            var set = (await BackupAsync(fixture)).Should().ContainSingle().Subject;
            var remote = set.Items.Single(item =>
                item.SourcePath == Path.Combine(instance, "minecraft", "mods", "remote.jar"));
            remote.Class.Should().Be(BackupContentClass.RemoteContent);
            remote.Remote!.Locator.Should().Be("https://example.invalid/remote.jar");
            set.Items.Should().Contain(item =>
                item.Class == BackupContentClass.Metadata
                && item.SourcePath == Path.Combine(instance, "minecraft", "mods", ".index"));
        }
        finally
        {
            DeleteTree(prismData);
        }
    }

    [Fact]
    public async Task PrismStandardXdgLocationIsDiscoveredAndEmptyStateReturnsNothing()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var xdg = Path.Combine(
            Path.GetTempPath(),
            "re-minecraft-prism-xdg-tests",
            Guid.NewGuid().ToString("n"));
        var home = Path.Combine(
            Path.GetTempPath(),
            "re-minecraft-home-tests",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(home);
        var instance = Path.Combine(xdg, "PrismLauncher", "instances", "StandardPack");
        Directory.CreateDirectory(Path.Combine(instance, "minecraft", "mods"));
        File.WriteAllText(Path.Combine(instance, "instance.cfg"), "name=Standard Pack\n");
        File.WriteAllText(Path.Combine(instance, "mmc-pack.json"), "{}");
        File.WriteAllText(
            Path.Combine(instance, "minecraft", "mods", "local.jar"), "manual mod");

        try
        {
            var none = new MinecraftBackupGame(
                () => fixture.Host.ModuleStore,
                fixture.Workspace,
                new EmptySaves(),
                environment: key => string.Equals(key, "HOME", StringComparison.Ordinal)
                    ? home
                    : null);
            (await none.DescribeAsync()).Should().BeEmpty();

            var discovered = new MinecraftBackupGame(
                () => fixture.Host.ModuleStore,
                fixture.Workspace,
                new EmptySaves(),
                environment: key => key switch
                {
                    "XDG_DATA_HOME" => xdg,
                    "HOME" => home,
                    _ => null,
                });
            var set = (await discovered.DescribeAsync()).Should().ContainSingle().Subject;
            set.Id.Should().Be("prism-standardpack");
            set.DisplayName.Should().Be("Standard Pack");
            set.Root.Should().Be(Path.GetFullPath(instance));
            set.Items.Should().Contain(item =>
                item.SourcePath == Path.Combine(instance, "minecraft", "mods", "local.jar")
                && item.Class == BackupContentClass.LocalContent);
        }
        finally
        {
            DeleteTree(xdg);
            DeleteTree(home);
        }
    }

    private static IReadOnlyDictionary<string, string> NoPrism() =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [MinecraftBackupGame.PrismInstancesSetting] = Path.Combine(
                Path.GetTempPath(),
                "re-minecraft-no-prism",
                Guid.NewGuid().ToString("n")),
        };

    private static async Task<IReadOnlyList<BackupSet>> BackupAsync(MinecraftModuleFixture fixture)
    {
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        return await game.Should().BeAssignableTo<IBackupGame>().Subject.DescribeBackupAsync();
    }

    private static ModArtifact Artifact(
        string project,
        string fileId,
        string fileName,
        byte[] bytes,
        bool sha256 = true)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sha512"] = Sha512(bytes),
        };
        if (sha256)
            hashes["sha256"] = Sha256(bytes);
        return new ModArtifact(
            "modrinth",
            project,
            fileId,
            "1.0.0",
            new Uri("https://example.invalid/" + fileName),
            new Uri("https://example.invalid/project/" + project),
            hashes,
            bytes.Length,
            fileName,
            new ModCompatibility(["1.20.1"], ["fabric"]),
            []);
    }

    private static ModGenerationItem Item(string generation, ModArtifact artifact) => new(
        $"mod-generations/{generation}/mods/{artifact.FileName}",
        artifact.DownloadUrl,
        artifact.ProvenanceUrl,
        "sha512:" + artifact.Hashes["sha512"],
        artifact.ExactSize,
        artifact.Provider,
        artifact.ProjectId,
        artifact.FileId);

    private static void WriteIndex(
        string instance,
        string fileName,
        string modFileName,
        byte[] bytes,
        string url,
        string? modId = null,
        string? version = null)
    {
        var text = Index(modFileName, url, bytes);
        if (modId is not null && version is not null)
            text += $"\n[update.modrinth]\nmod-id = \"{modId}\"\nversion = \"{version}\"\n";
        File.WriteAllText(Path.Combine(instance, ".index", fileName), text);
    }

    private static string Index(string modFileName, string url, byte[] bytes) =>
        $"filename = \"{modFileName}\"\n"
        + "[download]\n"
        + $"url = \"{url}\"\n"
        + "hash-format = \"sha512\"\n"
        + $"hash = \"{Sha512(bytes)}\"\n";

    private static void WriteBytes(string root, string relative, byte[] bytes)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private static void WriteFile(string root, string relative, byte[] bytes) =>
        WriteBytes(root, relative, bytes);

    private static string Sha512(byte[] bytes) =>
        Convert.ToHexStringLower(SHA512.HashData(bytes));

    private static string Normalize(string path) =>
        path.Replace(Path.DirectorySeparatorChar, '/');

    private static string Sha256(byte[] bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void DeleteTree(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class BytesHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes),
            });
    }

    private sealed class CountingHandler(byte[] bytes) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes),
            });
        }
    }

    private sealed class EmptySaves : ISaveGame
    {
        public string GameId => MinecraftReadiness.EcosystemId;

        public Task<IReadOnlyList<SaveSet>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SaveSet>>([]);

        public Task<SaveSet?> GetAsync(string instanceId, CancellationToken ct = default) =>
            Task.FromResult<SaveSet?>(null);
    }
}
