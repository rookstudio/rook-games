using System.Text;

namespace Re.Eco.Terraria;

/// <summary>The identity tModLoader reads from inside a <c>.tmod</c> archive. The file name is not
/// authoritative: tModLoader selects a mod by its internal name and version, so a renamed archive
/// still loads and a file name that disagrees with the header must not be trusted.</summary>
public sealed record TerrariaTmodMetadata(
    string Name,
    string Version,
    string TModLoaderVersion);

/// <summary>Reads the bounded header of a <c>.tmod</c> archive. The layout is
/// <c>TMOD</c>, a 7-bit length-prefixed UTF-8 tModLoader build, a 20-byte SHA-1, a 256-byte
/// signature, a 4-byte payload length, then the 7-bit length-prefixed internal name and mod version
/// (the same <see cref="BinaryWriter"/> strings tModLoader writes in <c>TmodFile.Save</c>). Hash
/// verification and the compressed file table are tModLoader's job; this reader only needs the
/// identity and never reads the payload.</summary>
public static class TerrariaTmodFile
{
    private const int MaxVersionBytes = 256;
    private const int MaxNameBytes = 4096;
    private const int HashAndSignatureBytes = 20 + 256 + 4;

    /// <summary>Reads the internal name, mod version and build version. A truncated, foreign or
    /// malformed archive is unreadable, not a mod.</summary>
    public static bool TryRead(string path, out TerrariaTmodMetadata? metadata)
    {
        metadata = null;
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            Span<byte> magic = stackalloc byte[4];
            if (reader.Read(magic) != magic.Length || !magic.SequenceEqual("TMOD"u8))
                return false;

            var loaderVersion = ReadString(reader, MaxVersionBytes);
            if (loaderVersion is null)
                return false;
            stream.Seek(HashAndSignatureBytes, SeekOrigin.Current);
            var name = ReadString(reader, MaxNameBytes);
            var version = ReadString(reader, MaxVersionBytes);
            if (string.IsNullOrWhiteSpace(name)
                || version is null
                || !Version.TryParse(loaderVersion, out _)
                || !Version.TryParse(version, out _))
            {
                return false;
            }

            metadata = new TerrariaTmodMetadata(name, version, loaderVersion);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or FormatException
            or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Whether tModLoader would offer this archive on the installed loader. A missing
    /// installed build leaves the file selectable: unknown is not incompatible.</summary>
    public static bool IsSelectable(
        TerrariaTmodMetadata metadata,
        string? installedTModLoaderVersion)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return TerrariaTmodVersion.IsCompatible(
            metadata.TModLoaderVersion, installedTModLoaderVersion);
    }

    private static string? ReadString(BinaryReader reader, int maximumBytes)
    {
        var length = reader.Read7BitEncodedInt();
        if (length <= 0 || length > maximumBytes)
            return null;
        var bytes = reader.ReadBytes(length);
        return bytes.Length == length ? Encoding.UTF8.GetString(bytes) : null;
    }
}
