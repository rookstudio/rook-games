using System.Text;

namespace Re.Eco.Terraria.Tests;

/// <summary>Builds a byte-for-byte <c>.tmod</c> header in the layout tModLoader writes: magic,
/// a 7-bit length-prefixed UTF-8 build version, the hash/signature/length area, then the
/// length-prefixed internal name and mod version.</summary>
internal static class TmodFixture
{
    public static byte[] Create(
        string name,
        string version = "1.0.0",
        string tModLoaderVersion = "2026.6.3.4")
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write("TMOD"u8);
            writer.Write(tModLoaderVersion);
            writer.Write(new byte[20 + 256 + 4]);
            writer.Write(name);
            writer.Write(version);
        }

        return stream.ToArray();
    }

    public static string Write(
        string path,
        string name,
        string version = "1.0.0",
        string tModLoaderVersion = "2026.6.3.4")
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        File.WriteAllBytes(path, Create(name, version, tModLoaderVersion));
        return path;
    }
}
