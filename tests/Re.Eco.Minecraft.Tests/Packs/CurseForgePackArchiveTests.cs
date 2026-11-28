using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Re.Eco.Minecraft.Packs;
using Re.Eco.Minecraft.Packs.CurseForge;

namespace Re.Eco.Minecraft.Tests.Packs;

/// <summary>What inspecting a CurseForge modpack proves before a byte is placed: the manifest's
/// Minecraft version and its <c>name-version</c> loader ids become the roots the rest of the
/// ecosystem speaks; each <c>projectID</c>/<c>fileID</c> pair resolves through the API seam into a
/// governed download whose target directory the resolved class id decides; a file whose author opted
/// out (the resolver returns null) is a conflict rather than a silent drop; and the archive's
/// <c>overrides/</c> tree stages exactly as an mrpack's does. The resolver is a canned fake, so a
/// wrong field name, an unsafe entry, or a lost download all fail here rather than against the live
/// API.</summary>
public sealed class CurseForgePackArchiveTests
{
    [Fact]
    public async Task ResolvesFilesToDownloadsUnderTheDirectoryTheirClassIdDecides()
    {
        var resolver = new FakeResolver();
        resolver.Add(238222, 111, File("sodium.jar", classId: 6));           // a mod
        resolver.Add(300000, 222, File("faithful.zip", classId: 12));        // a resource pack
        resolver.Add(400000, 333, File("complementary.zip", classId: 6552)); // a shader pack
        var archive = Build(Manifest(
            "1.20.1", [("fabric", "0.15.11")],
            (238222, 111), (300000, 222), (400000, 333)));

        var pack = await new CurseForgePackArchive(resolver).InspectAsync(archive);

        pack.Format.Should().Be("curseforge");
        pack.Conflicts.Should().BeEmpty();
        pack.ComponentRoots.Should().BeEquivalentTo(new[]
        {
            new PackComponentRoot("net.minecraft", "1.20.1"),
            new PackComponentRoot("net.fabricmc.fabric-loader", "0.15.11"),
        });
        pack.ComponentRoots[0].Uid.Should().Be("net.minecraft", "Minecraft is named first");
        pack.Downloads.Select(download => download.Target).Should().BeEquivalentTo(
            "mods/sodium.jar", "resourcepacks/faithful.zip", "shaderpacks/complementary.zip");
        var mod = pack.Downloads.Single(download => download.Target == "mods/sodium.jar");
        mod.ProviderProjectId.Should().Be("238222");
        mod.ProviderVersionId.Should().Be("111");
        mod.Hashes["sha1"].Should().HaveLength(40);

        // The whole point: what inspection returns must plan without further trust.
        var pending = PackDesiredStatePlanner.PlanImport(pack);
        pending.Recipe.Downloads.Select(download => download.Target)
            .Should().Contain("mods/sodium.jar");
    }

    [Fact]
    public async Task MapsEveryKnownLoaderNameToItsComponentUid()
    {
        var resolver = new FakeResolver();
        var forge = Build(Manifest("1.20.1", [("forge", "47.2.0")]));
        var neo = Build(Manifest("1.21.1", [("neoforge", "21.1.5")]));
        var quilt = Build(Manifest("1.20.1", [("quilt", "0.26.0")]));

        (await new CurseForgePackArchive(resolver).InspectAsync(forge)).ComponentRoots
            .Should().ContainEquivalentOf(new PackComponentRoot("net.minecraftforge", "47.2.0"));
        (await new CurseForgePackArchive(resolver).InspectAsync(neo)).ComponentRoots
            .Should().ContainEquivalentOf(new PackComponentRoot("net.neoforged", "21.1.5"));
        (await new CurseForgePackArchive(resolver).InspectAsync(quilt)).ComponentRoots
            .Should().ContainEquivalentOf(new PackComponentRoot("org.quiltmc.quilt-loader", "0.26.0"));
    }

    [Fact]
    public async Task AFileTheAuthorOptedOutOfIsAConflictNotASilentDrop()
    {
        var resolver = new FakeResolver();
        resolver.Add(238222, 111, File("sodium.jar", classId: 6));
        // 500000/444 is deliberately not added: the fake returns null for it, exactly as the API
        // does for a file whose author withheld the third-party download URL.
        var archive = Build(Manifest("1.20.1", [("fabric", "0.15.11")], (238222, 111), (500000, 444)));

        var pack = await new CurseForgePackArchive(resolver).InspectAsync(archive);

        pack.Downloads.Should().ContainSingle().Which.Target.Should().Be("mods/sodium.jar");
        pack.Conflicts.Should().Contain(conflict =>
            conflict.Contains("500000/444") && conflict.Contains("opted out"));
    }

    [Fact]
    public async Task AResolvedFileWithNoDigestIsRefused()
    {
        var resolver = new FakeResolver();
        resolver.Add(238222, 111, new CurseForgePackFile(
            "sodium.jar", new Uri("https://edge.forgecdn.net/sodium.jar"),
            new Dictionary<string, string>(), 1024, ClassId: 6));
        var archive = Build(Manifest("1.20.1", [("fabric", "0.15.11")], (238222, 111)));

        var pack = await new CurseForgePackArchive(resolver).InspectAsync(archive);

        pack.Downloads.Should().BeEmpty("a file with no published digest cannot be fetched on trust");
        pack.Conflicts.Should().Contain(conflict => conflict.Contains("no digest"));
    }

    [Fact]
    public async Task StagesTheOverridesTreeAsMrpackDoes()
    {
        var resolver = new FakeResolver();
        resolver.Add(238222, 111, File("sodium.jar", classId: 6));
        var config = Encoding.UTF8.GetBytes("mixin=on\n");
        var archive = Build(
            Manifest("1.20.1", [("fabric", "0.15.11")], (238222, 111)),
            ("overrides/config/sodium.properties", config),
            ("overrides/options.txt", Encoding.UTF8.GetBytes("fov:70")));

        var pack = await new CurseForgePackArchive(resolver).InspectAsync(archive);

        pack.Overrides.Select(item => item.Target).Should().BeEquivalentTo(
            "config/sodium.properties", "options.txt");
        var staged = pack.Overrides.Single(item => item.Target == "config/sodium.properties");
        staged.ExactSize.Should().Be(config.Length);
        staged.Hashes["sha512"].Should().HaveLength(128);
    }

    [Fact]
    public async Task AnArchiveWithoutAManifestIsRefused()
    {
        var archive = Build(entries: ("overrides/options.txt", Encoding.UTF8.GetBytes("x")));

        var inspect = () => new CurseForgePackArchive(new FakeResolver()).InspectAsync(archive);

        await inspect.Should().ThrowAsync<PackResolutionException>()
            .WithMessage("*not a CurseForge*");
    }

    [Fact]
    public async Task AManifestThatIsNotAModpackIsRefused()
    {
        var archive = Build("""
        { "manifestType": "something-else", "minecraft": { "version": "1.20.1" } }
        """);

        var inspect = () => new CurseForgePackArchive(new FakeResolver()).InspectAsync(archive);

        await inspect.Should().ThrowAsync<PackResolutionException>()
            .WithMessage("*not a Minecraft modpack*");
    }

    [Fact]
    public async Task NoMinecraftVersionIsAConflict()
    {
        var archive = Build("""
        { "manifestType": "minecraftModpack", "minecraft": { "modLoaders": [] }, "files": [] }
        """);

        var pack = await new CurseForgePackArchive(new FakeResolver()).InspectAsync(archive);

        pack.Conflicts.Should().Contain(conflict => conflict.Contains("Minecraft version"));
    }

    [Fact]
    public async Task ExportedCurseForgePackReimportsToTheSameGeneration()
    {
        // The export names each file by projectID/fileID; the resolver turns the same pair back into
        // the same governed download, so a CurseForge-sourced generation round-trips exactly.
        var resolver = new FakeResolver();
        resolver.Add(238222, 4593548, File("jei.jar", classId: 6));
        var original = new InspectedPack(
            "curseforge", "CF Pack", "3.0.0", "cf-pack",
            [
                new PackComponentRoot("net.minecraft", "1.20.1"),
                new PackComponentRoot("net.minecraftforge", "47.2.0"),
            ],
            [
                new PackDownload("mods/jei.jar",
                    [new Uri("https://edge.forgecdn.net/files/jei.jar")],
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["sha1"] = new('a', 40) },
                    2048, ProviderProjectId: "238222", ProviderVersionId: "4593548"),
            ],
            [], []);
        var pending = PackDesiredStatePlanner.PlanImport(original);

        var exported = PackDesiredStatePlanner.Export(
            pending.Recipe, pending.State.Provenance, "curseforge");
        var reimported = await new CurseForgePackArchive(resolver)
            .InspectAsync(new MemoryStream(exported));

        reimported.Conflicts.Should().BeEmpty();
        reimported.Format.Should().Be("curseforge");
        reimported.ComponentRoots.Should().BeEquivalentTo(pending.Recipe.ComponentRoots);
        reimported.Downloads.Select(download => download.Target).Should().Equal("mods/jei.jar");
        PackDesiredStatePlanner.PlanImport(reimported).Recipe.Generation
            .Should().Be(pending.Recipe.Generation);
    }

    // ── Fake resolver ───────────────────────────────────────────────────────────

    private static CurseForgePackFile File(string name, int classId) => new(
        name,
        new Uri("https://edge.forgecdn.net/files/" + name),
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sha1"] = new string('a', 40),
        },
        ExactSize: 2048,
        ClassId: classId);

    private sealed class FakeResolver : ICurseForgePackResolver
    {
        private readonly Dictionary<(int, int), CurseForgePackFile> _files = new();

        public void Add(int projectId, int fileId, CurseForgePackFile file) =>
            _files[(projectId, fileId)] = file;

        public Task<CurseForgePackFile?> ResolveAsync(int projectId, int fileId, CancellationToken ct) =>
            Task.FromResult(_files.GetValueOrDefault((projectId, fileId)));
    }

    // ── Hand-built CurseForge pack helpers ──────────────────────────────────────

    private static string Manifest(
        string minecraft,
        (string Name, string Version)[] loaders,
        params (int ProjectId, int FileId)[] files)
    {
        var loaderJson = string.Join(",", loaders.Select((loader, index) =>
            $$"""{ "id": "{{loader.Name}}-{{loader.Version}}", "primary": {{(index == 0 ? "true" : "false")}} }"""));
        var fileJson = string.Join(",", files.Select(file =>
            $$"""{ "projectID": {{file.ProjectId}}, "fileID": {{file.FileId}}, "required": true }"""));
        return $$"""
        {
          "manifestType": "minecraftModpack",
          "manifestVersion": 1,
          "name": "Test CF Pack",
          "version": "1.0.0",
          "minecraft": { "version": "{{minecraft}}", "modLoaders": [{{loaderJson}}] },
          "files": [{{fileJson}}],
          "overrides": "overrides"
        }
        """;
    }

    private static MemoryStream Build(string manifest, params (string Name, byte[] Body)[] entries)
    {
        var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(archive, "manifest.json", Encoding.UTF8.GetBytes(manifest));
            foreach (var (name, body) in entries)
                WriteEntry(archive, name, body);
        }
        buffer.Position = 0;
        return buffer;
    }

    private static MemoryStream Build(params (string Name, byte[] Body)[] entries)
    {
        var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, body) in entries)
                WriteEntry(archive, name, body);
        buffer.Position = 0;
        return buffer;
    }

    private static void WriteEntry(ZipArchive archive, string name, byte[] body)
    {
        using var stream = archive.CreateEntry(name).Open();
        stream.Write(body);
    }
}
