using Org.BouncyCastle.Crypto.Digests;

namespace Re.Eco.SS14;

/// <summary>Blake2b-256 and SHA-256 helpers shared by content manifests, zip ingestion and
/// maintenance. Blake2b is the hash the Robust content protocol uses; SHA-256 is what engine and
/// module build manifests publish.</summary>
public static class SS14Hashes
{
    /// <summary>Blake2b-256 of a byte span.</summary>
    public static byte[] Blake2b(ReadOnlySpan<byte> data)
    {
        var digest = new Blake2bDigest(256);
        digest.BlockUpdate(data);
        var result = new byte[32];
        digest.DoFinal(result);
        return result;
    }

    /// <summary>Blake2b-256 of a stream, read in bounded chunks.</summary>
    public static async Task<byte[]> Blake2bAsync(Stream stream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var digest = new Blake2bDigest(256);
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
                break;
            digest.BlockUpdate(buffer.AsSpan(0, read));
        }
        var result = new byte[32];
        digest.DoFinal(result);
        return result;
    }

    /// <summary>AI-friendly canonical hex: uppercase, no separators, the form the manifest uses.</summary>
    public static string Hex(ReadOnlySpan<byte> value) => Convert.ToHexString(value);

    /// <summary>Compares bytes to a hexadecimal string, ignoring case and surrounding space.</summary>
    public static bool HexEquals(ReadOnlySpan<byte> bytes, string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return false;
        var clean = hex.Trim();
        if (clean.Length != bytes.Length * 2)
            return false;
        try
        {
            return bytes.SequenceEqual(Convert.FromHexString(clean));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>SHA-256 of a file.</summary>
    public static async Task<string> Sha256FileAsync(string path, CancellationToken ct = default)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var sha = System.Security.Cryptography.SHA256.Create();
        var hash = await sha.ComputeHashAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }
}
