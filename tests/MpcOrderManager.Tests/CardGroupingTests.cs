using MpcOrderManager.Models;
using Xunit;

namespace MpcOrderManager.Tests;

public class CardGroupingTests
{
    [Fact]
    public void GroupPreservingOrder_PreservesFirstSeenGroupOrderAndInternalItemOrder()
    {
        var items = new[] { "b1", "a1", "b2", "c1", "a2", "b3" };

        var groups = CardGrouping.GroupPreservingOrder(items, s => s[..1]);

        Assert.Equal(["b", "a", "c"], groups.Select(g => g.Key));
        Assert.Equal(["b1", "b2", "b3"], groups[0].Items);
        Assert.Equal(["a1", "a2"], groups[1].Items);
        Assert.Equal(["c1"], groups[2].Items);
    }

    [Fact]
    public void GroupPreservingOrder_EmptyInput_ProducesNoGroups() =>
        Assert.Empty(CardGrouping.GroupPreservingOrder(Array.Empty<string>(), s => s));

    [Fact]
    public void GroupPreservingOrder_AllSameKey_ProducesOneGroupWithAllItems()
    {
        var items = new[] { "x1", "x2", "x3" };

        var groups = CardGrouping.GroupPreservingOrder(items, _ => "same");

        var group = Assert.Single(groups);
        Assert.Equal("same", group.Key);
        Assert.Equal(items, group.Items);
    }
}
