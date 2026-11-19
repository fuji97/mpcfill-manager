namespace MpcOrderManager.Services;

/// <summary>
/// Schedules request starts so at most <c>maxRequests</c> start in any rolling <c>window</c>.
/// <see cref="Reserve"/> books the next free start and returns how long the caller must wait for
/// it, so concurrent callers queue up instead of all starting at once.
/// </summary>
public sealed class RequestRateLimiter(int maxRequests, TimeSpan window, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Start times of recent and already-scheduled requests, ascending.</summary>
    private readonly List<DateTimeOffset> _starts = [];

    public TimeSpan Reserve()
    {
        lock (_starts)
        {
            var now = _time.GetUtcNow();
            _starts.RemoveAll(start => start <= now - window);

            // Full window: start once the maxRequests-th most recent start has left it.
            var next = _starts.Count < maxRequests ? now : _starts[^maxRequests] + window;
            _starts.Add(next);
            _starts.Sort();
            return next - now;
        }
    }
}
