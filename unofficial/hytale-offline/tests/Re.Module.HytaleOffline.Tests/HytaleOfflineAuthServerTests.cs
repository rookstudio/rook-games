using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using FluentAssertions;

namespace Re.Module.HytaleOffline.Tests;

public sealed class HytaleOfflineAuthServerTests
{
    [Fact]
    public async Task ServesASessionAndJwksOverTheLoopbackTlsEndpoint()
    {
        var root = TestTree.Root();
        try
        {
            var port = FreePort();
            using var certificates = new HytaleOfflineCertificates(root);
            var tokens = new HytaleOfflineTokens(port);
            await using var server = new HytaleOfflineAuthServer(tokens, certificates);
            await server.StartAsync();

            using var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
            };
            using var client = new HttpClient(handler)
            {
                BaseAddress = new Uri($"https://127.0.0.1:{port}"),
            };

            using var response = await client.PostAsJsonAsync(
                "/game-session/new",
                new
                {
                    uuid = "11111111-1111-4111-8111-111111111111",
                    username = "Player",
                });
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            body.RootElement.GetProperty("identityToken").GetString().Should().NotBeNullOrEmpty();
            body.RootElement.GetProperty("sessionToken").GetString().Should().NotBeNullOrEmpty();

            using var jwksResponse = await client.GetAsync("/.well-known/jwks.json");
            jwksResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using var jwks = JsonDocument.Parse(await jwksResponse.Content.ReadAsStringAsync());
            jwks.RootElement.GetProperty("keys").EnumerateArray().First()
                .GetProperty("kid").GetString().Should().Be(tokens.KeyId);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ServesGrantAndAccessTokenRoutes()
    {
        var root = TestTree.Root();
        try
        {
            var port = FreePort();
            using var certificates = new HytaleOfflineCertificates(root);
            var tokens = new HytaleOfflineTokens(port);
            await using var server = new HytaleOfflineAuthServer(tokens, certificates);
            await server.StartAsync();

            using var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
            };
            using var client = new HttpClient(handler)
            {
                BaseAddress = new Uri($"https://127.0.0.1:{port}"),
            };
            var session = tokens.CreateSession(Guid.NewGuid().ToString("d"), "Player");

            using var grantResponse = await client.PostAsJsonAsync(
                "/game-session/authorize",
                new { identityToken = session.IdentityToken, aud = "hytale-server" });
            grantResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using var grantBody = JsonDocument.Parse(
                await grantResponse.Content.ReadAsStringAsync());
            var grant = grantBody.RootElement.GetProperty("authorizationGrant").GetString();
            grant.Should().NotBeNullOrEmpty();

            using var exchangeResponse = await client.PostAsJsonAsync(
                "/game-session/exchange",
                new { authorizationGrant = grant });
            exchangeResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using var exchangeBody = JsonDocument.Parse(
                await exchangeResponse.Content.ReadAsStringAsync());
            exchangeBody.RootElement.GetProperty("accessToken").GetString()
                .Should().NotBeNullOrEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
