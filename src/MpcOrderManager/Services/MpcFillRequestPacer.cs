namespace MpcOrderManager.Services;

/// <summary>
/// Spaces requests to mpcfill.com so the client stays under Cloudflare's limit (roughly 7–11
/// requests per 10–15 s) instead of tripping it and sitting out a 429: at most
/// <see cref="MaxRequests"/> requests start in any <see cref="RollingWindow"/>. Other hosts
/// sharing the client (deck sites, card links) pass straight through.
/// </summary>
public sealed class MpcFillRequestPacer(
    HttpMessageHandler innerHandler,
    TimeProvider? time = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
    : DelegatingHandler(innerHandler)
{
    public const int MaxRequests = 6;
    public static readonly TimeSpan RollingWindow = TimeSpan.FromSeconds(10);
    private static readonly string PacedHost = new Uri(MpcFillApiClient.BaseUrl).Host;

    private readonly RequestRateLimiter _limiter = new(MaxRequests, RollingWindow, time);
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? ((wait, ct) => Task.Delay(wait, ct));

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (string.Equals(request.RequestUri?.Host, PacedHost, StringComparison.OrdinalIgnoreCase))
        {
            var wait = _limiter.Reserve();
            if (wait > TimeSpan.Zero)
                await _delay(wait, cancellationToken).ConfigureAwait(false);
        }

        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
