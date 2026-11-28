using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Eco.Minecraft.Packs;

namespace Re.Eco.Minecraft.Tests.Packs;

public sealed class PackDesiredStatePlannerTests
{
    [Fact]
    public void ImportBuildsDeterministicPendingGeneration()
    {
        var pack = Pack(downloads:
        [
            Download("mods/b.jar", "b"),
            Download("mods/a.jar", "a"),
        ]);

        var first = PackDesiredStatePlanner.PlanImport(pack);
        var second = PackDesiredStatePlanner.PlanImport(pack);

        first.State.Revision.Should().Be(1);
        first.State.ActiveGeneration.Should().BeNull();
        first.Recipe.Downloads.Select(item => item.Target)
            .Should().Equal("mods/a.jar", "mods/b.jar");
        second.Recipe.Generation.Should().Be(first.Recipe.Generation);
        first.State.Provenance.Digest.Should().Be("sha256:" + first.Recipe.Generation);
    }

    [Theory]
    [InlineData("../escape.jar")]
    [InlineData("/absolute.jar")]
    [InlineData("mods\\escape.jar")]
    [InlineData("mods//empty.jar")]
    public void ImportRefusesUnconfinedTargets(string target)
    {
        var act = () => PackDesiredStatePlanner.PlanImport(
            Pack(downloads: [Download(target, "file")]));

        act.Should().Throw<PackResolutionException>().WithMessage("*not confined*");
    }

    [Fact]
    public void ImportRefusesCaseCollidingDownloadAndOverride()
    {
        var pack = Pack(
            downloads: [Download("mods/Same.jar", "download")],
            overrides: [Override("overrides/same.jar", "mods/same.jar")]);

        var act = () => PackDesiredStatePlanner.PlanImport(pack);

        act.Should().Throw<PackResolutionException>().WithMessage("*collision*");
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(12, false)]
    public void ImportRefusesMissingPublisherBounds(long size, bool includeHash)
    {
        var hashes = includeHash ? Hash("a") : new Dictionary<string, string>();
        var download = Download("mods/a.jar", "a") with { ExactSize = size, Hashes = hashes };

        var act = () => PackDesiredStatePlanner.PlanImport(Pack(downloads: [download]));

        act.Should().Throw<PackResolutionException>();
    }

    [Fact]
    public void UserOwnedOverrideRequiresSeparateConsent()
    {
        var pack = Pack(overrides: [Override("overrides/config/a.json", "config/a.json")]);

        var act = () => PackDesiredStatePlanner.PlanImport(pack);

        act.Should().Throw<PackResolutionException>().WithMessage("*user-owned*consent*");
        var allowed = PackDesiredStatePlanner.PlanImport(
            pack, options: new PackImportOptions(AllowUserOwnedOverrides: true));
        allowed.Recipe.Overrides.Single().Custody.Should().Be(PackOverrideCustody.UserOwned);
    }

    [Fact]
    public void ExistingOverrideRequiresReplaceConsent()
    {
        var pack = Pack(overrides:
            [Override("overrides/options.txt", "options.txt") with { ExistingTarget = true }]);

        var act = () => PackDesiredStatePlanner.PlanImport(pack);

        act.Should().Throw<PackResolutionException>().WithMessage("*replacement consent*");
        var allowed = PackDesiredStatePlanner.PlanImport(
            pack, options: new PackImportOptions(ReplaceExisting: true));
        allowed.Recipe.Overrides.Single().ReplaceExisting.Should().BeTrue();
    }

    [Fact]
    public async Task ExportIsDeterministicAndContainsNoPrivateProductState()
    {
        var pending = PackDesiredStatePlanner.PlanImport(Pack(
            downloads: [Download("mods/a.jar", "a")]));

        var first = PackDesiredStatePlanner.Export(pending.Recipe, pending.State.Provenance, "mrpack");
        var second = PackDesiredStatePlanner.Export(pending.Recipe, pending.State.Provenance, "mrpack");
        var index = await EntryAsync(first, "modrinth.index.json");

        first.Should().Equal(second, "the same desired state exports the same bytes, always");
        index.ToLowerInvariant().Should().NotContain("account");
        index.ToLowerInvariant().Should().NotContain("secret");
        index.ToLowerInvariant().Should().NotContain("credential");
        index.Should().NotContain("/home/");
        index.Should().NotContain("ActiveGeneration");
    }

    [Fact]
    public async Task ExportedPackIsAnMrpackItsOwnInspectorPlansBackToTheSameGeneration()
    {
        var pending = PackDesiredStatePlanner.PlanImport(Pack(
            downloads: [Download("mods/b.jar", "b"), Download("mods/a.jar", "a")]));

        var exported = PackDesiredStatePlanner.Export(pending.Recipe, pending.State.Provenance, "mrpack");
        var pack = await MrpackArchive.InspectAsync(new MemoryStream(exported));

        // An export that its own inspector cannot read is not the format it claims to be; this is
        // the whole reason a `.mrpack` export writes an archive and an index rather than a summary.
        pack.Conflicts.Should().BeEmpty();
        pack.Format.Should().Be("mrpack");
        pack.Name.Should().Be("Test Pack");
        pack.Version.Should().Be("1.0.0");
        pack.ComponentRoots.Should().BeEquivalentTo(pending.Recipe.ComponentRoots);
        pack.Downloads.Select(item => item.Target).Should().Equal("mods/a.jar", "mods/b.jar");
        pack.Downloads.Select(item => item.ExactSize).Should().Equal(12L, 12L);
        pack.Downloads[0].Mirrors.Should().Equal(
            new Uri("https://cdn.modrinth.com/data/a.jar"));
        pack.Downloads[0].Hashes["sha512"].Should().Be(new string('a', 128));

        // The round trip is the claim: what was exported describes the same desired state, so
        // importing it again resolves the very generation the export came from.
        var replanned = PackDesiredStatePlanner.PlanImport(pack);
        replanned.Recipe.Generation.Should().Be(pending.Recipe.Generation);
    }

    [Fact]
    public void ExportWithNoOverrideResolverRefusesAGenerationCarryingOverrides()
    {
        var pending = PackDesiredStatePlanner.PlanImport(
            Pack(overrides: [Override("overrides/icon.png", "icon.png")]),
            options: new PackImportOptions(AllowUserOwnedOverrides: true));

        var act = () => PackDesiredStatePlanner.Export(pending.Recipe, pending.State.Provenance, "mrpack");

        act.Should().Throw<PackResolutionException>()
            .WithMessage("*override*silently drop*");
    }

    [Fact]
    public async Task ExportWritesOverrideBytesAndItsOwnInspectorReadsThemBackToTheSameGeneration()
    {
        var bytes = Encoding.UTF8.GetBytes("an override the store still holds");
        var sha512 = Convert.ToHexStringLower(SHA512.HashData(bytes));
        var iconOverride = new PackOverride(
            "overrides/config/icon.txt",
            "config/icon.txt",
            new Dictionary<string, string> { ["sha512"] = sha512 },
            bytes.Length);
        var pending = PackDesiredStatePlanner.PlanImport(
            Pack(
                downloads: [Download("mods/a.jar", "a")],
                overrides: [iconOverride]),
            options: new PackImportOptions(AllowUserOwnedOverrides: true));

        // The resolver stands in for the content store: the same digest the recipe fixed opens the
        // same bytes, so the export is a pure function of the generation.
        var exported = PackDesiredStatePlanner.Export(
            pending.Recipe, pending.State.Provenance, "mrpack",
            _ => new MemoryStream(bytes, writable: false));
        var pack = await MrpackArchive.InspectAsync(new MemoryStream(exported));

        pack.Conflicts.Should().BeEmpty();
        var written = await EntryBytesAsync(exported, "overrides/config/icon.txt");
        written.Should().Equal(bytes);
        pack.Overrides.Select(item => item.Target).Should().Equal("config/icon.txt");

        // The round trip is the whole claim: re-importing the exported pack resolves the very
        // generation it came from, overrides included.
        var replanned = PackDesiredStatePlanner.PlanImport(
            pack, options: new PackImportOptions(AllowUserOwnedOverrides: true));
        replanned.Recipe.Generation.Should().Be(pending.Recipe.Generation);
    }

    [Fact]
    public async Task ExportWithOverridesIsDeterministic()
    {
        var bytes = Encoding.UTF8.GetBytes("deterministic override");
        var sha512 = Convert.ToHexStringLower(SHA512.HashData(bytes));
        var pending = PackDesiredStatePlanner.PlanImport(
            Pack(overrides:
            [
                new PackOverride("overrides/a.txt", "a.txt",
                    new Dictionary<string, string> { ["sha512"] = sha512 }, bytes.Length),
            ]),
            options: new PackImportOptions(AllowUserOwnedOverrides: true));

        var first = PackDesiredStatePlanner.Export(
            pending.Recipe, pending.State.Provenance, "mrpack", _ => new MemoryStream(bytes, writable: false));
        var second = PackDesiredStatePlanner.Export(
            pending.Recipe, pending.State.Provenance, "mrpack", _ => new MemoryStream(bytes, writable: false));

        first.Should().Equal(second, "override bytes are a pure function of the fixed digest");
    }

    [Fact]
    public async Task PrismExportBundlesEveryFileAndItsInspectorReadsItBack()
    {
        var jarBytes = Encoding.UTF8.GetBytes("the sodium jar bytes");
        var configBytes = Encoding.UTF8.GetBytes("the sodium config bytes");
        var jarSha = Convert.ToHexStringLower(SHA512.HashData(jarBytes));
        var configSha = Convert.ToHexStringLower(SHA512.HashData(configBytes));
        var pack = new InspectedPack(
            "mrpack", "Bundled Pack", "2.0.0", "bundled-pack",
            [new("net.minecraft", "1.20.1"), new("net.fabricmc.fabric-loader", "0.15.0")],
            [new PackDownload("mods/sodium.jar",
                [new Uri("https://cdn.modrinth.com/data/sodium.jar")],
                new Dictionary<string, string> { ["sha512"] = jarSha }, jarBytes.Length)],
            [new PackOverride("overrides/config/sodium.toml", "config/sodium.toml",
                new Dictionary<string, string> { ["sha512"] = configSha }, configBytes.Length)],
            []);
        var pending = PackDesiredStatePlanner.PlanImport(
            pack, options: new PackImportOptions(AllowUserOwnedOverrides: true));

        Stream Open(string promise) => new MemoryStream(
            promise == "sha512:" + jarSha ? jarBytes : configBytes, writable: false);

        var first = PackDesiredStatePlanner.Export(
            pending.Recipe, pending.State.Provenance, "prism", Open);
        var second = PackDesiredStatePlanner.Export(
            pending.Recipe, pending.State.Provenance, "prism", Open);
        first.Should().Equal(second, "a Prism export is a pure function of the generation");

        var inspected = await PrismInstanceArchive.InspectAsync(new MemoryStream(first));
        inspected.Format.Should().Be("prism");
        inspected.Conflicts.Should().BeEmpty();
        inspected.Name.Should().Be("Bundled Pack");
        inspected.ComponentRoots.Should().BeEquivalentTo(pending.Recipe.ComponentRoots);
        // Prism carries no download manifest, so its inspector reads both the download and the
        // override back as staged files under their instance-relative targets — an equivalent
        // generation, not the identical one.
        inspected.Downloads.Should().BeEmpty();
        inspected.Overrides.Select(item => item.Target)
            .Should().BeEquivalentTo("mods/sodium.jar", "config/sodium.toml");
        inspected.Overrides.Single(item => item.Target == "mods/sodium.jar")
            .Hashes["sha512"].Should().Be(jarSha, "the bytes written are the ones the generation fixed");
    }

    [Fact]
    public async Task CurseForgeExportNamesFilesByProviderIdsFromAManifest()
    {
        var pack = new InspectedPack(
            "curseforge", "CF Pack", "3.0.0", "cf-pack",
            [new("net.minecraft", "1.20.1"), new("net.minecraftforge", "47.2.0")],
            [new PackDownload("mods/jei.jar",
                [new Uri("https://edge.forgecdn.net/files/jei.jar")],
                new Dictionary<string, string> { ["sha1"] = new('a', 40) }, 100,
                ProviderProjectId: "238222", ProviderVersionId: "4593548")],
            [], []);
        var pending = PackDesiredStatePlanner.PlanImport(pack);

        var exported = PackDesiredStatePlanner.Export(
            pending.Recipe, pending.State.Provenance, "curseforge");

        using var document = JsonDocument.Parse(await EntryAsync(exported, "manifest.json"));
        var root = document.RootElement;
        root.GetProperty("manifestType").GetString().Should().Be("minecraftModpack");
        root.GetProperty("minecraft").GetProperty("version").GetString().Should().Be("1.20.1");
        var loader = root.GetProperty("minecraft").GetProperty("modLoaders")[0];
        loader.GetProperty("id").GetString().Should().Be("forge-47.2.0");
        loader.GetProperty("primary").GetBoolean().Should().BeTrue();
        var file = root.GetProperty("files")[0];
        file.GetProperty("projectID").GetInt32().Should().Be(238222);
        file.GetProperty("fileID").GetInt32().Should().Be(4593548);
        file.GetProperty("required").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public void CurseForgeExportRefusesAFileWithoutCurseForgeIds()
    {
        // A Modrinth-sourced download carries no CurseForge project/file id, so a CF manifest cannot
        // name it; the export refuses and lists the offending file rather than fabricate ids.
        var pack = new InspectedPack(
            "mrpack", "Mixed Pack", "1.0.0", "mixed-pack",
            [new("net.minecraft", "1.20.1"), new("net.minecraftforge", "47.2.0")],
            [new PackDownload("mods/modrinth-only.jar",
                [new Uri("https://cdn.modrinth.com/data/x.jar")],
                new Dictionary<string, string> { ["sha512"] = new('a', 128) }, 50)],
            [], []);
        var pending = PackDesiredStatePlanner.PlanImport(pack);

        var act = () => PackDesiredStatePlanner.Export(
            pending.Recipe, pending.State.Provenance, "curseforge");

        act.Should().Throw<PackResolutionException>()
            .WithMessage("*not sourced from CurseForge*mods/modrinth-only.jar*");
    }

    [Fact]
    public void ExportRefusesAnUnknownFormat()
    {
        var pending = PackDesiredStatePlanner.PlanImport(Pack(downloads: [Download("mods/a.jar", "a")]));

        var act = () => PackDesiredStatePlanner.Export(
            pending.Recipe, pending.State.Provenance, "technic");

        act.Should().Throw<PackResolutionException>().WithMessage("*not supported*");
    }

    private static async Task<byte[]> EntryBytesAsync(byte[] mrpack, string name)
    {
        using var archive = new System.IO.Compression.ZipArchive(
            new MemoryStream(mrpack), System.IO.Compression.ZipArchiveMode.Read);
        var entry = archive.GetEntry(name)
            ?? throw new InvalidOperationException($"the exported pack has no '{name}'");
        using var buffer = new MemoryStream();
        await using (var stream = entry.Open())
            await stream.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    private static async Task<string> EntryAsync(byte[] mrpack, string name)
    {
        using var archive = new System.IO.Compression.ZipArchive(
            new MemoryStream(mrpack), System.IO.Compression.ZipArchiveMode.Read);
        var entry = archive.GetEntry(name)
            ?? throw new InvalidOperationException($"the exported pack has no '{name}'");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    private static InspectedPack Pack(
        IReadOnlyList<PackDownload>? downloads = null,
        IReadOnlyList<PackOverride>? overrides = null) => new(
            "mrpack", "Test Pack", "1.0.0", "test-pack",
            [new("net.minecraft", "1.20.1"), new("net.fabricmc.fabric-loader", "0.15.0")],
            downloads ?? [], overrides ?? [], []);

    private static PackDownload Download(string target, string seed) => new(
        target,
        [new Uri($"https://cdn.modrinth.com/data/{seed}.jar")],
        Hash(seed),
        12,
        "project-" + seed,
        "version-" + seed);

    private static PackOverride Override(string entry, string target) => new(
        entry, target, Hash("f"), 7);

    private static IReadOnlyDictionary<string, string> Hash(string seed) =>
        new Dictionary<string, string> { ["sha512"] = new(seed[0], 128) };
}
