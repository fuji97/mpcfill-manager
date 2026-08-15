namespace MpcOrderManager.Models;

/// <summary>
/// One physical card in the order — the flattened unit the whole app works with.
/// The XML groups cards by image (one entry can own several slots via "34,35,36");
/// we expand that on load and regroup on save so deletion and reindexing stay trivial.
/// </summary>
public sealed class CardSlot
{
    public required string FrontId { get; set; }
    public required string FrontName { get; set; }
    public string? FrontQuery { get; set; }

    /// <summary>Custom back image, or null when this slot uses the order's global cardback.</summary>
    public string? BackId { get; set; }
    public string? BackName { get; set; }
    public string? BackQuery { get; set; }

    /// <summary>
    /// Group this slot belongs to — the file it was loaded from, or a user-chosen name for a
    /// manually created group. Mutable (not init-only) so <see cref="MainViewModel"/> can rename a
    /// group by rewriting it on every slot in that group; see RenameGroup.
    /// </summary>
    public string SourceFile { get; set; } = string.Empty;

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
