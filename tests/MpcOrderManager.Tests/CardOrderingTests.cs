using MpcOrderManager.Models;
using Xunit;

namespace MpcOrderManager.Tests;

public class CardOrderingTests
{
    // Name encodes group + position: "a1" is the first card of group "a".
    private static string GroupOf(string card) => card[..1];

    [Fact]
    public void InsertAfter_PlacesEachCopyDirectlyAfterItsOriginal_AcrossGroups()
    {
        string[] cards = ["a1", "a2", "a3", "b1", "b2"];

        var result = CardOrdering.InsertAfter(cards, new Dictionary<string, string>
        {
            ["a1"] = "a1copy",
            ["a3"] = "a3copy",
            ["b2"] = "b2copy",
        });

        Assert.Equal(["a1", "a1copy", "a2", "a3", "a3copy", "b1", "b2", "b2copy"], result);
    }

    [Fact]
    public void InsertAfter_NewCardLandsInTheAnchorsGroupRightAfterIt()
    {
        string[] cards = ["a1", "a2", "b1", "b2", "c1"];

        var result = CardOrdering.InsertAfter(cards, new Dictionary<string, string> { ["b1"] = "bNew" });

        var groupB = CardGrouping.GroupPreservingOrder(result, GroupOf).Single(g => g.Key == "b");
        Assert.Equal(["b1", "bNew", "b2"], groupB.Items);
        Assert.Equal(["a1", "a2", "b1", "bNew", "b2", "c1"], result);
    }

    [Fact]
    public void InsertAfter_UnknownAnchor_LeavesListUnchanged()
    {
        string[] cards = ["a1", "a2"];

        var result = CardOrdering.InsertAfter(cards, new Dictionary<string, string> { ["zz"] = "new" });

        Assert.Equal(cards, result);
    }

    [Fact]
    public void MoveToGroupEnd_KeepsRelativeOrderAndLeavesTargetCardsInPlace()
    {
        string[] cards = ["a1", "a2", "b1", "a3", "b2", "c1", "c2"];

        // Selection order deliberately differs from flat order, and includes a card already in "b".
        var result = CardOrdering.MoveToGroupEnd(cards, ["c2", "b1", "a1", "a3"], GroupOf, "b");

        Assert.Equal(["a2", "b1", "b2", "a1", "a3", "c2", "c1"], result);
    }

    [Fact]
    public void MoveToGroupEnd_EmptyTargetGroup_AppendsMovedCards()
    {
        string[] cards = ["a1", "a2", "b1", "b2"];

        var result = CardOrdering.MoveToGroupEnd(cards, ["b1", "a2"], GroupOf, "n");

        Assert.Equal(["a1", "b2", "a2", "b1"], result);
    }

    [Fact]
    public void MoveToGroupEnd_OnlyCardsAlreadyInTarget_IsANoOp()
    {
        string[] cards = ["a1", "b1", "a2"];

        var result = CardOrdering.MoveToGroupEnd(cards, ["a1", "a2"], GroupOf, "a");

        Assert.Equal(cards, result);
    }
}
