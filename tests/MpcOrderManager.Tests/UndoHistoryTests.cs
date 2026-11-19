using MpcOrderManager.Models;
using Xunit;

namespace MpcOrderManager.Tests;

public class UndoHistoryTests
{
    [Fact]
    public void UndoThenRedo_WalkTheRecordedStates()
    {
        var h = new UndoHistory<string>(10);
        h.Record("s0");
        h.Record("s1");

        Assert.Equal("s1", h.Undo("s2"));
        Assert.Equal("s0", h.Undo("s1"));
        Assert.Equal("s1", h.Redo("s0"));
    }

    [Fact]
    public void Record_AfterUndo_ClearsRedo()
    {
        var h = new UndoHistory<string>(10);
        h.Record("s0");
        h.Undo("s1");
        Assert.True(h.CanRedo);

        h.Record("s0");

        Assert.False(h.CanRedo);
    }

    [Fact]
    public void Capacity_DropsTheOldestStep()
    {
        var h = new UndoHistory<string>(2);
        h.Record("a");
        h.Record("b");
        h.Record("c");

        Assert.Equal("c", h.Undo("d"));
        Assert.Equal("b", h.Undo("c"));
        Assert.Null(h.Undo("b"));
    }

    [Fact]
    public void Undo_OnEmptyHistory_ReturnsNullAndLeavesNoRedo()
    {
        var h = new UndoHistory<string>(2);

        Assert.Null(h.Undo("x"));
        Assert.False(h.CanRedo);
    }
}
