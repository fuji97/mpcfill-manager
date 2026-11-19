using System.Text.Json;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public class ScryfallCardTextTests
{
    private static ScryfallCard Parse(string json) => JsonSerializer.Deserialize<ScryfallCard>(json)!;

    [Fact]
    public void SingleFacedCreature_ShowsManaCostTypeTextAndPowerToughness()
    {
        var card = Parse("""
            {"name":"Grizzly Bears","mana_cost":"{1}{G}","type_line":"Creature — Bear",
             "oracle_text":"","power":"2","toughness":"2"}
            """);

        var face = Assert.Single(ScryfallCardText.Faces(card));

        Assert.Equal(new ScryfallFaceText("Grizzly Bears  {1}{G}", "Creature — Bear", "", "2/2"), face);
    }

    [Fact]
    public void DoubleFacedCard_ShowsBothFacesAndLoyalty()
    {
        var card = Parse("""
            {"name":"Delver of Secrets // Insectile Aberration","card_faces":[
              {"name":"Delver of Secrets","mana_cost":"{U}","type_line":"Creature — Human Wizard","power":"1","toughness":"1"},
              {"name":"Insectile Aberration","mana_cost":"","type_line":"Creature — Human Insect","oracle_text":"Flying","power":"3","toughness":"2"}]}
            """);

        var faces = ScryfallCardText.Faces(card);

        Assert.Equal(new[] { "Delver of Secrets  {U}", "Insectile Aberration" }, faces.Select(f => f.Title));
        Assert.Equal(new[] { "1/1", "3/2" }, faces.Select(f => f.Stats));
        Assert.Equal("Loyalty 3", ScryfallCardText.Faces(Parse("""{"name":"Jace","loyalty":"3"}"""))[0].Stats);
        Assert.Null(ScryfallCardText.Faces(Parse("""{"name":"Sol Ring"}"""))[0].Stats);
    }

    [Fact]
    public void PrintingCaption_JoinsSetNumberRarityArtist_SkippingMissingParts()
    {
        Assert.Equal(
            "Commander 2021 · #263 · Uncommon · Mike Bierek",
            ScryfallCardText.PrintingCaption(Parse("""
                {"name":"Sol Ring","set_name":"Commander 2021","collector_number":"263","rarity":"uncommon","artist":"Mike Bierek"}
                """)));
        Assert.Equal("Mythic", ScryfallCardText.PrintingCaption(Parse("""{"name":"X","rarity":"mythic"}""")));
        Assert.Equal(string.Empty, ScryfallCardText.PrintingCaption(Parse("""{"name":"X"}""")));
    }
}
