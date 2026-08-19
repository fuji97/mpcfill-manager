namespace MpcOrderManager.Services;

/// <summary>Evaluates the metadata returned by mpcfill.com against the app's shared filter profile.</summary>
public static class CardFilterValidator
{
    /// <summary>Returns all reasons a recognised Drive image is outside <paramref name="filters"/>.</summary>
    public static IReadOnlyList<string> GetViolations(MpcCardInfo info, SearchFilters filters)
    {
        var reasons = new List<string>();
        if (filters.AllowedCardTypes.Count == 0 || !filters.AllowedCardTypes.Contains(info.CardType ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            reasons.Add($"type {info.CardType ?? "unknown"} is not allowed");
        if (info.Dpi is not { } dpi || dpi < filters.MinimumDpi || dpi > filters.MaximumDpi)
            reasons.Add($"DPI is outside {filters.MinimumDpi}–{filters.MaximumDpi}");
        if (info.Size is not { } size || size > filters.MaximumSize * 1024L * 1024L)
            reasons.Add($"file size exceeds {filters.MaximumSize} MB");
        if (filters.Languages.Count > 0 && !filters.Languages.Contains(info.Language ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            reasons.Add("language is not selected");
        if (filters.ActiveSourcePks is not null && (info.SourceId is null || !filters.ActiveSourcePks.Contains(info.SourceId.Value)))
            reasons.Add("source is not selected");

        var tags = info.Tags.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (filters.IncludesTags.Any(tag => !tags.Contains(tag)))
            reasons.Add("does not have every included tag");
        if (filters.ExcludesTags.Any(tags.Contains))
            reasons.Add("has an excluded tag");
        return reasons;
    }
}
