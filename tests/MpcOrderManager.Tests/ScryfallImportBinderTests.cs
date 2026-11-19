using System.Net;
using System.Text;
using MpcOrderManager.Models;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public class ScryfallImportBinderTests
{
    private const string SolRingId = "0afa0e33-4804-4b00-b625-c2d6b61090fc";
    private const string IslandId = "8e8e6a7c-6a9e-4c3e-9c6c-4f1f3a1b2c3d";

    private sealed class RecordingHandler(HttpStatusCode status, string json) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private static ScryfallClient Client(RecordingHandler handler) =>
        new(handler, delay: (_, _) => Task.CompletedTask);

    private static ResolvedImportLine Resolved(PendingImportLine line) =>
        new(line, new CardSlot { FrontId = "drive-" + line.FrontQuery, FrontName = line.FrontQuery });

    private static PendingImportLine Line(
        string query, string cardType = "CARD", string? set = null, string? number = null, string? scryfallId = null) =>
        new(1, query, null, null, null, cardType, 1, set, number, scryfallId);

    [Fact]
    public async Task DeckSiteScryfallId_BindsWithoutALookup()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, "{}");
        var card = Resolved(Line("Sol Ring", scryfallId: SolRingId.ToUpperInvariant()));

        await ScryfallImportBinder.BindAsync(Client(handler), [card]);

        Assert.Equal(SolRingId, card.Slot.ScryfallId);
        Assert.Empty(handler.Bodies);
    }

    [Fact]
    public async Task Lines_AreLookedUpBySetAndNumberElseByName_InOneRequest()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, $$"""
            {"object":"list","not_found":[{"name":"Nonexistent"}],"data":[
              {"object":"card","id":"{{IslandId}}","name":"Island","set":"znr","collector_number":"381"},
              {"object":"card","id":"{{SolRingId}}","name":"Sol Ring","set":"c21","collector_number":"263"}]}
            """);
        var printing = Resolved(Line("Island", set: "ZNR", number: "381"));
        var byName = Resolved(Line("Sol Ring"));
        var secondCopy = new ResolvedImportLine(byName.Source, new CardSlot { FrontId = "x", FrontName = "Sol Ring" });
        var cardback = Resolved(Line("Sol Ring", cardType: "CARDBACK"));
        var unknown = Resolved(Line("Nonexistent"));

        await ScryfallImportBinder.BindAsync(Client(handler), [printing, byName, secondCopy, cardback, unknown]);

        Assert.Equal(IslandId, printing.Slot.ScryfallId);
        Assert.Equal(SolRingId, byName.Slot.ScryfallId);
        Assert.Equal(SolRingId, secondCopy.Slot.ScryfallId);
        Assert.Null(cardback.Slot.ScryfallId);
        Assert.Null(unknown.Slot.ScryfallId);
        Assert.Equal(
            """{"identifiers":[{"set":"znr","collector_number":"381"},{"name":"Sol Ring"},{"name":"Nonexistent"}]}""",
            Assert.Single(handler.Bodies));
    }

    [Fact]
    public async Task ScryfallFailure_LeavesCardsUnbound_WithoutFailingTheImport()
    {
        var handler = new RecordingHandler(HttpStatusCode.InternalServerError, "oops");
        var card = Resolved(Line("Sol Ring"));

        await ScryfallImportBinder.BindAsync(Client(handler), [card]);

        Assert.Null(card.Slot.ScryfallId);
        Assert.Single(handler.Bodies);
    }
}
