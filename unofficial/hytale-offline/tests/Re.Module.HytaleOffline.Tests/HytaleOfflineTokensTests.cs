using System.Text;
using System.Text.Json;
using FluentAssertions;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace Re.Module.HytaleOffline.Tests;

public sealed class HytaleOfflineTokensTests
{
    [Fact]
    public void MintsAnIdentityTokenWithAPrivateJwkAndASessionTokenWithoutIt()
    {
        var tokens = new HytaleOfflineTokens(8443);
        var session = tokens.CreateSession(
            "11111111-1111-4111-8111-111111111111",
            "Player");

        var identityHeader = Header(session.IdentityToken);
        identityHeader.GetProperty("alg").GetString().Should().Be("EdDSA");
        identityHeader.GetProperty("kid").GetString().Should().Be(tokens.KeyId);
        identityHeader.GetProperty("jwk").GetProperty("d").GetString().Should().NotBeNullOrEmpty();

        var sessionHeader = Header(session.SessionToken);
        sessionHeader.GetProperty("jwk").TryGetProperty("d", out _).Should().BeFalse();

        var claims = Claims(session.IdentityToken);
        claims.GetProperty("sub").GetString().Should().Be(
            "11111111-1111-4111-8111-111111111111");
        claims.GetProperty("name").GetString().Should().Be("Player");
        claims.GetProperty("iss").GetString().Should().Be("https://127.0.0.1:8443");
        claims.GetProperty("aud").GetString().Should().Be("hytale-server");
        claims.GetProperty("scope").GetString().Should().Be("hytale:server hytale:client");
    }

    [Fact]
    public void SignsEveryTokenWithThePublishedPublicKey()
    {
        var tokens = new HytaleOfflineTokens(8443);
        var session = tokens.CreateSession(Guid.NewGuid().ToString("d"), "Player");

        Verify(tokens, session.IdentityToken);
        Verify(tokens, session.SessionToken);
    }

    [Fact]
    public void ReadsTheClaimsItMinted()
    {
        var tokens = new HytaleOfflineTokens(8443);
        var session = tokens.CreateSession(Guid.NewGuid().ToString("d"), "Player");

        HytaleOfflineTokens.TryReadClaims(
            session.SessionToken,
            out var uuid,
            out var name).Should().BeTrue();

        uuid.Should().NotBeNullOrWhiteSpace();
        name.Should().Be("Player");
    }


    [Fact]
    public void ReusesAPersistedSigningKeyAcrossProcesses()
    {
        var root = TestTree.Root();
        try
        {
            var path = Path.Combine(root, "token-key.json");
            var first = new HytaleOfflineTokens(8443, path);
            var second = new HytaleOfflineTokens(8443, path);
            var session = first.CreateSession(Guid.NewGuid().ToString("d"), "Player");

            second.KeyId.Should().Be(first.KeyId);
            second.PublicJwk["x"].Should().Be(first.PublicJwk["x"]);
            second.TryValidateBearer(session.SessionToken, out _, out var name).Should().BeTrue();
            name.Should().Be("Player");
            if (!OperatingSystem.IsWindows())
            {
                File.GetUnixFileMode(path).Should().Be(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void Verify(HytaleOfflineTokens tokens, string token)
    {
        var parts = token.Split('.');
        var header = Header(token);
        var jwk = header.GetProperty("jwk");
        var publicKey = new Ed25519PublicKeyParameters(
            Base64UrlDecode(jwk.GetProperty("x").GetString()!),
            0);
        var signer = new Ed25519Signer();
        signer.Init(false, publicKey);
        var input = Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}");
        signer.BlockUpdate(input, 0, input.Length);
        signer.VerifySignature(Base64UrlDecode(parts[2])).Should().BeTrue();
    }

    private static JsonElement Header(string token)
    {
        using var document = JsonDocument.Parse(Base64UrlDecode(token.Split('.')[0]));
        return document.RootElement.Clone();
    }

    private static JsonElement Claims(string token)
    {
        using var document = JsonDocument.Parse(Base64UrlDecode(token.Split('.')[1]));
        return document.RootElement.Clone();
    }

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + ((4 - padded.Length % 4) % 4), '=');
        return Convert.FromBase64String(padded);
    }
}
