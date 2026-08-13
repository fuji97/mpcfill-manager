namespace MpcOrderManager.Models;

/// <summary>
/// A loaded (or merged) order: flat slot list + the global cardback + print details.
/// Slot position in <see cref="Slots"/> IS the slot index, so reindexing is implicit.
/// </summary>
public sealed class MpcOrder
{
    public List<CardSlot> Slots { get; init; } = [];

    /// <summary>Global &lt;cardback&gt; — used by every slot without a custom back.</summary>
    public string? CardbackId { get; set; }

    public OrderDetails Details { get; init; } = new();

    /// <summary>Files this order was built from (one entry unless merged).</summary>
    public List<string> SourceFiles { get; init; } = [];

    public int Quantity => Slots.Count;
}
