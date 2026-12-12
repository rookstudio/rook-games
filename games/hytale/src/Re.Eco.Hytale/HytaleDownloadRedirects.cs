using System.Net;

namespace Re.Eco.Hytale;

/// <summary>Follows download redirects without letting an official URL leave the official host and
/// without carrying caller headers to a different origin. The inner handler must have automatic
/// redirects disabled; otherwise this handler sees only the final response.</summary>
internal sealed class HytaleDownloadRedirects(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    private const int MaxRedirects = 5;
    private static readonly HashSet<string> TransportHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Accept",
        "Accept-Encoding",
        "If-Range",
        "Range",
        "User-Agent",
    };

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Method != HttpMethod.Get && request.Method != HttpMethod.Head)
        {
            throw new HttpRequestException(
                "Only GET and HEAD downloads can follow redirects.");
        }

        var original = request.RequestUri
            ?? throw new HttpRequestException("A download request needs an absolute URL.");
        var current = request;
        for (var redirects = 0; ; redirects++)
        {
            var response = await base.SendAsync(current, cancellationToken).ConfigureAwait(false);
            if (!IsRedirect(response.StatusCode))
                return response;
            if (redirects == MaxRedirects)
            {
                response.Dispose();
                throw new HttpRequestException(
                    "The download endpoint redirected too many times.");
            }

            var location = response.Headers.Location;
            if (location is null)
                return response;
            var target = location.IsAbsoluteUri
                ? location
                : new Uri(current.RequestUri!, location);
            Validate(original, target);
            response.Dispose();
            current = Clone(current, target);
        }
    }

    private static void Validate(Uri original, Uri target)
    {
        if (!string.IsNullOrEmpty(target.UserInfo) || !target.IsDefaultPort)
        {
            throw new HttpRequestException(
                $"The download endpoint redirected to '{target.Host}' with an unsafe authority.");
        }

        var originalLoopback = IsLoopback(original.Host);
        var targetLoopback = IsLoopback(target.Host);
        if (!string.Equals(target.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !(originalLoopback && targetLoopback
                && string.Equals(target.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
        {
            throw new HttpRequestException(
                $"The download endpoint redirected to a non-HTTPS URL on '{target.Host}'.");
        }

        if (IsOfficial(original.Host) && !IsOfficial(target.Host))
        {
            throw new HttpRequestException(
                $"The official download endpoint redirected to '{target.Host}', which is not "
                + "an official Hytale host.");
        }
    }

    private static HttpRequestMessage Clone(HttpRequestMessage source, Uri target)
    {
        var clone = new HttpRequestMessage(source.Method, target)
        {
            Version = source.Version,
            VersionPolicy = source.VersionPolicy,
        };
        var keepAll = string.Equals(
            source.RequestUri?.Host,
            target.Host,
            StringComparison.OrdinalIgnoreCase);
        foreach (var header in source.Headers)
        {
            if (!keepAll && !TransportHeaders.Contains(header.Key))
                continue;
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        return clone;
    }

    private static bool IsRedirect(HttpStatusCode status) => status is
        HttpStatusCode.MovedPermanently or
        HttpStatusCode.Found or
        HttpStatusCode.SeeOther or
        HttpStatusCode.TemporaryRedirect or
        HttpStatusCode.PermanentRedirect;

    private static bool IsOfficial(string host) =>
        string.Equals(host, "hytale.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".hytale.com", StringComparison.OrdinalIgnoreCase);

    private static bool IsLoopback(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase);
}
