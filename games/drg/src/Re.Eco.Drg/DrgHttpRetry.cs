using System.Net;

namespace Re.Eco.Drg;

/// <summary>The retry policy shared by mod.io catalogue requests and file transfers: two retries
/// on a rate-limited or server error, honouring <c>Retry-After</c> and capping the wait.</summary>
internal static class DrgHttpRetry
{
    private const int MaxRetries = 2;

    /// <summary>True when the response is transient and the attempt budget is not spent.</summary>
    public static bool ShouldRetry(HttpResponseMessage response, int attempt) =>
        attempt < MaxRetries
        && (response.StatusCode == HttpStatusCode.TooManyRequests
            || (int)response.StatusCode >= 500);

    /// <summary>How long to wait before the next attempt.</summary>
    public static TimeSpan Delay(HttpResponseMessage response, int attempt)
    {
        var retryAfter = response.Headers.RetryAfter;
        var delay = retryAfter?.Delta
            ?? (retryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : (TimeSpan?)null)
            ?? TimeSpan.FromSeconds(1 << attempt);
        return delay < TimeSpan.Zero
            ? TimeSpan.Zero
            : delay > TimeSpan.FromSeconds(10) ? TimeSpan.FromSeconds(10) : delay;
    }
}
