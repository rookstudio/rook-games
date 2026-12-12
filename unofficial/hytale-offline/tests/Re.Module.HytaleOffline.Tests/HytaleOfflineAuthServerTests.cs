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

    [Fact]
    public async Task RejectsAForeignHostHeaderAndATamperedGrant()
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

            using var foreign = new HttpRequestMessage(HttpMethod.Get, "/health");
            foreign.Headers.Host = "evil.test";
            using var foreignResponse = await client.SendAsync(foreign);
            foreignResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);

            var session = tokens.CreateSession(Guid.NewGuid().ToString("d"), "Player");
            var tampered = session.IdentityToken[..^2]
                + (session.IdentityToken[^2] == 'a' ? "bb" : "aa");
            using var exchange = await client.PostAsJsonAsync(
                "/game-session/exchange",
                new { authorizationGrant = tampered });
            exchange.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExchangeUsesTheRequestedServerAudience()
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
            var grant = tokens.CreateGrant(
                Guid.NewGuid().ToString("d"), "Player", "custom-server");

            using var response = await client.PostAsJsonAsync(
                "/game-session/exchange",
                new { authorizationGrant = grant, aud = "custom-server" });
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var access = body.RootElement.GetProperty("accessToken").GetString()!;
            var payload = access.Split('.')[1]
                .Replace('-', '+')
                .Replace('_', '/');
            payload = payload.PadRight(payload.Length + ((4 - payload.Length % 4) % 4), '=');
            using var claims = JsonDocument.Parse(Convert.FromBase64String(payload));
            claims.RootElement.GetProperty("aud").GetString().Should().Be("custom-server");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }


    [Fact]
    public async Task ControlStopRequiresThePerRunSecret()
    {
        var root = TestTree.Root();
        try
        {
            var port = FreePort();
            using var certificates = new HytaleOfflineCertificates(root);
            var tokens = new HytaleOfflineTokens(port);
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var server = new HytaleOfflineAuthServer(
                tokens,
                certificates,
                "run-secret",
                () => stopped.TrySetResult());
            await server.StartAsync();
            using var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
            };
            using var client = new HttpClient(handler)
            {
                BaseAddress = new Uri($"https://127.0.0.1:{port}"),
            };

            using var wrong = new HttpRequestMessage(HttpMethod.Post, "/control/stop");
            wrong.Headers.Add("X-Rook-Control", "wrong");
            using var refused = await client.SendAsync(wrong);
            refused.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            stopped.Task.IsCompleted.Should().BeFalse();

            using var accepted = new HttpRequestMessage(HttpMethod.Post, "/control/stop");
            accepted.Headers.Add("X-Rook-Control", "run-secret");
            using var response = await client.SendAsync(accepted);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(2));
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
