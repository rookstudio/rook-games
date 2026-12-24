using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft.Catalog;
using Re.Eco.Minecraft.Instances;
using Re.Product;
using Re.Testing;
using ReLib.Meta.Abstractions;

namespace Re.Module.Minecraft.Tests;

/// <summary>The instance version editor reads the inspected descriptor, offers catalog choices
/// (including snapshots and compatible loader releases), and saves through the registry's own
/// version operation without touching the catalog, selection or unrelated state.</summary>
public sealed class InstanceVersionEditorTests
{
    [Fact]
    public async Task Read_projects_vanilla_with_pins_and_required_java_hint()
    {
        var store = new InMemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        var instance = await registry.CreateAsync(new CreateMinecraftInstance(
            "main", "Main", "1.21.1",
            Java: new MinecraftJavaPolicy(MinecraftJavaMode.Automatic, null, 21)));
        instance = await registry.SetComponentsAsync(instance.Id,
        [
            new MinecraftComponent { Uid = "org.lwjgl3", Version = "3.3.5", Order = 20 },
            new MinecraftComponent
            {
                Uid = "local.abc",
                Version = "r1",
                Enabled = false,
                Order = 20,
                Jar = "patches/custom.jar",
            },
            new MinecraftComponent { Uid = WellKnownUids.Minecraft, Version = "1.21.1", Order = -2 },
        ]);

        var components = InstanceVersionEditor.Read(instance);

        components.Version.Should().Be("1.21.1");
        components.Loader.Should().Be("vanilla");
        components.LoaderVersion.Should().BeEmpty();
        components.Pins.Should().Equal("local.abc r1 (disabled)", "org.lwjgl3 3.3.5");
        components.Java.Should().Be("Java 21");
    }

    [Fact]
    public async Task Read_reports_automatic_java_when_no_requirement_is_recorded()
    {
        var registry = new MinecraftInstanceRegistry(new InMemoryStore());
        var instance = await registry.CreateAsync(
            new CreateMinecraftInstance("main", "Main", "1.20.1"));

        var components = InstanceVersionEditor.Read(instance);

        components.Java.Should().Be("automatic");
        components.Pins.Should().BeEmpty();
    }

    [Theory]
    [InlineData("fabric", WellKnownUids.Fabric, "0.16.9")]
    [InlineData("quilt", WellKnownUids.Quilt, "0.27.0")]
    [InlineData("forge", WellKnownUids.Forge, "47.2.0")]
    [InlineData("neoforge", WellKnownUids.NeoForge, "21.1.0")]
    [InlineData("liteloader", WellKnownUids.LiteLoader, "1.12.2-SNAPSHOT")]
    public async Task Read_uses_lowercase_loader_tokens_and_the_pinned_version(
        string token,
        string uid,
        string version)
    {
        var registry = new MinecraftInstanceRegistry(new InMemoryStore());
        var instance = await registry.CreateAsync(new CreateMinecraftInstance(
            "main", "Main", "1.20.1", new MinecraftLoader(uid, version)));

        var components = InstanceVersionEditor.Read(instance);

        components.Loader.Should().Be(token);
        components.LoaderVersion.Should().Be(version);
    }

    [Fact]
    public async Task Choices_include_snapshots_newest_first_and_exclude_unsupported_versions()
    {
        var catalog = new FakeCatalog
        {
            Versions =
            [
                new MinecraftVersionInfo(
                    "1.20.1", "1.20.1", "release", "2023-06-12T00:00:00Z", false, true),
                new MinecraftVersionInfo(
                    "1.21.1-pre1", "1.21.1-pre1", "pre-release", "2024-06-14T00:00:00Z", false, true),
                new MinecraftVersionInfo(
                    "1.21.1", "1.21.1", "release", "2024-06-15T00:00:00Z", true, true),
                new MinecraftVersionInfo(
                    "1.20.6", "1.20.6", "release", "2024-04-30T00:00:00Z", false, false),
                new MinecraftVersionInfo(
                    "24w14a", "24w14a", "snapshot", "2024-04-03T00:00:00Z", false, true),
            ],
        };

        var choices = await InstanceVersionEditor.ChoicesAsync(
            catalog, string.Empty, "vanilla", includeVersions: true, CancellationToken.None);

        choices.Versions.Should().Equal("1.21.1", "1.21.1-pre1", "24w14a", "1.20.1");
        choices.Loaders.Should().BeEmpty();
        catalog.LoaderRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task Choices_filter_compatible_loader_releases_for_fabric_and_forge()
    {
        var catalog = new FakeCatalog
        {
            Loaders = (loader, version) => (loader, version) switch
            {
                ("fabric", "1.21.1") =>
                [
                    Release("fabric", "0.15.11", "2024-01-01T00:00:00Z"),
                    Release("fabric", "0.16.9", "2024-06-01T00:00:00Z"),
                    Release("fabric", "0.17.0", "2024-07-01T00:00:00Z", supported: false),
                ],
                ("fabric", "1.20.1") => [Release("fabric", "0.15.0", null)],
                ("forge", "1.20.1") =>
                [
                    Release("forge", "47.2.0", null),
                    Release("forge", "47.3.0", null),
                ],
                _ => [],
            },
        };

        var fabric = await InstanceVersionEditor.ChoicesAsync(
            catalog, " 1.21.1 ", " Fabric ", includeVersions: false, CancellationToken.None);

        fabric.Versions.Should().BeEmpty();
        fabric.Loaders.Should().Equal("0.16.9", "0.15.11");
        catalog.LoaderRequests.Should().ContainSingle().Which.Should().Be(("fabric", "1.21.1"));

        var forge = await InstanceVersionEditor.ChoicesAsync(
            catalog, "1.20.1", "forge", includeVersions: false, CancellationToken.None);

        forge.Loaders.Should().Equal("47.3.0", "47.2.0");

        var incompatible = await InstanceVersionEditor.ChoicesAsync(
            catalog, "1.21.1", "forge", includeVersions: false, CancellationToken.None);

        incompatible.Loaders.Should().BeEmpty();
    }

    [Fact]
    public async Task Choices_returns_both_lists_when_a_version_can_be_chosen_and_loaders_read()
    {
        var catalog = new FakeCatalog
        {
            Versions =
            [
                new MinecraftVersionInfo(
                    "1.21.1", "1.21.1", "release", "2024-06-15T00:00:00Z", true, true),
            ],
            Loaders = (loader, version) => loader == "fabric" && version == "1.21.1"
                ? [Release("fabric", "0.16.9", "2024-06-01T00:00:00Z")]
                : [],
        };

        var choices = await InstanceVersionEditor.ChoicesAsync(
            catalog, "1.21.1", WellKnownUids.Fabric, includeVersions: true, CancellationToken.None);

        choices.Versions.Should().Equal("1.21.1");
        choices.Loaders.Should().Equal("0.16.9");
    }

    [Fact]
    public async Task Choices_reject_unknown_loader_or_malformed_version_and_bound_catalog_failures()
    {
        var empty = new FakeCatalog();
        var unknownLoader = () => InstanceVersionEditor.ChoicesAsync(
            empty, "1.21.1", "rift", includeVersions: false, CancellationToken.None);
        var malformedVersion = () => InstanceVersionEditor.ChoicesAsync(
            empty, "../1.21.1", "fabric", includeVersions: false, CancellationToken.None);

        var unknown = (await unknownLoader.Should().ThrowAsync<SurfaceEditException>()).Which;
        unknown.Code.Should().Be(SurfaceErrorCodes.SurfaceEditRejected);
        unknown.Message.Should().NotContain("rift");

        var malformed = (await malformedVersion.Should().ThrowAsync<SurfaceEditException>()).Which;
        malformed.Code.Should().Be(SurfaceErrorCodes.SurfaceEditRejected);
        empty.LoaderRequests.Should().BeEmpty();

        var failing = new FakeCatalog { Failure = new IOException("/private/secret/index.json") };
        var versions = () => InstanceVersionEditor.ChoicesAsync(
            failing, "1.21.1", "vanilla", includeVersions: true, CancellationToken.None);
        var loaders = () => InstanceVersionEditor.ChoicesAsync(
            failing, "1.21.1", "fabric", includeVersions: false, CancellationToken.None);

        var versionsFailure = (await versions.Should().ThrowAsync<SurfaceEditException>()).Which;
        versionsFailure.Code.Should().Be(SurfaceErrorCodes.SurfaceEditRejected);
        versionsFailure.Message.Should().NotContain("secret").And.NotContain("/");

        var loadersFailure = (await loaders.Should().ThrowAsync<SurfaceEditException>()).Which;
        loadersFailure.Code.Should().Be(SurfaceErrorCodes.SurfaceEditRejected);
        loadersFailure.Message.Should().NotContain("secret").And.NotContain("/");
    }

    [Fact]
    public async Task Save_transitions_version_and_loader_and_preserves_unrelated_pins_and_state()
    {
        var store = new InMemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        var launch = new MinecraftLaunchSettings(
            MinimumMemoryMiB: 1024,
            MaximumMemoryMiB: 8192,
            Width: 1280,
            Height: 720,
            ServerAddress: "mc.example.net",
            ServerPort: 25566,
            Fullscreen: true);
        var java = new MinecraftJavaPolicy(MinecraftJavaMode.Managed, null, 21);
        var pack = new MinecraftPackProvenance("modrinth", "sodium", "0.6.0", "digest", "Sodium");
        var created = await registry.CreateAsync(new CreateMinecraftInstance(
            "target",
            "Target",
            "1.20.1",
            MinecraftLoader.Fabric("0.15.11"),
            SelectedAccountId: "account-one",
            Java: java,
            Launch: launch,
            DesiredModRevision: 7,
            Pack: pack,
            Group: "friends",
            Notes: "keep me"));
        var components = new[]
        {
            new MinecraftComponent { Uid = "org.lwjgl3", Version = "3.3.5", Order = 20 },
        };
        created = await registry.SetComponentsAsync(created.Id, components);
        created = created with { Install = new MinecraftInstallState("sealed-generation") };
        await store.SetAsync(new EntityRef(MinecraftInstance.ComponentId, created.Id), created);

        await InstanceVersionEditor.SaveAsync(
            registry, created, " 1.21.1 ", "forge", " 47.2.0 ", CancellationToken.None);

        var stored = (await registry.GetAsync(created.Id))!;
        stored.GameVersion.Should().Be("1.21.1");
        stored.Loader.Should().Be(MinecraftLoader.Forge("47.2.0"));
        stored.Install.Should().Be(new MinecraftInstallState());
        stored.Components.Should().BeEquivalentTo(components);
        stored.Java.Should().Be(java);
        stored.Launch.Should().Be(launch);
        stored.Pack.Should().Be(pack);
        stored.Group.Should().Be("friends");
        stored.Notes.Should().Be("keep me");
        stored.SelectedAccountId.Should().Be("account-one");
        stored.DesiredModRevision.Should().Be(7);
        stored.DisplayName.Should().Be("Target");
        stored.StorageRoot.Should().Be(created.StorageRoot);

        await InstanceVersionEditor.SaveAsync(
            registry, stored, "1.20.1", "vanilla", "ignored-on-vanilla", CancellationToken.None);

        var vanilla = (await registry.GetAsync(created.Id))!;
        vanilla.GameVersion.Should().Be("1.20.1");
        vanilla.Loader.Should().BeNull();
        vanilla.Components.Should().BeEquivalentTo(components);
    }

    [Theory]
    [InlineData("fabric", WellKnownUids.Fabric)]
    [InlineData("quilt", WellKnownUids.Quilt)]
    [InlineData("forge", WellKnownUids.Forge)]
    [InlineData("neoforge", WellKnownUids.NeoForge)]
    [InlineData("liteloader", WellKnownUids.LiteLoader)]
    public async Task Save_maps_each_supported_loader_token_to_its_pinned_uid(
        string token,
        string uid)
    {
        var registry = new MinecraftInstanceRegistry(new InMemoryStore());
        var instance = await registry.CreateAsync(
            new CreateMinecraftInstance("main", "Main", "1.20.1"));

        await InstanceVersionEditor.SaveAsync(
            registry, instance, "1.20.1", token, "1.2.3", CancellationToken.None);

        var stored = (await registry.GetAsync(instance.Id))!;
        stored.Loader.Should().Be(new MinecraftLoader(uid, "1.2.3"));
    }

    [Fact]
    public async Task Save_keeps_the_install_seal_when_the_pin_does_not_change()
    {
        var store = new InMemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        var created = await registry.CreateAsync(new CreateMinecraftInstance(
            "main", "Main", "1.21.1", MinecraftLoader.NeoForge("21.1.0")));
        created = created with { Install = new MinecraftInstallState("sealed-generation") };
        await store.SetAsync(new EntityRef(MinecraftInstance.ComponentId, created.Id), created);

        await InstanceVersionEditor.SaveAsync(
            registry, created, "1.21.1", "neoforge", "21.1.0", CancellationToken.None);

        (await registry.GetAsync(created.Id))!.Install.ActiveSeal.Should().Be("sealed-generation");
    }

    [Fact]
    public async Task Save_accepts_offline_typed_versions_and_loader_releases()
    {
        var registry = new MinecraftInstanceRegistry(new InMemoryStore());
        var instance = await registry.CreateAsync(
            new CreateMinecraftInstance("main", "Main", "1.20.1"));

        await InstanceVersionEditor.SaveAsync(
            registry, instance, "26.4-snapshot-10", "fabric", "0.99.0-typed", CancellationToken.None);

        var stored = (await registry.GetAsync(instance.Id))!;
        stored.GameVersion.Should().Be("26.4-snapshot-10");
        stored.Loader.Should().Be(MinecraftLoader.Fabric("0.99.0-typed"));
        (await registry.SelectedAsync()).Should().BeNull("saving never changes the selection");
    }

    [Fact]
    public async Task Save_rejects_invalid_inputs_with_bounded_refusals_and_no_writes()
    {
        var store = new InMemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        var instance = await registry.CreateAsync(new CreateMinecraftInstance(
            "main", "Main", "1.20.1", MinecraftLoader.Fabric("0.15.11")));
        (string? Version, string Loader, string LoaderVersion)[] cases =
        [
            (null, "vanilla", ""),
            ("   ", "vanilla", ""),
            ("../1.21.1", "vanilla", ""),
            ("1.21.1", "rift", "1.0.0"),
            ("1.21.1", "forge", ""),
            ("1.21.1", "forge", "../47.2.0"),
            ("1.21.1", "forge", "47.2.0/evil"),
        ];

        foreach (var (version, loader, loaderVersion) in cases)
        {
            var act = () => InstanceVersionEditor.SaveAsync(
                registry, instance, version!, loader, loaderVersion, CancellationToken.None);

            var exception = (await act.Should().ThrowAsync<SurfaceEditException>()).Which;
            exception.Code.Should().Be(SurfaceErrorCodes.SurfaceEditRejected);
            exception.Message.Should().NotBeNullOrWhiteSpace();
        }

        (await registry.GetAsync(instance.Id)).Should().BeEquivalentTo(instance);
    }

    [Fact]
    public async Task Save_refuses_an_instance_that_was_deleted_concurrently()
    {
        var registry = new MinecraftInstanceRegistry(new InMemoryStore());
        var instance = await registry.CreateAsync(
            new CreateMinecraftInstance("main", "Main", "1.20.1"));
        await registry.DeleteAsync(instance.Id);

        var act = () => InstanceVersionEditor.SaveAsync(
            registry, instance, "1.21.1", "vanilla", "", CancellationToken.None);

        var exception = (await act.Should().ThrowAsync<SurfaceEditException>()).Which;
        exception.Code.Should().Be(SurfaceErrorCodes.SurfaceEditRejected);
    }

    [Fact]
    public async Task Save_scope_is_the_inspected_instance_not_the_selected_one_and_keeps_files()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var targetId = await fixture.CreateInstanceAsync(
            "Target", version: "1.20.1", loader: "fabric", loaderVersion: "0.15.11");
        var otherId = await fixture.CreateInstanceAsync(
            "Other", version: "1.20.1", loader: "forge", loaderVersion: "47.2.0");
        await fixture.Ok("minecraft", "instance", "use", otherId);
        var registry = new MinecraftInstanceRegistry(fixture.Host.ModuleStore);
        var target = (await registry.GetAsync(targetId))!;
        var other = (await registry.GetAsync(otherId))!;

        var worldDir = Path.Combine(fixture.StorageRoot(targetId), "saves", "world");
        Directory.CreateDirectory(worldDir);
        var levelPath = Path.Combine(worldDir, "level.dat");
        await File.WriteAllTextAsync(levelPath, "world-data");

        await InstanceVersionEditor.SaveAsync(
            registry, target, "1.21.1", "neoforge", "21.1.0", CancellationToken.None);

        var saved = (await registry.GetAsync(targetId))!;
        saved.GameVersion.Should().Be("1.21.1");
        saved.Loader.Should().Be(MinecraftLoader.NeoForge("21.1.0"));
        (await registry.SelectedAsync())!.Id.Should().Be(otherId);
        (await registry.GetAsync(otherId)).Should().BeEquivalentTo(other);
        File.Exists(levelPath).Should().BeTrue();
        (await File.ReadAllTextAsync(levelPath)).Should().Be("world-data");
    }

    private static MinecraftLoaderReleaseInfo Release(
        string loader,
        string version,
        string? releaseTime,
        bool supported = true) =>
        new("all", new MinecraftLoaderInfo(
            loader,
            Uid(loader),
            version,
            version,
            "release",
            releaseTime,
            false,
            supported));

    private static string Uid(string loader) => loader switch
    {
        "fabric" => WellKnownUids.Fabric,
        "quilt" => WellKnownUids.Quilt,
        "forge" => WellKnownUids.Forge,
        "neoforge" => WellKnownUids.NeoForge,
        "liteloader" => WellKnownUids.LiteLoader,
        _ => loader,
    };

    private sealed class FakeCatalog : IMinecraftVersionCatalog
    {
        public IReadOnlyList<MinecraftVersionInfo> Versions { get; init; } = [];

        public Func<string, string?, IReadOnlyList<MinecraftLoaderReleaseInfo>> Loaders
        {
            get;
            init;
        } = (_, _) => [];

        public Exception? Failure { get; init; }

        public List<(string Loader, string? Version)> LoaderRequests { get; } = [];

        public int VersionRequests { get; private set; }

        public Task<IReadOnlyList<MinecraftVersionInfo>> ListVersionsAsync(
            CancellationToken ct = default)
        {
            Fail();
            VersionRequests++;
            return Task.FromResult(Versions);
        }

        public Task<IReadOnlyList<MinecraftLoaderInfo>> ListLoadersAsync(
            string minecraftVersion,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MinecraftLoaderInfo>>([]);

        public Task<IReadOnlyList<string>> CompatibleGameVersionsAsync(
            string loaderUid,
            string loaderVersion,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<MinecraftLoaderReleaseInfo>> ListLoaderVersionsAsync(
            string loader,
            string? minecraftVersion = null,
            CancellationToken ct = default)
        {
            Fail();
            LoaderRequests.Add((loader, minecraftVersion));
            return Task.FromResult(Loaders(loader, minecraftVersion));
        }

        public Task<CatalogRefreshResult> RefreshAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        private void Fail()
        {
            if (Failure is not null)
                throw Failure;
        }
    }
}
