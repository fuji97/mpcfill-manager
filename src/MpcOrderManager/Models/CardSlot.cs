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

    /// <summary>
    /// Absolute path to a user-supplied image replacing the front face, or null when the
    /// front comes from Google Drive. Set via "Custom image" in the grid's context menu.
    /// The file is copied into the exported package's <c>cards/</c> folder and the entry is
    /// written with <c>&lt;sourceType&gt;Local File&lt;/sourceType&gt;</c>, so the desktop
    /// tool uses it verbatim instead of trying to download <see cref="FrontId"/>.
    /// </summary>
    public string? CustomFrontImagePath { get; set; }

    public bool HasCustomBack => !string.IsNullOrWhiteSpace(BackId);

    public bool HasCustomFrontImage => !string.IsNullOrWhiteSpace(CustomFrontImagePath);

    public CardSlot Clone() => new()
    {
        FrontId = FrontId,
        FrontName = FrontName,
        FrontQuery = FrontQuery,
        BackId = BackId,
        BackName = BackName,
        BackQuery = BackQuery,
        SourceFile = SourceFile,
        CustomFrontImagePath = CustomFrontImagePath,
    };
}
