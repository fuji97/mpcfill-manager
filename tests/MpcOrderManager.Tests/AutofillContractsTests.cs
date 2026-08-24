using MpcOrderManager.Autofill;
using Xunit;

namespace MpcOrderManager.Tests;

public class AutofillContractsTests
{
    [Theory]
    [InlineData(AutofillTargetSite.MakePlayingCards, true)]
    [InlineData(AutofillTargetSite.PrinterStudio, false)]
    [InlineData(AutofillTargetSite.PrinterStudioUK, false)]
    [InlineData(AutofillTargetSite.PrinterStudioDE, false)]
    [InlineData(AutofillTargetSite.PrinterStudioES, false)]
    [InlineData(AutofillTargetSite.PrinterStudioFR, false)]
    public void TargetDefinitions_ExposeExpectedFoilSupport(AutofillTargetSite target, bool supportsFoil)
    {
        var definition = TargetSites.For(target);

        Assert.Equal(supportsFoil, definition.SupportsFoil);
        Assert.StartsWith("https://", definition.StartingUrl, StringComparison.Ordinal);
        Assert.EndsWith("/products/pro_item_process_flow.aspx", definition.PersonalizeUrl, StringComparison.Ordinal);
        Assert.DoesNotContain("/design/products/", definition.PersonalizeUrl, StringComparison.Ordinal);
    }

    [Fact]
    public void PostProcessing_RejectsDpiOutsideSupportedRange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImagePostProcessingOptions(MaxDpi: 99).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImagePostProcessingOptions(MaxDpi: 1201).Validate());
    }

    [Fact]
    public void PdfOptions_RequireOutputDirectoryAndPositiveCardsPerFile()
    {
        Assert.Throws<ArgumentException>(() => new PdfExportOptions("", CardsPerFile: 1).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfExportOptions("C:\\out", CardsPerFile: 0).Validate());
    }
}
