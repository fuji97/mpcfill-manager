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

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? ((wait, ct) => Task.Delay(wait, ct));

    /// <summary>Start times of recent and already-scheduled requests, ascending.</summary>
    private readonly List<DateTimeOffset> _starts = [];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (string.Equals(request.RequestUri?.Host, PacedHost, StringComparison.OrdinalIgnoreCase))
        {
            var wait = ReserveStart();
            if (wait > TimeSpan.Zero)
                await _delay(wait, cancellationToken).ConfigureAwait(false);
        }

        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private TimeSpan ReserveStart()
    {
        lock (_starts)
        {
            var now = _time.GetUtcNow();
            _starts.RemoveAll(start => start <= now - RollingWindow);

            // Full window: start once the MaxRequests-th most recent start has left it.
            var next = _starts.Count < MaxRequests ? now : _starts[^MaxRequests] + RollingWindow;
            _starts.Add(next);
            _starts.Sort();
            return next - now;
        }
    }
}
