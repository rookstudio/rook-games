using System.Net.Http;
using FluentAssertions;
using UAssetAPI;

namespace Re.Eco.Drg.Tests;

public sealed class DrgGcTests
{
    [Fact]
    public async Task DryRunReportsOrphansWithoutDeleting()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), new HttpClient(), () => false);
        profiles.EnsureDefaultActive();
        var added = await mods.AddAsync(
            [new DrgModSource(CreatePak(temp.Path, "Kept.pak"))], false, CancellationToken.None);
        var kept = layout.LibraryFile(added.Added[0].Sha256);
        var orphan = WriteOrphan(layout, 'a', [1, 2, 3]);
        SeedCache(layout, new string('a', 64), added.Added[0].Sha256, FileSize(kept));

        var report = mods.Gc(dryRun: true);

        report.DryRun.Should().BeTrue();
        report.Files.Should().Be(2);
        report.Referenced.Should().Be(1);
        report.Orphaned.Should().Be(1);
        report.OrphanedBytes.Should().Be(3);
        report.Removed.Should().ContainSingle(file => file.Sha256 == new string('a', 64));
        File.Exists(orphan).Should().BeTrue();
        File.Exists(kept).Should().BeTrue();
        DrgModIoCache.Load(Path.Combine(layout.CacheRoot, "modio-files.json"))
            .Find(1, 1).Should().NotBeNull();
    }

    [Fact]
    public async Task GcDeletesOrphansAndKeepsReferencedFilesAndCache()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), new HttpClient(), () => false);
        profiles.EnsureDefaultActive();
        var added = await mods.AddAsync(
            [new DrgModSource(CreatePak(temp.Path, "Kept.pak"))], false, CancellationToken.None);
        var keptSha = added.Added[0].Sha256;
        var kept = layout.LibraryFile(keptSha);
        var orphanSha = new string('a', 64);
        var orphan = WriteOrphan(layout, 'a', [1, 2, 3]);
        SeedCache(layout, orphanSha, keptSha, FileSize(kept));

        var report = mods.Gc(dryRun: false);

        report.Orphaned.Should().Be(1);
        report.Removed.Should().ContainSingle(file => file.Sha256 == orphanSha);
        File.Exists(orphan).Should().BeFalse();
        File.Exists(kept).Should().BeTrue();
        var cache = DrgModIoCache.Load(Path.Combine(layout.CacheRoot, "modio-files.json"));
        cache.Find(1, 1).Should().BeNull();
        cache.Find(2, 2).Should().NotBeNull();
    }

    [Fact]
    public void UnreadableProfileAbortsBeforeDeleting()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), new HttpClient(), () => false);
        profiles.EnsureDefaultActive();
        var orphan = WriteOrphan(layout, 'b', [1, 2, 3]);
        Directory.CreateDirectory(layout.ProfileRoot("broken"));
        File.WriteAllText(layout.ProfileFile("broken"), "{not json");

        Action gc = () => mods.Gc(dryRun: false);

        gc.Should().Throw<InvalidOperationException>().WithMessage("*refusing*");
        File.Exists(orphan).Should().BeTrue();
    }

    private static string WriteOrphan(DrgLayout layout, char digit, byte[] bytes)
    {
        Directory.CreateDirectory(layout.LibraryRoot);
        var path = layout.LibraryFile(new string(digit, 64));
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static long FileSize(string path) => new FileInfo(path).Length;

    private static void SeedCache(DrgLayout layout, string orphanSha, string keptSha, long keptSize)
    {
        var cache = DrgModIoCache.Load(Path.Combine(layout.CacheRoot, "modio-files.json"));
        cache.Record(ModIoFile(1), orphanSha, 3);
        cache.Record(ModIoFile(2), keptSha, keptSize);
    }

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
