namespace MpcOrderManager.Models;

/// <summary>
/// One physical card in the order — the flattened unit the whole app works with.
/// The XML groups cards by image (one entry can own several slots via "34,35,36");
/// we expand that on load and regroup on save so deletion and reindexing stay trivial.
/// </summary>
public sealed class CardSlot
{
    public required string FrontId { get; init; }
    public required string FrontName { get; init; }
    public string? FrontQuery { get; init; }

    /// <summary>Custom back image, or null when this slot uses the order's global cardback.</summary>
    public string? BackId { get; set; }
    public string? BackName { get; set; }
    public string? BackQuery { get; set; }

    /// <summary>File this slot was loaded from, shown as a badge in the grid.</summary>
    public string SourceFile { get; init; } = string.Empty;

    public bool HasCustomBack => !string.IsNullOrWhiteSpace(BackId);

    public CardSlot Clone() => new()
    {
        FrontId = FrontId,
        FrontName = FrontName,
        FrontQuery = FrontQuery,
        BackId = BackId,
        BackName = BackName,
        BackQuery = BackQuery,
        SourceFile = SourceFile,
    };
}
