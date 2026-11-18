namespace MpcOrderManager.Models;

/// <summary>
/// A loaded (or merged) order: flat slot list + backs + print details.
/// Slot position in <see cref="Slots"/> IS the slot index, so reindexing is implicit.
/// </summary>
/// <remarks>
/// Order XML has one global &lt;cardback&gt; (the fields below); the app gives every group its
/// own back in <see cref="GroupBacks"/>. <see cref="WithResolvedBacks"/> turns the latter into the
/// former for exporters, which only understand a global back plus per-card overrides.
/// </remarks>
public sealed class MpcOrder
{
    public List<CardSlot> Slots { get; init; } = [];

    /// <summary>Global &lt;cardback&gt; — used by every slot without a custom back or group back.</summary>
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

    /// <summary>
    /// Back of each group, keyed by <see cref="CardSlot.SourceFile"/>. A card prints its card back
    /// override if it has one, else its group's back; a group missing here falls back to the
    /// global back. Never materialised into <see cref="CardSlot.BackId"/>.
    /// </summary>
    public Dictionary<string, CardBack> GroupBacks { get; init; } = new(StringComparer.Ordinal);

    public CardBack GlobalBack => new(CardbackId, CardbackName, CardbackQuery, CustomCardbackImagePath);

    public CardBack GroupBack(string group) => GroupBacks.TryGetValue(group, out var back) ? back : GlobalBack;

    public CardBack EffectiveBack(CardSlot slot) => slot.BackOverride ?? GroupBack(slot.SourceFile);

    /// <summary>
    /// The export view: without group backs, this order itself; otherwise a copy with cloned slots
    /// and no group backs, whose global back is the one most cards print with (on a tie, the one
    /// whose first card comes first, i.e. the earliest group) and whose cards carry an explicit
    /// override exactly when their back differs from it.
    /// </summary>
    public MpcOrder WithResolvedBacks()
    {
        if (GroupBacks.Count == 0) return this;

        var effective = Slots.Select(EffectiveBack).ToList();
        var global = effective
            .Select((back, index) => (back, index))
            .GroupBy(x => x.back.Key, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.First().index)
            .Select(g => g.First().back)
            .FirstOrDefault() ?? CardBack.None;

        var resolved = new MpcOrder
        {
            CardbackId = global.Id,
            CardbackName = global.Name,
            CardbackQuery = global.Query,
            CustomCardbackImagePath = global.CustomImagePath,
            Details = Details,
            SourceFiles = [.. SourceFiles],
        };
        for (var i = 0; i < Slots.Count; i++)
        {
            var slot = Slots[i].Clone();
            if (effective[i].IsSameAs(global))
            {
                slot.ClearBackOverride();
            }
            else if (!slot.HasBackOverride)
            {
                // shortcut: an empty group back can't be an override, so such cards print the
                // global back (as backless orders always did); upgrade if "no back" must export.
                slot.SetBackOverride(effective[i]);
            }

            resolved.Slots.Add(slot);
        }

        return resolved;
    }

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
