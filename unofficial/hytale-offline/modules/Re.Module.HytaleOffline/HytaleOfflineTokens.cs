using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace Re.Module.HytaleOffline;

/// <summary>The locally minted identity and session tokens for one test launch. The values are
/// ephemeral and never persisted.</summary>
internal sealed record LocalHytaleSession(
    string IdentityToken,
    string SessionToken,
    DateTimeOffset ExpiresAt);

/// <summary>Mints the Ed25519 OmniAuth-shaped JWTs the client accepts from a loopback issuer.
/// A key path keeps one signing identity across the launcher and an out-of-process local node;
/// without one the key is generated per instance and never leaves memory.</summary>
internal sealed class HytaleOfflineTokens
{
    private const string ServerAudience = "hytale-server";
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(10);

    private readonly Ed25519PrivateKeyParameters _privateKey;
    private readonly Ed25519PublicKeyParameters _publicKey;

    public HytaleOfflineTokens(int port = 8443, string? keyPath = null)
    {
        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port));
        Port = port;
        Issuer = $"https://127.0.0.1:{port}";
        if (keyPath is null)
        {
            _privateKey = new Ed25519PrivateKeyParameters(new SecureRandom());
            KeyId = Guid.NewGuid().ToString("N");
        }
        else
        {
            (_privateKey, KeyId) = LoadOrCreate(keyPath);
        }
        _publicKey = _privateKey.GeneratePublicKey();
    }

    public int Port { get; }

    public string Issuer { get; }

    public string KeyId { get; }

    public IReadOnlyDictionary<string, object> PublicJwk => new Dictionary<string, object>
    {
        ["kty"] = "OKP",
        ["crv"] = "Ed25519",
        ["x"] = Base64Url(_publicKey.GetEncoded()),
        ["use"] = "sig",
        ["alg"] = "EdDSA",
        ["kid"] = KeyId,
    };

    public LocalHytaleSession CreateSession(string uuid, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uuid);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var identity = new Dictionary<string, object>
        {
            ["sub"] = uuid,
            ["name"] = name,
            ["username"] = name,
            ["profile"] = new Dictionary<string, object> { ["username"] = name },
            ["entitlements"] = new[] { "game.base" },
            ["scope"] = "hytale:server hytale:client",
            ["aud"] = ServerAudience,
        };
        var session = new Dictionary<string, object>
        {
            ["sub"] = uuid,
            ["name"] = name,
            ["scope"] = "hytale:server",
            ["aud"] = ServerAudience,
        };

        var expires = DateTimeOffset.UtcNow.Add(SessionLifetime);
        return new LocalHytaleSession(
            Sign(identity, expires, includePrivateKey: true),
            Sign(session, expires, includePrivateKey: false),
            expires);
    }

    public string CreateGrant(string uuid, string name, string audience, string? scope = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uuid);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(audience);

        return Sign(
            new Dictionary<string, object>
            {
                ["sub"] = uuid,
                ["name"] = name,
                ["username"] = name,
                ["aud"] = audience,
                ["scope"] = string.IsNullOrWhiteSpace(scope)
                    ? "hytale:server hytale:client"
                    : scope,
            },
            DateTimeOffset.UtcNow.Add(SessionLifetime),
            includePrivateKey: false);
    }

    public string CreateAccessToken(
        string uuid,
        string name,
        string audience,
        string? scope = null,
        string? certificateFingerprint = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uuid);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(audience);

        var claims = new Dictionary<string, object>
        {
            ["sub"] = uuid,
            ["name"] = name,
            ["username"] = name,
            ["aud"] = audience,
            ["scope"] = string.IsNullOrWhiteSpace(scope)
                ? "hytale:server hytale:client"
                : scope,
            ["entitlements"] = new[] { "game.base" },
        };
        if (!string.IsNullOrWhiteSpace(certificateFingerprint))
        {
            claims["cnf"] = new Dictionary<string, string>
            {
                ["x5t#S256"] = certificateFingerprint,
            };
        }

        return Sign(claims, DateTimeOffset.UtcNow.Add(SessionLifetime), includePrivateKey: false);
    }

    /// <summary>Verifies a bearer token minted by this issuer: Ed25519 signature, issuer, expiry
    /// and, when supplied, audience. Decoding claims alone is never enough for a grant exchange.
    /// </summary>
    public bool TryValidateBearer(
        string token,
        out string uuid,
        out string name,
        string? audience = null)
    {
        uuid = string.Empty;
        name = string.Empty;
        try
        {
            var parts = token.Split('.');
            if (parts.Length != 3)
                return false;
            using var header = JsonDocument.Parse(Base64UrlDecode(parts[0]));
            if (!header.RootElement.TryGetProperty("alg", out var algorithm)
                || !string.Equals(algorithm.GetString(), "EdDSA", StringComparison.Ordinal))
            {
                return false;
            }

            var signingInput = Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}");
            var verifier = new Ed25519Signer();
            verifier.Init(false, _publicKey);
            verifier.BlockUpdate(signingInput, 0, signingInput.Length);
            if (!verifier.VerifySignature(Base64UrlDecode(parts[2])))
                return false;

            using var document = JsonDocument.Parse(Base64UrlDecode(parts[1]));
            var root = document.RootElement;
            if (!root.TryGetProperty("sub", out var subject)
                || !root.TryGetProperty("name", out var player)
                || !root.TryGetProperty("exp", out var expiry)
                || !expiry.TryGetInt64(out var expires)
                || expires <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                || !root.TryGetProperty("iss", out var issuer)
                || !string.Equals(issuer.GetString(), Issuer, StringComparison.Ordinal))
            {
                return false;
            }
            if (!string.IsNullOrWhiteSpace(audience)
                && (!root.TryGetProperty("aud", out var actual)
                    || !AudienceMatches(actual, audience)))
            {
                return false;
            }

            uuid = subject.GetString() ?? string.Empty;
            name = player.GetString() ?? string.Empty;
            return uuid.Length > 0 && name.Length > 0;
        }
        catch (Exception exception) when (
            exception is FormatException or JsonException or InvalidOperationException
                or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Verified form of a local bearer token with no audience constraint. Kept for the
    /// routes that only need identity; the caller still must enforce its own authorization.</summary>
    public bool TryReadBearer(string token, out string uuid, out string name) =>
        TryValidateBearer(token, out uuid, out name);

    private static bool AudienceMatches(JsonElement value, string expected) =>
        value.ValueKind switch
        {
            JsonValueKind.String => string.Equals(
                value.GetString(), expected, StringComparison.Ordinal),
            JsonValueKind.Array => value.EnumerateArray().Any(item =>
                item.ValueKind == JsonValueKind.String
                && string.Equals(item.GetString(), expected, StringComparison.Ordinal)),
            _ => false,
        };

    public static bool TryReadClaims(string token, out string uuid, out string name)
    {
        uuid = string.Empty;
        name = string.Empty;
        try
        {
            var parts = token.Split('.');
            if (parts.Length != 3)
                return false;
            using var document = JsonDocument.Parse(Base64UrlDecode(parts[1]));
            var root = document.RootElement;
            if (!root.TryGetProperty("sub", out var subject)
                || !root.TryGetProperty("name", out var player))
            {
                return false;
            }
            uuid = subject.GetString() ?? string.Empty;
            name = player.GetString() ?? string.Empty;
            return uuid.Length > 0 && name.Length > 0;
        }
        catch (Exception exception) when (
            exception is FormatException or JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static (Ed25519PrivateKeyParameters Key, string KeyId) LoadOrCreate(string path)
    {
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full)
            ?? throw new ArgumentException("The token key path has no parent directory.", nameof(path));
        Directory.CreateDirectory(directory);
        if (OperatingSystem.IsWindows())
        {
            // The per-user data root is already private on Windows; the file ACL follows it.
        }
        else
        {
            File.SetUnixFileMode(
                directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        if (File.Exists(full))
            return ReadKey(full);

        var key = new Ed25519PrivateKeyParameters(new SecureRandom());
        var keyId = Guid.NewGuid().ToString("N");
        var document = JsonSerializer.SerializeToUtf8Bytes(
            new StoredKey(keyId, Convert.ToBase64String(key.GetEncoded())));
        var temporary = full + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temporary, document);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    temporary,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            File.Move(temporary, full, overwrite: false);
        }
        catch (IOException) when (File.Exists(full))
        {
            // Another process won the first-use race; both callers must use its key.
            return ReadKey(full);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            throw new HytaleOfflineException(
                $"The local token key '{full}' cannot be written.", exception);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
        return (key, keyId);
    }

    private static (Ed25519PrivateKeyParameters Key, string KeyId) ReadKey(string full)
    {
        try
        {
            var stored = JsonSerializer.Deserialize<StoredKey>(File.ReadAllText(full));
            if (stored is null
                || string.IsNullOrWhiteSpace(stored.KeyId)
                || string.IsNullOrWhiteSpace(stored.PrivateKey))
            {
                throw new JsonException("The token key document is incomplete.");
            }
            var bytes = Convert.FromBase64String(stored.PrivateKey);
            if (bytes.Length != Ed25519PrivateKeyParameters.KeySize)
                throw new JsonException("The token key has the wrong length.");
            return (new Ed25519PrivateKeyParameters(bytes, 0), stored.KeyId);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException
                or FormatException)
        {
            throw new HytaleOfflineException(
                $"The local token key '{full}' cannot be read. Restore it from a backup or "
                + "remove the offline data root and patch the client again.",
                exception);
        }
    }

    private sealed record StoredKey(string KeyId, string PrivateKey);

    private string Sign(
        IReadOnlyDictionary<string, object> sessionClaims,
        DateTimeOffset expires,
        bool includePrivateKey)
    {
        var now = DateTimeOffset.UtcNow;
        var claims = new Dictionary<string, object>(sessionClaims)
        {
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = expires.ToUnixTimeSeconds(),
            ["iss"] = Issuer,
            ["jti"] = Guid.NewGuid().ToString("N"),
            ["omni"] = true,
        };

        var jwk = new Dictionary<string, object>
        {
            ["kty"] = "OKP",
            ["crv"] = "Ed25519",
            ["x"] = Base64Url(_publicKey.GetEncoded()),
            ["use"] = "sig",
            ["alg"] = "EdDSA",
            ["kid"] = KeyId,
        };
        if (includePrivateKey)
            jwk["d"] = Base64Url(_privateKey.GetEncoded());

        var header = new Dictionary<string, object>
        {
            ["alg"] = "EdDSA",
            ["typ"] = "JWT",
            ["kid"] = KeyId,
            ["jwk"] = jwk,
        };

        var encodedHeader = Base64Url(JsonSerializer.SerializeToUtf8Bytes(header));
        var encodedClaims = Base64Url(JsonSerializer.SerializeToUtf8Bytes(claims));
        var signingInput = Encoding.ASCII.GetBytes($"{encodedHeader}.{encodedClaims}");

        var signer = new Ed25519Signer();
        signer.Init(true, _privateKey);
        signer.BlockUpdate(signingInput, 0, signingInput.Length);
        return $"{encodedHeader}.{encodedClaims}.{Base64Url(signer.GenerateSignature())}";
    }

    private static string Base64Url(ReadOnlySpan<byte> value) =>
        Convert.ToBase64String(value)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + ((4 - padded.Length % 4) % 4), '=');
        return Convert.FromBase64String(padded);
    }
}
