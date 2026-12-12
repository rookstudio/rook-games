using System.Net;
using System.Net.Http.Headers;
using FluentAssertions;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleDownloadRedirectsTests
{
    [Fact]
    public async Task RefusesAnOfficialRedirectToAnotherHost()
    {
        using var inner = new ScriptedHandler(_ => Redirect("https://downloads.example.test/file"));
        using var client = new HttpClient(new HytaleDownloadRedirects(inner));
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "https://account-data.hytale.com/file");

        var act = () => client.SendAsync(request);

        await act.Should().ThrowAsync<HttpRequestException>()
            .WithMessage("*not an official Hytale host*");
        inner.Requests.Should().HaveCount(1);
    }

    [Fact]
    public async Task DropsCallerHeadersWhenAMirrorRedirectsAcrossHosts()
    {
        using var inner = new ScriptedHandler(request =>
            request.RequestUri!.Host == "mirror.test"
                ? Redirect("https://cdn.test/file")
                : Ok());
        using var client = new HttpClient(new HytaleDownloadRedirects(inner));
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://mirror.test/file");
        request.Headers.TryAddWithoutValidation("X-Api-Key", "secret");
        request.Headers.Range = new RangeHeaderValue(0, 15);

        using var response = await client.SendAsync(request);

        response.IsSuccessStatusCode.Should().BeTrue();
        inner.Requests.Should().HaveCount(2);
        inner.Requests[1].Headers.Contains("X-Api-Key").Should().BeFalse();
        var range = inner.Requests[1].Headers.Range!.Ranges.Should().ContainSingle().Subject;
        range.From.Should().Be(0);
        range.To.Should().Be(15);
    }

    [Fact]
    public async Task FollowsARedirectBetweenOfficialHosts()
    {
        using var inner = new ScriptedHandler(request =>
            request.RequestUri!.Host == "account-data.hytale.com"
                ? Redirect("https://cdn.hytale.com/file")
                : Ok());
        using var client = new HttpClient(new HytaleDownloadRedirects(inner));
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "https://account-data.hytale.com/file");

        using var response = await client.SendAsync(request);

        response.IsSuccessStatusCode.Should().BeTrue();
        inner.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task RefusesAnInsecureRedirect()
    {
        using var inner = new ScriptedHandler(_ => Redirect("http://cdn.test/file"));
        using var client = new HttpClient(new HytaleDownloadRedirects(inner));
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://mirror.test/file");

        var act = () => client.SendAsync(request);

        await act.Should().ThrowAsync<HttpRequestException>()
            .WithMessage("*non-HTTPS*");
    }

    private static HttpResponseMessage Redirect(string location) => new(HttpStatusCode.Found)
    {
        Headers = { Location = new Uri(location) },
    };

    private static HttpResponseMessage Ok() => new(HttpStatusCode.OK);

    private sealed class ScriptedHandler(
        Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }
}
