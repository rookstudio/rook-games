using System.Text;

namespace Re.Eco.Drg;

/// <summary>Writes the small postcard blob Mint's runtime hook reads. The schema is kept
/// byte-compatible with Mint's <c>Meta</c> type so the bundled hook and a leftover Mint installation
/// both understand the pak.</summary>
internal static class DrgMeta
{
    /// <summary>Builds the metadata blob for the enabled profile entries.</summary>
    public static byte[] Build(string toolVersion, IReadOnlyList<DrgProfileMod> mods)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolVersion);
        ArgumentNullException.ThrowIfNull(mods);
        using var stream = new MemoryStream();
        WriteString(stream, toolVersion);
        WriteVarInt(stream, (uint)mods.Count);
        foreach (var mod in mods)
        {
            WriteString(stream, mod.Name);
            WriteString(stream, "local");
            WriteString(stream, string.IsNullOrWhiteSpace(mod.Url) ? mod.Source : mod.Url);
            WriteString(stream, "Rook");
            WriteVarInt(stream, 2); // ApprovalStatus::Sandbox
            stream.WriteByte(0); // required = false
        }
        // MetaConfig is an empty struct: no bytes follow the mod vector.
        return stream.ToArray();
    }

    private static void WriteString(Stream stream, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        WriteVarInt(stream, (uint)bytes.Length);
        stream.Write(bytes);
    }

    private static void WriteVarInt(Stream stream, uint value)
    {
        while (value >= 0x80)
        {
            stream.WriteByte((byte)(value | 0x80));
            value >>= 7;
        }
        stream.WriteByte((byte)value);
    }
}
