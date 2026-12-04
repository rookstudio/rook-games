using System.Net;
using FluentAssertions;
using Re.Accounts;
using Re.Eco.SS14;

namespace Re.Eco.SS14.Tests;

public sealed class SS14AuthTests
{
    [Fact]
    public async Task AuthenticatesAndNormalizesTheSession()
    {
        var user = Guid.NewGuid();
        var handler = new FakeHandler(_ => Task.FromResult(FakeHandler.Json(new
        {
            token = "secret-token",
            username = "Player",
            userId = user,
            expireTime = DateTimeOffset.UtcNow.AddDays(30),
        })));
        var auth = new SS14AuthClient(new HttpClient(handler));
        var session = await auth.AuthenticateAsync("Player", "hunter2", null);
        session.Token.Should().Be("secret-token");
        session.Username.Should().Be("Player");
        session.UserId.Should().Be(user.ToString());
        handler.Requests.Should().ContainSingle();
        handler.Requests[0].RequestUri!.AbsolutePath.Should().Be("/api/auth/authenticate");
    }

    [Fact]
    public async Task MapsDeniedCredentialsToAStableCode()
    {
        var handler = new FakeHandler(_ => Task.FromResult(FakeHandler.Json(new
        {
            errors = new[] { "bad password" },
            code = "InvalidCredentials",
        }, HttpStatusCode.Unauthorized)));
        var auth = new SS14AuthClient(new HttpClient(handler));
        var action = () => auth.AuthenticateAsync("Player", "wrong", null);
        await action.Should().ThrowAsync<SS14Exception>()
            .Where(exception => exception.Code == "ss14.auth-invalid-credentials");
    }

    [Fact]
    public async Task MapsTwoFactorAndLockedAccounts()
    {
        var tfa = new SS14AuthClient(new HttpClient(new FakeHandler(_ =>
            Task.FromResult(FakeHandler.Json(new
            {
                errors = Array.Empty<string>(),
                code = "TfaRequired",
            }, HttpStatusCode.Unauthorized)))));
        await FluentActions.Awaiting(() => tfa.AuthenticateAsync("P", "p", null))
            .Should().ThrowAsync<SS14Exception>()
            .Where(exception => exception.Code == "ss14.auth-tfa-required");
        var locked = new SS14AuthClient(new HttpClient(new FakeHandler(_ =>
            Task.FromResult(FakeHandler.Json(new
            {
                errors = Array.Empty<string>(),
                code = "AccountLocked",
            }, HttpStatusCode.Unauthorized)))));
        await FluentActions.Awaiting(() => locked.AuthenticateAsync("P", "p", null))
            .Should().ThrowAsync<SS14Exception>()
            .Where(exception => exception.Code == "ss14.auth-locked");
    }

    [Fact]
    public async Task ProviderAsksForTfaOnlyAfterTheServerRequiresIt()
    {
        var calls = 0;
        var asked = 0;
        var handler = new FakeHandler(request =>
        {
            calls++;
            return Task.FromResult(calls == 1
                ? FakeHandler.Json(new
                {
                    errors = Array.Empty<string>(),
                    code = "TfaRequired",
                }, HttpStatusCode.Unauthorized)
                : FakeHandler.Json(new
                {
                    token = "token",
                    username = "Player",
                    userId = Guid.NewGuid(),
                    expireTime = DateTimeOffset.UtcNow.AddDays(1),
                }));
        });
        var provider = new SS14AccountProvider(new SS14AuthClient(new HttpClient(handler)));

        var result = await provider.LoginAsync(new AccountLoginRequest(
            (_, _, _) => Task.CompletedTask)
        {
            AskCredentials = (_, _) => Task.FromResult<AccountCredentialInput?>(
                new AccountCredentialInput("Player", "hunter2")),
            AskSecret = (label, hint, _) =>
            {
                asked++;
                label.Should().Contain("two-factor");
                hint.Should().NotBeNullOrWhiteSpace();
                return Task.FromResult<string?>("123456");
            },
        });

        asked.Should().Be(1);
        calls.Should().Be(2);
        result.Credential!.AccessToken.Should().Be("token");
    }

    [Fact]
    public async Task RefreshReportsAnExpiredSessionAndPingReportsFalse()
    {
        var handler = new FakeHandler(request => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/auth/refresh"
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        var auth = new SS14AuthClient(new HttpClient(handler));
        await FluentActions.Awaiting(() => auth.RefreshAsync("token"))
            .Should().ThrowAsync<SS14Exception>()
            .Where(exception => exception.Code == "ss14.auth-expired");
        (await auth.PingAsync("token")).Should().BeFalse();
    }

    [Fact]
    public async Task UsesTheFallbackOnlyWhenThePrimaryFails()
    {
        var primary = 0;
        var fallback = 0;
        var handler = new FakeHandler(request =>
        {
            if (request.RequestUri!.Host == "primary.test")
            {
                primary++;
                throw new HttpRequestException("offline");
            }
            fallback++;
            return Task.FromResult(FakeHandler.Json(new
            {
                token = "token",
                username = "Player",
                userId = Guid.NewGuid(),
                expireTime = DateTimeOffset.UtcNow.AddDays(1),
            }));
        });
        var auth = new SS14AuthClient(new HttpClient(handler), new SS14AuthOptions
        {
            Url = "https://primary.test/",
            FallbackUrl = "https://fallback.test/",
        });
        var session = await auth.AuthenticateAsync("Player", "pass", null);
        session.Token.Should().Be("token");
        primary.Should().BeGreaterThan(0);
        fallback.Should().Be(1);
    }
}
