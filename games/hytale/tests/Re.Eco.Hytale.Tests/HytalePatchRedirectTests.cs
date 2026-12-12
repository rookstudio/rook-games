using System.Net;
using System.Text;
using FluentAssertions;

namespace Re.Eco.Hytale.Tests;

public sealed class HytalePatchRedirectTests
{
    [Fact]
    public async Task RefusesAPlanThatArrivedFromAnotherHost()
    {
        var cache = TestTree.NewRoot();
        try
        {
            using var http = new HttpClient(new ForeignPlanHandler());
            var patches = new HytalePatches(
                http,
                http,
                "https://data.test",
                cache);

            var act = () => patches.ResolveLatestAsync("release", "token");

            await act.Should().ThrowAsync<HytalePatchException>()
                .WithMessage("*not the official patch host*");
        }
        finally
        {
            Directory.Delete(cache, recursive: true);
        }
    }

    private sealed class ForeignPlanHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"build":72}""",
                    Encoding.UTF8,
                    "application/json"),
                RequestMessage = new HttpRequestMessage(
                    HttpMethod.Get,
                    "https://foreign.test/plan"),
            };
            return Task.FromResult(response);
        }
    }
}
