using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Re.Eco.Minecraft.Packs;

namespace Re.Eco.Minecraft.Tests.Packs;

/// <summary>What inspecting a real <c>.mrpack</c> proves before a single byte is fetched: the
/// manifest's declared files become governed downloads with their published mirrors, digests and
/// sizes; the archive's own <c>overrides/</c> become staged overrides addressed by digest; and a
/// traversal, symlink, oversized or duplicate entry is refused or recorded as a conflict rather than
/// silently trusted. The archives are built by hand from real bytes so a wrong field name or an
/// unsafe entry fails here, not against a live pack.</summary>
public sealed class MrpackArchiveTests
{
    private const string Sha512 =
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
        + "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task MapsDeclaredFilesIntoGovernedDownloadsAndFeedsThePlannerUntouched()
    {
        var mrpack = Build(
            Index(files:
            [
                File("mods/sodium.jar", "https://cdn.modrinth.com/data/sodium.jar", 4096),
            ]));

        var pack = await MrpackArchive.InspectAsync(mrpack);

        pack.Format.Should().Be("mrpack");
        pack.Name.Should().Be("Test Pack");
        pack.Version.Should().Be("1.2.3");
        pack.Conflicts.Should().BeEmpty();
        pack.ComponentRoots.Should().BeEquivalentTo(new[]
        {
            new PackComponentRoot("net.minecraft", "1.20.1"),
            new PackComponentRoot("net.fabricmc.fabric-loader", "0.15.11"),
        });
        var download = pack.Downloads.Should().ContainSingle().Subject;
        download.Target.Should().Be("mods/sodium.jar");
        download.ExactSize.Should().Be(4096);
        download.Mirrors.Single().Should().Be(new Uri("https://cdn.modrinth.com/data/sodium.jar"));
        download.Hashes["sha512"].Should().Be(Sha512);

        // The whole point: what inspection returns must plan without further trust.
        var pending = PackDesiredStatePlanner.PlanImport(pack);
        pending.Recipe.Downloads.Single().Target.Should().Be("mods/sodium.jar");
    }

    [Fact]
    public async Task CollectsClientAndCommonOverridesAddressedByTheirOwnDigest()
    {
        var body = Encoding.UTF8.GetBytes("key=value");
        var mrpack = Build(
            Index(),
            ("overrides/config/a.cfg", body),
            ("client-overrides/options.txt", Encoding.UTF8.GetBytes("fov:70")));

        var pack = await MrpackArchive.InspectAsync(mrpack);

        pack.Conflicts.Should().BeEmpty();
        pack.Overrides.Select(item => item.Target)
            .Should().BeEquivalentTo("config/a.cfg", "options.txt");
        var cfg = pack.Overrides.Single(item => item.Target == "config/a.cfg");
        cfg.ExactSize.Should().Be(body.Length);
        cfg.Hashes["sha512"].Should().HaveLength(128);
    }

    [Fact]
    public async Task ServerOnlyFilesAndServerOverridesAreSkippedOnAClient()
    {
        var mrpack = Build(
            Index(files:
            [
                File("mods/client.jar", "https://cdn.modrinth.com/data/client.jar", 10),
                File("mods/server.jar", "https://cdn.modrinth.com/data/server.jar", 10,
                    client: "unsupported"),
            ]),
            ("server-overrides/server.properties", Encoding.UTF8.GetBytes("x")));

        var pack = await MrpackArchive.InspectAsync(mrpack);

        pack.Conflicts.Should().BeEmpty();
        pack.Downloads.Should().ContainSingle().Which.Target.Should().Be("mods/client.jar");
        pack.Overrides.Should().BeEmpty();
    }

    [Fact]
    public async Task ATraversalPathInTheManifestIsRefusedAsAConflict()
    {
        var mrpack = Build(Index(files:
            [File("../escape.jar", "https://cdn.modrinth.com/data/e.jar", 10)]));

        var pack = await MrpackArchive.InspectAsync(mrpack);

        pack.Downloads.Should().BeEmpty();
        pack.Conflicts.Should().Contain(conflict => conflict.Contains("unsafe path"));
    }

    [Fact]
    public async Task AnAbsentIndexIsRefusedRatherThanTreatedAsAnEmptyPack()
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            Write(archive, "readme.txt", Encoding.UTF8.GetBytes("not a pack"));
        buffer.Position = 0;

        var act = async () => await MrpackArchive.InspectAsync(buffer);

        await act.Should().ThrowAsync<PackResolutionException>()
            .WithMessage("*modrinth.index.json*");
    }

    [Fact]
    public async Task AnUnknownFormatVersionIsRefused()
    {
        var mrpack = Build(Index(formatVersion: 2));

        var act = async () => await MrpackArchive.InspectAsync(mrpack);

        await act.Should().ThrowAsync<PackResolutionException>()
            .WithMessage("*formatVersion*");
    }

    [Fact]
    public async Task AFileWithoutAnHttpsDownloadIsRecordedAsAConflict()
    {
        var mrpack = Build(Index(files:
            [File("mods/x.jar", "http://insecure.example/x.jar", 10)]));

        var pack = await MrpackArchive.InspectAsync(mrpack);

        pack.Downloads.Should().BeEmpty();
        pack.Conflicts.Should().Contain(conflict => conflict.Contains("no usable HTTPS"));
    }

    [Fact]
    public async Task AnOverrideThatCollidesWithADownloadIsAConflict()
    {
        var mrpack = Build(
            Index(files:
                [File("mods/same.jar", "https://cdn.modrinth.com/data/same.jar", 10)]),
            ("overrides/mods/same.jar", Encoding.UTF8.GetBytes("dup")));

        var pack = await MrpackArchive.InspectAsync(mrpack);

        pack.Conflicts.Should().Contain(conflict => conflict.Contains("collides"));
    }

    [Fact]
    public async Task AnOverrideThatIsNotARegularFileIsRefusedRatherThanStaged()
    {
        var mrpack = Zip(
            RawEntry.Regular("modrinth.index.json", Encoding.UTF8.GetBytes(Index())),
            new RawEntry("overrides/link.cfg", Encoding.UTF8.GetBytes("target"), 6, 0xA1FF));

        var pack = await MrpackArchive.InspectAsync(mrpack);

        pack.Overrides.Should().BeEmpty("a symlink is not a file this platform can stage");
        pack.Conflicts.Should().Contain(conflict => conflict.Contains("not a regular file"));
    }

    [Fact]
    public async Task AnOverrideDeclaringMoreThanItsLimitIsRefusedWithoutReadingIt()
    {
        var mrpack = Zip(
            RawEntry.Regular("modrinth.index.json", Encoding.UTF8.GetBytes(Index())),
            RawEntry.Declaring("overrides/big.bin", 300L << 20));

        var pack = await MrpackArchive.InspectAsync(mrpack);

        pack.Overrides.Should().BeEmpty();
        pack.Conflicts.Should().Contain(conflict => conflict.Contains("exceeds its size limit"));
    }

    [Fact]
    public async Task AnIndexDeclaringMoreThanItsLimitIsRefused()
    {
        var mrpack = Zip(RawEntry.Declaring("modrinth.index.json", 9L << 20));

        var act = async () => await MrpackArchive.InspectAsync(mrpack);

        await act.Should().ThrowAsync<PackResolutionException>()
            .WithMessage("*larger than*");
    }

    [Fact]
    public async Task AnArchiveWithMoreEntriesThanTheBoundIsRefused()
    {
        var entries = Enumerable.Range(0, 8193)
            .Select(index => ($"overrides/f{index}.cfg", Array.Empty<byte>()))
            .ToArray();
        var mrpack = Build(Index(), entries);

        var act = async () => await MrpackArchive.InspectAsync(mrpack);

        await act.Should().ThrowAsync<PackResolutionException>()
            .WithMessage("*more than 8192 entries*");
    }

    [Fact]
    public async Task TwoOverridesForTheSameTargetAreACaseCollision()
    {
        var mrpack = Build(
            Index(),
            ("overrides/config/A.cfg", Encoding.UTF8.GetBytes("upper")),
            ("overrides/config/a.cfg", Encoding.UTF8.GetBytes("lower")));

        var pack = await MrpackArchive.InspectAsync(mrpack);

        pack.Overrides.Should().ContainSingle();
        pack.Conflicts.Should().Contain(conflict => conflict.Contains("duplicate override target"));
    }

    [Fact]
    public async Task AnOverridePathThatEscapesTheInstanceIsAConflict()
    {
        var mrpack = Build(Index(), ("overrides/../escape.cfg", Encoding.UTF8.GetBytes("escape")));

        var pack = await MrpackArchive.InspectAsync(mrpack);

        pack.Overrides.Should().BeEmpty();
        pack.Conflicts.Should().Contain(conflict => conflict.Contains("unsafe path"));
    }

    // ── Hand-built archive helpers ──────────────────────────────────────────────

    private static MemoryStream Build(string index, params (string Name, byte[] Body)[] entries)
    {
        var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(archive, "modrinth.index.json", Encoding.UTF8.GetBytes(index));
            foreach (var (name, body) in entries)
                Write(archive, name, body);
        }
        buffer.Position = 0;
        return buffer;
    }

    /// <summary>One entry of a hand-rolled archive: the declared size is written into the central
    /// directory independently of the bytes carried, which is the only way to prove a refusal that
    /// must happen before an entry is read without writing the bytes it declares.</summary>
    private sealed record RawEntry(string Name, byte[] Body, long DeclaredSize, int UnixMode)
    {
        public static RawEntry Regular(string name, byte[] body) =>
            new(name, body, body.Length, 0x81A4);

        public static RawEntry Declaring(string name, long declaredBytes) =>
            new(name, [], declaredBytes, 0x81A4);
    }

    /// <summary>Writes a stored (uncompressed) zip by hand, so a test can declare an entry larger
    /// than the platform's limits while carrying nothing.</summary>
    private static MemoryStream Zip(params RawEntry[] entries)
    {
        var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true))
        {
            var offsets = new List<long>(entries.Length);
            foreach (var entry in entries)
            {
                offsets.Add(buffer.Position);
                var name = Encoding.UTF8.GetBytes(entry.Name);
                writer.Write(0x04034b50u);
                writer.Write((ushort)20);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((ushort)0x0021);
                writer.Write(Crc32(entry.Body));
                writer.Write((uint)entry.DeclaredSize);
                writer.Write((uint)entry.DeclaredSize);
                writer.Write((ushort)name.Length);
                writer.Write((ushort)0);
                writer.Write(name);
                writer.Write(entry.Body);
            }

            var directory = buffer.Position;
            for (var index = 0; index < entries.Length; index++)
            {
                var entry = entries[index];
                var name = Encoding.UTF8.GetBytes(entry.Name);
                writer.Write(0x02014b50u);
                // Made by unix, version 3.0, so the high half of the external attributes carries the
                // file type the inspector reads.
                writer.Write((ushort)0x031E);
                writer.Write((ushort)20);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((ushort)0x0021);
                writer.Write(Crc32(entry.Body));
                writer.Write((uint)entry.DeclaredSize);
                writer.Write((uint)entry.DeclaredSize);
                writer.Write((ushort)name.Length);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((uint)(entry.UnixMode << 16));
                writer.Write((uint)offsets[index]);
                writer.Write(name);
            }

            var size = buffer.Position - directory;
            writer.Write(0x06054b50u);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)entries.Length);
            writer.Write((ushort)entries.Length);
            writer.Write((uint)size);
            writer.Write((uint)directory);
            writer.Write((ushort)0);
        }

        buffer.Position = 0;
        return buffer;
    }

    private static readonly uint[] Crc = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < 256; index++)
        {
            var value = index;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            table[index] = value;
        }
        return table;
    }

    private static uint Crc32(byte[] body)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in body)
            crc = Crc[(crc ^ value) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static void Write(ZipArchive archive, string name, byte[] body)
    {
        var entry = archive.CreateEntry(name);
        using var stream = entry.Open();
        stream.Write(body);
    }

    private static string Index(
        int formatVersion = 1,
        string[]? files = null) =>
        $$"""
        {
          "formatVersion": {{formatVersion}},
          "game": "minecraft",
          "versionId": "1.2.3",
          "name": "Test Pack",
          "files": [{{string.Join(",", files ?? [])}}],
          "dependencies": {
            "minecraft": "1.20.1",
            "fabric-loader": "0.15.11"
          }
        }
        """;

    private static string File(
        string path,
        string url,
        long size,
        string? client = null)
    {
        var env = client is null
            ? string.Empty
            : $$"""
              "env": { "client": "{{client}}", "server": "optional" },
              """;
        return $$"""
        {
          "path": "{{path}}",
          "hashes": { "sha512": "{{Sha512}}" },
          {{env}}
          "downloads": ["{{url}}"],
          "fileSize": {{size}}
        }
        """;
    }
}
