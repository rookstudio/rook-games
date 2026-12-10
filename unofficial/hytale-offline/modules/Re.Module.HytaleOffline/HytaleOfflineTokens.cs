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
/// The signing key is generated once per module load and never leaves memory.</summary>
internal sealed class HytaleOfflineTokens
{
    private const string ServerAudience = "hytale-server";
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(10);

    private readonly Ed25519PrivateKeyParameters _privateKey;
    private readonly Ed25519PublicKeyParameters _publicKey;

    public HytaleOfflineTokens(int port = 8443)
    {
        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port));
        Port = port;
        Issuer = $"https://127.0.0.1:{port}";
        _privateKey = new Ed25519PrivateKeyParameters(new SecureRandom());
        _publicKey = _privateKey.GeneratePublicKey();
        KeyId = Guid.NewGuid().ToString("N");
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

    /// <summary>Reads the identity claims of a bearer token. This local issuer only needs the
    /// values it minted; it does not accept tokens from another source.</summary>
    public bool TryReadBearer(string token, out string uuid, out string name) =>
        TryReadClaims(token, out uuid, out name);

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
