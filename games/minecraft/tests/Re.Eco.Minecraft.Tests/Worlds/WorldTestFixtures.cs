using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Re.Eco.Minecraft.Tests;

/// <summary>A throwaway directory under the system temp root, removed after the test even when it
/// fails. Tests that touch real files use this rather than a repo-relative path so a run never
/// leaves artifacts behind.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "rook-mc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) =>
        System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Writes the small NBT shape a <c>level.dat</c> uses, so world tests do not depend on a
/// checked-in binary fixture and can vary one field at a time.</summary>
internal static class LevelDatFixture
{
    public static byte[] Gzip(
        string levelName = "Test World",
        long seed = 12345,
        int gameType = 0,
        int difficulty = 2,
        bool hardcore = false,
        string version = "1.20.1",
        long lastPlayed = 1_704_067_200_000)
    {
        var raw = Nbt(levelName, seed, gameType, difficulty, hardcore, version, lastPlayed);
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
            gzip.Write(raw);
        return output.ToArray();
    }

    public static byte[] Nbt(
        string levelName = "Test World",
        long seed = 12345,
        int gameType = 0,
        int difficulty = 2,
        bool hardcore = false,
        string version = "1.20.1",
        long lastPlayed = 1_704_067_200_000)
    {
        using var stream = new MemoryStream();
        stream.WriteByte(10); // TAG_Compound root
        WriteString(stream, string.Empty);
        stream.WriteByte(10); // TAG_Compound Data
        WriteString(stream, "Data");
        WriteStringTag(stream, "LevelName", levelName);
        WriteLongTag(stream, "RandomSeed", seed);
        WriteIntTag(stream, "GameType", gameType);
        WriteByteTag(stream, "Difficulty", (byte)difficulty);
        WriteByteTag(stream, "hardcore", hardcore ? (byte)1 : (byte)0);
        WriteLongTag(stream, "LastPlayed", lastPlayed);
        stream.WriteByte(10); // TAG_Compound Version
        WriteString(stream, "Version");
        WriteStringTag(stream, "Name", version);
        stream.WriteByte(0); // end Version
        stream.WriteByte(0); // end Data
        stream.WriteByte(0); // end root
        return stream.ToArray();
    }

    public static string WriteWorld(string saves, string name = "world")
    {
        var root = System.IO.Path.Combine(saves, name);
        Directory.CreateDirectory(root);
        File.WriteAllBytes(System.IO.Path.Combine(root, "level.dat"), Gzip(levelName: name));
        Directory.CreateDirectory(System.IO.Path.Combine(root, "region"));
        File.WriteAllBytes(
            System.IO.Path.Combine(root, "region", "r.0.0.mca"),
            new byte[128]);
        return root;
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

    private static void WriteIntTag(MemoryStream stream, string name, int value)
    {
        stream.WriteByte(3);
        WriteString(stream, name);
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteByteTag(MemoryStream stream, string name, byte value)
    {
        stream.WriteByte(1);
        WriteString(stream, name);
        stream.WriteByte(value);
    }

    private static void WriteString(MemoryStream stream, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        Span<byte> length = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)bytes.Length);
        stream.Write(length);
        stream.Write(bytes);
    }
}
