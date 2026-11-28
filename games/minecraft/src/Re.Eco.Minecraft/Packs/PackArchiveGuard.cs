using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Re.Eco.Minecraft.Packs;

/// <summary>The guards every pack-archive inspector shares, in one place so a traversal, symlink,
/// zip-bomb or oversized entry is refused by the same reasoning whatever format declared it. An
/// inspector reads an archive into a pure <see cref="InspectedPack"/> and touches neither the network
/// nor the target instance; these helpers are what keep that read bounded and confined.</summary>
internal static class PackArchiveGuard
{
    /// <summary>The most entries any pack archive may carry before it is refused as hostile.</summary>
    internal const int MaxEntries = 8192;

    /// <summary>The largest a single staged file may be.</summary>
    internal const long MaxEntryBytes = 256L << 20;

    /// <summary>The largest the decompressed staged bytes of a whole archive may be.</summary>
    internal const long MaxTotalBytes = 1L << 30;

    /// <summary>Returns a confined relative target, or null after recording a conflict. A rooted
    /// path, a backslash, or a <c>.</c>/<c>..</c> segment is a traversal attempt and never a
    /// target.</summary>
    internal static string? Confine(string? path, List<string> conflicts)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Contains('\\')
            || path.Split('/').Any(segment =>
                segment.Length == 0 || segment is "." or ".."))
        {
            conflicts.Add($"unsafe path '{path}'");
            return null;
        }
        return path;
    }

    /// <summary>Whether a zip entry is anything other than a regular file — a symlink, a device, a
    /// DOS reparse point — and so cannot be staged as a file.</summary>
    internal static bool IsUnsupportedEntry(ZipArchiveEntry entry)
    {
        // The Unix file-type bits in the high half of the external attributes: anything that is not
        // a regular file or a directory (a symlink is 0xA000) cannot be staged as a file. A DOS
        // reparse point is refused for the same reason.
        var unixKind = (entry.ExternalAttributes >> 16) & 0xF000;
        var dos = (FileAttributes)(entry.ExternalAttributes & 0xFFFF);
        return unixKind is not (0 or 0x4000 or 0x8000)
            || dos.HasFlag(FileAttributes.ReparsePoint);
    }

    /// <summary>The SHA-512 of one entry's bounded bytes, as the digest map a staged override is
    /// promised by. Reading the entry proves it is within its size limit before it is ever staged.</summary>
    internal static IReadOnlyDictionary<string, string> Sha512Of(ZipArchiveEntry entry)
    {
        using var reader = entry.Open();
        using var bounded = new MemoryStream();
        CopyBounded(reader, bounded, MaxEntryBytes);
        var digest = SHA512.HashData(bounded.ToArray());
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sha512"] = Convert.ToHexStringLower(digest),
        };
    }

    /// <summary>Copies <paramref name="input"/> to <paramref name="output"/>, refusing the moment the
    /// decompressed bytes pass <paramref name="limit"/> so a zip bomb is stopped mid-stream rather
    /// than after it has been materialized.</summary>
    internal static void CopyBounded(Stream input, Stream output, long limit)
    {
        var buffer = new byte[81920];
        long written = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            written += read;
            if (written > limit)
                throw new PackResolutionException(
                    "An archive entry decompressed past its declared size limit.");
            output.Write(buffer, 0, read);
        }
    }

    /// <summary>A stable, addressable slug derived from a pack's display name, for a format that
    /// publishes no project id of its own.</summary>
    internal static string Slug(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "pack";
        var builder = new StringBuilder(name.Length);
        foreach (var ch in name.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
                builder.Append(ch);
            else if (ch is ' ' or '-' or '_' && builder.Length > 0 && builder[^1] != '-')
                builder.Append('-');
        }
        var slug = builder.ToString().Trim('-');
        return slug.Length == 0 ? "pack" : slug;
    }
}
