using System.Net;

namespace MpcOrderManager.Services;

/// <summary>
/// mpcfill.com sits behind a Cloudflare rate limit that answers bursts with 429
/// ("error code: 1015") and a Retry-After of about 10 s. Waits that long and resends, so a
/// burst of searches is slowed down instead of failing.
/// </summary>
public sealed class RateLimitRetryHandler(HttpMessageHandler innerHandler, TimeSpan? minimumDelay = null)
    : DelegatingHandler(innerHandler)
{
    public const int MaxRetries = 3;
    public static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Cloudflare reports "Retry-After: 0" for a request that lands right on the edge of the
    /// block window and still answers 429 (observed live); without a floor the remaining retries
    /// would fire back to back and all fail.
    /// </summary>
    public static readonly TimeSpan DefaultMinimumDelay = TimeSpan.FromSeconds(1);

    private readonly TimeSpan _minimumDelay = minimumDelay ?? DefaultMinimumDelay;

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.TooManyRequests || attempt == MaxRetries)
                return response;

            var delay = RetryDelay(response);
            if (delay > MaxRetryDelay)
                return response;

            if (delay < _minimumDelay)
                delay = _minimumDelay;

            response.Dispose();
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    internal static TimeSpan RetryDelay(HttpResponseMessage response)
    {
        var delay = response.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - DateTimeOffset.UtcNow,
            _ => DefaultRetryDelay,
        };
        return delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
    }
}
