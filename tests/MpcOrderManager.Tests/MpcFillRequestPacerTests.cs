using System.Net;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public class MpcFillRequestPacerTests
{
    private sealed class OkHandler : HttpMessageHandler
    {
        public int Sent { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly ManualClock _clock = new();
    private readonly OkHandler _inner = new();
    private readonly List<TimeSpan> _waits = [];

    /// <summary><paramref name="clockAdvancesDuringWaits"/> false models concurrent callers that
    /// all reserve a slot before any of them has finished waiting.</summary>
    private HttpClient Client(bool clockAdvancesDuringWaits = true) =>
        new(new MpcFillRequestPacer(_inner, _clock, (wait, _) =>
        {
            _waits.Add(wait);
            if (clockAdvancesDuringWaits)
                _clock.Now += wait;
            return Task.CompletedTask;
        }));

    private static async Task SendAsync(HttpClient client, int count, string url = "https://mpcfill.com/2/editorSearch/")
    {
        for (var i = 0; i < count; i++)
        {
            using var response = await client.GetAsync(url);
        }
    }

    [Fact]
    public async Task SeventhRequestInTheWindow_WaitsUntilTheOldestLeavesIt()
    {
        using var client = Client();

        await SendAsync(client, 8);

        Assert.Equal(TimeSpan.FromSeconds(10), Assert.Single(_waits));
        Assert.Equal(8, _inner.Sent);
    }

    [Fact]
    public async Task Window_IsRolling()
    {
        using var client = Client();
        await SendAsync(client, 6);

        _clock.Now += TimeSpan.FromSeconds(4);
        await SendAsync(client, 1);

        Assert.Equal(TimeSpan.FromSeconds(6), Assert.Single(_waits));
    }

    [Fact]
    public async Task ConcurrentBurst_IsScheduledSixPerWindow()
    {
        using var client = Client(clockAdvancesDuringWaits: false);

        await SendAsync(client, 13);

        Assert.Equal(
            [.. Enumerable.Repeat(TimeSpan.FromSeconds(10), 6), TimeSpan.FromSeconds(20)],
            _waits);
    }

    [Fact]
    public async Task OtherHosts_AreNeverPaced()
    {
        using var client = Client();

        await SendAsync(client, 20, "https://api.scryfall.com/cards/named?exact=Sol%20Ring");

        Assert.Empty(_waits);
        Assert.Equal(20, _inner.Sent);
    }
}
