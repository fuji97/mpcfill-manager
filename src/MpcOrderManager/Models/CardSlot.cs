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

    /// <summary>
    /// Card back override (Drive id, or the placeholder id of <see cref="CustomBackImagePath"/>),
    /// or null when this slot prints its group's back. A group back is never copied in here.
    /// </summary>
    public string? BackId { get; set; }
    public string? BackName { get; set; }
    public string? BackQuery { get; set; }

    /// <summary>Local image replacing this slot's back, independent of any Drive identity.</summary>
    public string? CustomBackImagePath { get; set; }

    /// <summary>Optional user-facing/exported name for <see cref="CustomBackImagePath"/>.</summary>
    public string? CustomBackName { get; set; }

    /// <summary>
    /// Group this slot belongs to — the file it was loaded from, or a user-chosen name for a
    /// manually created group. Mutable (not init-only) so <see cref="MainViewModel"/> can rename a
    /// group by rewriting it on every slot in that group; see RenameGroup.
    /// </summary>
    public string SourceFile { get; set; } = string.Empty;

    /// <summary>
    /// Absolute path to a user-supplied image replacing the front face, or null when the
    /// front comes from Google Drive. The file is copied into the exported package's
    /// <c>cards/</c> folder and the entry is written with
    /// <c>&lt;sourceType&gt;Local File&lt;/sourceType&gt;</c>, so the desktop tool uses it
    /// verbatim instead of trying to download <see cref="FrontId"/>.
    /// </summary>
    public string? CustomFrontImagePath { get; set; }

    /// <summary>Optional user-facing/exported name for <see cref="CustomFrontImagePath"/>.</summary>
    public string? CustomFrontName { get; set; }

    /// <summary>
    /// Scryfall binding: the Scryfall printing id (lower-case GUID) this card is, or null when
    /// unbound. Persisted only in <c>.mpcproj</c>, never in order XML. The setter normalises any
    /// GUID form to lower-case "D" and stores null for anything that is not a GUID.
    /// </summary>
    public string? ScryfallId
    {
        get;
        set => field = Guid.TryParse(value, out var id) ? id.ToString("D") : null;
    }

    public bool HasCustomBack => !string.IsNullOrWhiteSpace(BackId);

    public bool HasCustomBackImage => !string.IsNullOrWhiteSpace(CustomBackImagePath);

    public bool HasBackOverride => HasCustomBack || HasCustomBackImage;

    public bool HasCustomFrontImage => !string.IsNullOrWhiteSpace(CustomFrontImagePath);

    /// <summary>The card back override as a <see cref="CardBack"/>, or null when the slot has none.</summary>
    public CardBack? BackOverride => HasBackOverride
        ? new CardBack(BackId, BackName, BackQuery, CustomBackImagePath)
        : null;

    /// <summary>Overrides this slot's back. An empty <paramref name="back"/> clears the override.</summary>
    public void SetBackOverride(CardBack back)
    {
        BackId = string.IsNullOrWhiteSpace(back.Id) ? null : back.Id;
        BackName = back.Name ?? BackId;
        BackQuery = back.Query;
        CustomBackImagePath = back.CustomImagePath;
        CustomBackName = null;
    }

    public void ClearBackOverride() => SetBackOverride(CardBack.None);

    /// <summary>
    /// False for a placeholder-free custom front (ADR 0002): its identity is its Scryfall binding,
    /// so Drive-id paths (thumbnails, metadata lookup, dead-link checks) must skip it.
    /// </summary>
    public bool HasFrontDriveId => !string.IsNullOrWhiteSpace(FrontId);

    /// <summary>
    /// Points the front at a local file and, together, the placeholder identity it "pretends to
    /// be" — the id/name/query shown elsewhere in the app (search metadata, exported file name,
    /// what the slot reverts to if the custom image is later cleared). Kept UI-free so it can be
    /// unit-tested directly; <see cref="ViewModels.CardSlotViewModel.SetCustomImageWithPlaceholder"/>
    /// is the WinUI-facing wrapper that also handles notification/reload side effects.
    /// </summary>
    public void ApplyCustomImage(string path, string placeholderId, string? placeholderName, string? placeholderQuery)
    {
        ApplyCustomImage(new CustomImagePlaceholder(path, placeholderId, placeholderName, placeholderQuery));
    }

    /// <summary>Applies a local front image and its required placeholder identity.</summary>
    public void ApplyCustomImage(CustomImagePlaceholder placeholder)
    {
        ArgumentNullException.ThrowIfNull(placeholder);
        CustomFrontImagePath = placeholder.Path;
        FrontId = placeholder.Id;
        FrontName = placeholder.DisplayName;
        FrontQuery = placeholder.Query;
    }

    /// <summary>
    /// Points the front at a downloaded Scryfall image with no placeholder: the Scryfall binding
    /// is its identity (ADR 0002). Exports as a Local File named "&lt;card name&gt;.png".
    /// </summary>
    public void ApplyScryfallImage(string path, string scryfallId, string cardName)
    {
        CustomFrontImagePath = path;
        FrontId = string.Empty;
        FrontName = CustomFrontName = cardName + ".png";
        FrontQuery = null;
        ScryfallId = scryfallId;
    }

    public CardSlot Clone()
    {
        var copy = new CardSlot { FrontId = FrontId, FrontName = FrontName };
        copy.CopyFrom(this);
        return copy;
    }

    /// <summary>Overwrites every field with <paramref name="source"/>'s (undo/redo restores a slot in place).</summary>
    public void CopyFrom(CardSlot source)
    {
        FrontId = source.FrontId;
        FrontName = source.FrontName;
        FrontQuery = source.FrontQuery;
        BackId = source.BackId;
        BackName = source.BackName;
        BackQuery = source.BackQuery;
        CustomBackImagePath = source.CustomBackImagePath;
        CustomBackName = source.CustomBackName;
        SourceFile = source.SourceFile;
        CustomFrontImagePath = source.CustomFrontImagePath;
        CustomFrontName = source.CustomFrontName;
        ScryfallId = source.ScryfallId;
    }

    // Keep in sync with CopyFrom.
    public bool HasSameContent(CardSlot other) =>
        FrontId == other.FrontId && FrontName == other.FrontName && FrontQuery == other.FrontQuery
        && BackId == other.BackId && BackName == other.BackName && BackQuery == other.BackQuery
        && CustomBackImagePath == other.CustomBackImagePath && CustomBackName == other.CustomBackName
        && SourceFile == other.SourceFile && CustomFrontImagePath == other.CustomFrontImagePath
        && CustomFrontName == other.CustomFrontName && ScryfallId == other.ScryfallId;
}
