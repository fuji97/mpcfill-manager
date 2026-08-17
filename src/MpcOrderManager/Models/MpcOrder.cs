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

    /// <summary>
    /// Absolute path to a user-supplied image replacing the global default back, or null when
    /// the back comes from Google Drive (<see cref="CardbackId"/>). Mirrors
    /// <see cref="CardSlot.CustomFrontImagePath"/> but at order level, since the global back is
    /// order-wide, not per-slot. <see cref="CardbackId"/> still holds the placeholder id even
    /// when this is set, exactly like <see cref="CardSlot.FrontId"/> stays populated for a
    /// custom front image.
    /// </summary>
    public string? CustomCardbackImagePath { get; set; }

    /// <summary>Display name of the placeholder card this custom back "pretends to be".</summary>
    public string? CardbackName { get; set; }

    /// <summary>Search query for the placeholder, mirroring <see cref="CardSlot.FrontQuery"/>.</summary>
    public string? CardbackQuery { get; set; }

    public bool HasCustomCardback => !string.IsNullOrWhiteSpace(CustomCardbackImagePath);

    public OrderDetails Details { get; init; } = new();

    /// <summary>Files this order was built from (one entry unless merged).</summary>
    public List<string> SourceFiles { get; init; } = [];

    public int Quantity => Slots.Count;

    /// <summary>
    /// Points the global back at a local file and, together, the placeholder identity it
    /// "pretends to be". Mirrors <see cref="CardSlot.ApplyCustomImage"/>; kept UI-free so it can
    /// be unit-tested directly.
    /// </summary>
    public void ApplyCustomCardback(string path, string placeholderId, string? placeholderName, string? placeholderQuery)
    {
        ApplyCustomCardback(new CustomImagePlaceholder(path, placeholderId, placeholderName, placeholderQuery));
    }

    /// <summary>Applies a local global cardback and its required placeholder identity.</summary>
    public void ApplyCustomCardback(CustomImagePlaceholder placeholder)
    {
        ArgumentNullException.ThrowIfNull(placeholder);
        CustomCardbackImagePath = placeholder.Path;
        CardbackId = placeholder.Id;
        CardbackName = placeholder.DisplayName;
        CardbackQuery = placeholder.Query;
    }
}
