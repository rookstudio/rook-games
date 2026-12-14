using System.Security.Cryptography;
using System.Text;
using Re.GameKit;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace Re.Eco.SS14;

/// <summary>Verification of upstream Robust build signatures (Ed25519) and published archive
/// digests. The official public key is the same one the upstream launcher ships; a fork points
/// <c>RL_SS14_PUBLIC_KEY</c> at its own PEM.</summary>
public static class SS14Signatures
{
    /// <summary>The official RobustToolbox build public key, PEM encoded.</summary>
    public const string OfficialPublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MCowBQYDK2VwAyEApQ9mAhMLbmhQqRH7itgNo75S5rCSMsMXvVRmMv1d9NQ=
        -----END PUBLIC KEY-----
        """;

    /// <summary>Reads a public key from a path, or treats the value as PEM text.</summary>
    public static string ReadPublicKey(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
            return OfficialPublicKeyPem;
        if (File.Exists(configured))
        {
            var text = File.ReadAllText(configured);
            return string.IsNullOrWhiteSpace(text) ? OfficialPublicKeyPem : text;
        }
        return configured.Contains("BEGIN PUBLIC KEY", StringComparison.Ordinal)
            ? configured
            : throw new SS14Exception(
                "ss14.public-key-invalid",
                $"The configured public key '{configured}' is neither a file nor PEM text.");
    }

    /// <summary>Verifies one file against an Ed25519 signature in hexadecimal.</summary>
    public static async Task<bool> VerifyFileAsync(
        string path,
        string signatureHex,
        string publicKeyPem,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (string.IsNullOrWhiteSpace(signatureHex))
            return false;
        byte[] signature;
        try
        {
            signature = Convert.FromHexString(signatureHex.Trim());
        }
        catch (FormatException)
        {
            return false;
        }
        if (signature.Length != 64)
            return false;

        var key = ParsePublicKey(publicKeyPem);
        var signer = new Ed25519Signer();
        signer.Init(false, key);
        var buffer = new byte[64 * 1024];
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
                break;
            signer.BlockUpdate(buffer, 0, read);
        }
        return signer.VerifySignature(signature);
    }

    /// <summary>Verifies bytes against an Ed25519 signature in hexadecimal.</summary>
    public static bool VerifyBytes(
        ReadOnlySpan<byte> data,
        string signatureHex,
        string publicKeyPem)
    {
        if (string.IsNullOrWhiteSpace(signatureHex))
            return false;
        byte[] signature;
        try
        {
            signature = Convert.FromHexString(signatureHex.Trim());
        }
        catch (FormatException)
        {
            return false;
        }
        var signer = new Ed25519Signer();
        signer.Init(false, ParsePublicKey(publicKeyPem));
        signer.BlockUpdate(data.ToArray(), 0, data.Length);
        return signer.VerifySignature(signature);
    }

    /// <summary>Verifies a SHA-256 archive digest declared by a manifest.</summary>
    public static async Task<bool> Sha256MatchesAsync(
        string path,
        string? expectedHex,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(expectedHex))
            return true;
        var actual = await ContentHashes.ComputeAsync(
            path, ContentHashAlgorithms.Sha256, ct).ConfigureAwait(false);
        return string.Equals(actual, expectedHex.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static Ed25519PublicKeyParameters ParsePublicKey(string pem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pem);
        var body = new StringBuilder();
        foreach (var line in pem.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith("-----", StringComparison.Ordinal))
                continue;
            body.Append(trimmed);
        }
        byte[] der;
        try
        {
            der = Convert.FromBase64String(body.ToString());
        }
        catch (FormatException exception)
        {
            throw new SS14Exception(
                "ss14.public-key-invalid",
                "The SS14 build public key is not valid base64.",
                exception);
        }
        // Ed25519 SubjectPublicKeyInfo is a fixed 12-byte prefix and the 32-byte raw key.
        if (der.Length < 32)
        {
            throw new SS14Exception(
                "ss14.public-key-invalid",
                "The SS14 build public key is too short.");
        }
        return new Ed25519PublicKeyParameters(der.AsSpan(der.Length - 32));
    }
}
