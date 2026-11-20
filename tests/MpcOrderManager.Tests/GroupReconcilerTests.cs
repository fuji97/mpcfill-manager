using System.Collections.Specialized;
using MpcOrderManager.Models;
using Xunit;

namespace MpcOrderManager.Tests;

public class GroupReconcilerTests
{
    private sealed record Card(string Group, string Name);

    private sealed class Group(string key)
    {
        public string Key { get; } = key;
        public bool IsExpanded { get; set; } = true;
        public IReadOnlyList<Card> Cards { get; set; } = [];
    }

    private static GroupReconciler<Card, Group> NewReconciler() =>
        new(c => c.Group, k => new Group(k), (g, cards) => g.Cards = cards);

    private static void Rebuild(
        GroupReconciler<Card, Group> reconciler, List<string> order, Card[] all, Card[]? visible = null, string[]? keepEmpty = null) =>
        reconciler.Rebuild(all, visible ?? all, keepEmpty ?? [], order);

    [Fact]
    public void Rebuild_GroupHiddenByFilter_KeepsItsStateWhenShownAgain()
    {
        var reconciler = NewReconciler();
        List<string> order = [];
        Card[] all = [new("a", "a1"), new("b", "b1")];
        Rebuild(reconciler, order, all);
        var b = reconciler.Groups[1];
        b.IsExpanded = false;

        Rebuild(reconciler, order, all, visible: [all[0]]);
        Assert.Single(reconciler.Groups);

        Rebuild(reconciler, order, all);
        Assert.Same(b, reconciler.Groups[1]);
        Assert.False(b.IsExpanded);
    }

    [Fact]
    public void Rebuild_NewGroup_IsAddedAtTheEndWithoutTouchingExistingGroups()
    {
        var reconciler = NewReconciler();
        List<string> order = [];
        Rebuild(reconciler, order, [new("a", "a1"), new("b", "b1")]);
        var a = reconciler.Groups[0];
        var b = reconciler.Groups[1];
        var events = new List<NotifyCollectionChangedEventArgs>();
        reconciler.Groups.CollectionChanged += (_, e) => events.Add(e);

        Rebuild(reconciler, order, [new("a", "a1"), new("b", "b1"), new("c", "c1")]);

        var added = Assert.Single(events);
        Assert.Equal(NotifyCollectionChangedAction.Add, added.Action);
        Assert.Equal(2, added.NewStartingIndex);
        Assert.Same(a, reconciler.Groups[0]);
        Assert.Same(b, reconciler.Groups[1]);
    }

    [Fact]
    public void Rebuild_KeptEmptyGroup_IsShownAndBecomesTheGroupThatReceivesCards()
    {
        var reconciler = NewReconciler();
        List<string> order = [];
        Rebuild(reconciler, order, [new("a", "a1")], keepEmpty: ["c"]);
        Assert.Equal(["a", "c"], reconciler.Groups.Select(g => g.Key));
        var c = reconciler.Groups[1];
        Assert.Empty(c.Cards);

        Rebuild(reconciler, order, [new("a", "a1"), new("c", "c1"), new("c", "c2")]);

        Assert.Same(c, reconciler.Groups[1]);
        Assert.Equal(2, c.Cards.Count);
        Assert.Equal(["a", "c"], order);
    }

    [Fact]
    public void Rename_KeepsTheGroupObjectUnderTheNewKey()
    {
        var reconciler = NewReconciler();
        List<string> order = [];
        Rebuild(reconciler, order, [new("a", "a1"), new("b", "b1")]);
        var b = reconciler.Groups[1];
        b.IsExpanded = false;

        reconciler.Rename("b", "z");
        order[order.IndexOf("b")] = "z";
        Rebuild(reconciler, order, [new("a", "a1"), new("z", "z1")]);

        Assert.Same(b, reconciler.Groups[1]);
        Assert.False(b.IsExpanded);
        Assert.False(reconciler.TryGet("b", out _));
    }

    [Fact]
    public void Rebuild_GroupWithNoCardsLeft_IsForgotten()
    {
        var reconciler = NewReconciler();
        List<string> order = [];
        Rebuild(reconciler, order, [new("a", "a1"), new("b", "b1")]);
        var b = reconciler.Groups[1];
        b.IsExpanded = false;

        Rebuild(reconciler, order, [new("a", "a1")]);
        Assert.False(reconciler.TryGet("b", out _));

        Rebuild(reconciler, order, [new("a", "a1"), new("b", "b2")]);
        Assert.NotSame(b, reconciler.Groups[1]);
        Assert.True(reconciler.Groups[1].IsExpanded);
    }
}
