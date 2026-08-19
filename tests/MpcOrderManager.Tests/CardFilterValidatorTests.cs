using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public sealed class CardFilterValidatorTests
{
    private static readonly MpcCardInfo Matching = new()
    {
        Identifier = "id", CardType = "CARD", Dpi = 600, Size = 10 * 1024 * 1024,
        Language = "EN", SourceId = 7, Tags = ["Borderless", "Modern"],
    };

    [Fact]
    public void DefaultFilters_AcceptCardAtBoundaries()
    {
        var info = Matching with { Dpi = 0, Size = 30 * 1024 * 1024 };
        Assert.Empty(CardFilterValidator.GetViolations(info, SearchFilters.Default));
    }

    [Fact]
    public void EveryConfiguredRule_ReportsItsViolation()
    {
        var filters = new SearchFilters
        {
            AllowedCardTypes = ["TOKEN"], MinimumDpi = 700, MaximumDpi = 800, MaximumSize = 5,
            Languages = ["IT"], ActiveSourcePks = [3], IncludesTags = ["Foil"], ExcludesTags = ["Modern"],
        };

        var violations = CardFilterValidator.GetViolations(Matching, filters);

        Assert.Equal(7, violations.Count);
        Assert.Contains(violations, reason => reason.Contains("type", StringComparison.Ordinal));
        Assert.Contains(violations, reason => reason.Contains("DPI", StringComparison.Ordinal));
        Assert.Contains(violations, reason => reason.Contains("size", StringComparison.Ordinal));
        Assert.Contains(violations, reason => reason.Contains("language", StringComparison.Ordinal));
        Assert.Contains(violations, reason => reason.Contains("source", StringComparison.Ordinal));
        Assert.Contains(violations, reason => reason.Contains("included", StringComparison.Ordinal));
        Assert.Contains(violations, reason => reason.Contains("excluded", StringComparison.Ordinal));
    }

    [Fact]
    public void EmptySelectedSources_RejectsEverySource()
    {
        var violations = CardFilterValidator.GetViolations(Matching, new SearchFilters { ActiveSourcePks = [] });
        Assert.Contains(violations, reason => reason.Contains("source", StringComparison.Ordinal));
    }
}
