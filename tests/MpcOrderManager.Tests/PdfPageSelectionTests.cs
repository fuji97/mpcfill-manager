using MpcOrderManager.Autofill;
using Xunit;

namespace MpcOrderManager.Tests;

public sealed class PdfPageSelectionTests
{
    [Fact]
    public void AlternatedPagesKeepOneBasedNumbersAndSheetPairs()
    {
        Assert.Equal<PrintPdfPage>(
            [new(1, 1, false), new(2, 1, true), new(3, 2, false), new(4, 2, true)],
            PdfPageSelection.GetPages(10, new PrintPdfOptions()));
    }

    [Fact]
    public void AtEndReversesBackPagesButKeepsTheirPhysicalSheetNumbers()
    {
        Assert.Equal<PrintPdfPage>(
            [new(1, 1, false), new(2, 2, false), new(3, 2, true), new(4, 1, true)],
            PdfPageSelection.GetPages(9, new PrintPdfOptions(PdfExportType.Silhouette,
                Backs: PdfBackPlacement.AtEnd, ReverseBackOrder: true)));
    }

    [Fact]
    public void FrontOnlyCutTestDoesNotUseOrderQuantityForPageCount()
    {
        Assert.Equal(new PrintPdfPage(1, 1, false), Assert.Single(PdfPageSelection.GetPages(80,
            new PrintPdfOptions(PdfExportType.Silhouette, Backs: PdfBackPlacement.None, TestSheet: true))));
    }

    [Fact]
    public void ParsesInclusiveRangesAndRemovesOverlaps()
    {
        Assert.True(PdfPageSelection.TryParse(" 5, 1–3, 3 - 4, 2 ", 6, out var pages));
        Assert.Equal([1, 2, 3, 4, 5], pages);
    }

    [Fact]
    public void BlankInputHasNoSelection()
    {
        Assert.True(PdfPageSelection.TryParse("  \t", 6, out var pages));
        Assert.Empty(pages);
    }

    [Theory]
    [InlineData("1,0")]
    [InlineData("1,7")]
    [InlineData("1-7")]
    [InlineData("4-2")]
    [InlineData("1,,2")]
    [InlineData("1-2-3")]
    [InlineData("1,")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("2147483648")]
    public void RejectsInvalidSelectionWithoutReturningPartialPages(string text)
    {
        Assert.False(PdfPageSelection.TryParse(text, 6, out var pages));
        Assert.Empty(pages);
    }

    [Theory]
    [InlineData(PdfBackPlacement.Alternated, 2, 3)]
    [InlineData(PdfBackPlacement.AtEnd, 4, 2)]
    public void FindsEachMissingDuplexSideBySheet(PdfBackPlacement placement, int backOfFirst, int frontOfSecond)
    {
        var pages = PdfPageSelection.GetPages(10, new PrintPdfOptions(Backs: placement, ReverseBackOrder: true));

        Assert.Equal(new[] { backOfFirst, frontOfSecond }.Order(),
            PdfPageSelection.MissingDuplexPages(pages, new HashSet<int> { 1, placement == PdfBackPlacement.AtEnd ? 3 : 4 }));
        Assert.Empty(PdfPageSelection.MissingDuplexPages(pages, new HashSet<int> { 1, backOfFirst }));
    }
}
