using System.Net;

namespace MpcOrderManager.Services;

/// <summary>
/// How hard <see cref="RateLimitRetryHandler"/> tries before handing a 429 back. Attach a
/// non-default policy to a request with <see cref="RateLimitRetryHandler.PolicyOption"/>.
/// </summary>
public sealed record RateLimitRetryPolicy(int MaxRetries, TimeSpan MaxRetryDelay, IProgress<TimeSpan>? Waiting = null)
{
    /// <summary>Interactive requests: give the error back rather than freeze a dialog.</summary>
    public static readonly RateLimitRetryPolicy Default = new(3, TimeSpan.FromSeconds(30));

    /// <summary>Batch import: a long list should finish slowly rather than fail.
    /// <paramref name="waiting"/> hears every wait so the UI can say why it paused.</summary>
    public static RateLimitRetryPolicy Import(IProgress<TimeSpan>? waiting = null) =>
        new(8, TimeSpan.FromSeconds(60), waiting);

    /// <summary>Status line for a <see cref="Waiting"/> report, shared by every import surface.</summary>
    public static string WaitingMessage(TimeSpan wait) =>
        $"Waiting for mpcfill rate limit… retrying in {Math.Ceiling(wait.TotalSeconds)} s.";
}

/// <summary>
/// mpcfill.com sits behind a Cloudflare rate limit that answers bursts with 429
/// ("error code: 1015") and a Retry-After of about 10 s. Waits that long and resends, so a
/// burst of searches is slowed down instead of failing.
/// <paramref name="fallbackDelay"/> is the wait when a 429 carries no Retry-After
/// (default <see cref="DefaultRetryDelay"/>).
/// </summary>
public sealed class RateLimitRetryHandler(
    HttpMessageHandler innerHandler,
    TimeSpan? minimumDelay = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null,
    TimeSpan? attemptTimeout = null,
    TimeSpan? fallbackDelay = null)
    : DelegatingHandler(innerHandler)
{
    public static readonly HttpRequestOptionsKey<RateLimitRetryPolicy> PolicyOption = new(nameof(RateLimitRetryPolicy));

    public static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Cloudflare reports "Retry-After: 0" for a request that lands right on the edge of the
    /// block window and still answers 429 (observed live); without a floor the remaining retries
    /// would fire back to back and all fail.
    /// </summary>
    public static readonly TimeSpan DefaultMinimumDelay = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Budget for one send. Enforced here rather than by <see cref="HttpClient.Timeout"/>, whose
    /// single token would also have to cover every retry wait and pacer delay of an import.
    /// </summary>
    public static readonly TimeSpan DefaultAttemptTimeout = TimeSpan.FromSeconds(60);

    private readonly TimeSpan _attemptTimeout = attemptTimeout ?? DefaultAttemptTimeout;
    private readonly TimeSpan _minimumDelay = minimumDelay ?? DefaultMinimumDelay;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? ((wait, ct) => Task.Delay(wait, ct));
    private readonly TimeSpan _fallbackDelay = fallbackDelay ?? DefaultRetryDelay;

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var policy = request.Options.TryGetValue(PolicyOption, out var requested) ? requested : RateLimitRetryPolicy.Default;

        for (var attempt = 0; ; attempt++)
        {
            var response = await SendAttemptAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.TooManyRequests || attempt == policy.MaxRetries)
                return response;

            var wait = RetryDelay(response, _fallbackDelay);
            if (wait > policy.MaxRetryDelay)
                return response;

            if (wait < _minimumDelay)
                wait = _minimumDelay;

            response.Dispose();
            policy.Waiting?.Report(wait);
            await _delay(wait, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<HttpResponseMessage> SendAttemptAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attempt.CancelAfter(_attemptTimeout);
        try
        {
            var response = await base.SendAsync(request, attempt.Token).ConfigureAwait(false);
            try
            {
                // The client no longer has an overall timeout, so the body read must fit this attempt too.
                await response.Content.LoadIntoBufferAsync(attempt.Token).ConfigureAwait(false);
            }
            catch
            {
                response.Dispose();
                throw;
            }
            return response;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpRequestException is what every caller already reports as "could not reach".
            throw new HttpRequestException(
                $"{request.RequestUri?.Host} did not answer within {_attemptTimeout.TotalSeconds:0} s.",
                new TimeoutException(ex.Message, ex));
        }
    }

    internal static TimeSpan RetryDelay(HttpResponseMessage response, TimeSpan fallback)
    {
        var delay = response.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - DateTimeOffset.UtcNow,
            _ => fallback,
        };
        return delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
    }
}
