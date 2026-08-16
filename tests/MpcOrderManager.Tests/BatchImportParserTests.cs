using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public class BatchImportParserTests
{
    [Fact]
    public void ParseText_BareName_DefaultsToQuantityOneAndCardType()
    {
        var result = BatchImportParser.ParseText("Lightning Bolt");

        var line = Assert.Single(result.Lines);
        Assert.Equal(1, line.Quantity);
        Assert.Equal("Lightning Bolt", line.FrontQuery);
        Assert.Equal("CARD", line.CardType);
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData("4x Lightning Bolt", 4)]
    [InlineData("4X Lightning Bolt", 4)]
    [InlineData("4 Lightning Bolt", 4)]
    public void ParseText_QuantityPrefixVariants_ParseCorrectly(string input, int expectedQuantity)
    {
        var result = BatchImportParser.ParseText(input);

        var line = Assert.Single(result.Lines);
        Assert.Equal(expectedQuantity, line.Quantity);
        Assert.Equal("Lightning Bolt", line.FrontQuery);
    }

    [Fact]
    public void ParseText_MalformedQuantityToken_TreatedAsPartOfName()
    {
        var result = BatchImportParser.ParseText("4xx Lightning Bolt");

        var line = Assert.Single(result.Lines);
        Assert.Equal(1, line.Quantity);
        Assert.Equal("4xx Lightning Bolt", line.FrontQuery);
    }

    [Theory]
    [InlineData("token:Soldier", "TOKEN", "Soldier")]
    [InlineData("cardback:Classic", "CARDBACK", "Classic")]
    [InlineData("card:Lightning Bolt", "CARD", "Lightning Bolt")]
    public void ParseText_TypePrefix_SetsCardType(string input, string expectedType, string expectedQuery)
    {
        var result = BatchImportParser.ParseText(input);

        var line = Assert.Single(result.Lines);
        Assert.Equal(expectedType, line.CardType);
        Assert.Equal(expectedQuery, line.FrontQuery);
    }

    [Fact]
    public void ParseText_QuantityAndTypePrefixCombined()
    {
        var result = BatchImportParser.ParseText("3x token:Soldier");

        var line = Assert.Single(result.Lines);
        Assert.Equal(3, line.Quantity);
        Assert.Equal("TOKEN", line.CardType);
        Assert.Equal("Soldier", line.FrontQuery);
    }

    [Fact]
    public void ParseText_BlankLines_SkippedSilently()
    {
        var result = BatchImportParser.ParseText("Lightning Bolt\n\n   \nIsland");

        Assert.Equal(2, result.Lines.Count);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void ParseText_WhitespaceOnlyLine_SkippedSilently()
    {
        var result = BatchImportParser.ParseText("   \t  ");

        Assert.Empty(result.Lines);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void ParseText_ExceedsProjectMaxSize_DropsRemainderWithOneWarning()
    {
        var lines = string.Join('\n', Enumerable.Repeat("Island", 620).Select((name, i) => $"{name}"));
        var result = BatchImportParser.ParseText(lines);

        Assert.Equal(BracketCalculator.ProjectMaxSize, result.Lines.Sum(l => l.Quantity));
        Assert.Single(result.Warnings);
        Assert.Contains("project maximum", result.Warnings[0]);
    }

    [Fact]
    public void ParseText_SourceLineNumbers_AreOneBasedAndAccurate()
    {
        var result = BatchImportParser.ParseText("Lightning Bolt\n\nIsland");

        Assert.Equal(1, result.Lines[0].SourceLineNumber);
        Assert.Equal(3, result.Lines[1].SourceLineNumber);
    }

    [Fact]
    public void ParseCsv_SampleRows_ParseCorrectly()
    {
        var result = BatchImportParser.ParseCsv("2,island,,,\n3,goblin,,,");

        Assert.Equal(2, result.Lines.Count);
        Assert.Equal(2, result.Lines[0].Quantity);
        Assert.Equal("island", result.Lines[0].FrontQuery);
        Assert.Null(result.Lines[0].FrontId);
        Assert.Equal(3, result.Lines[1].Quantity);
        Assert.Equal("goblin", result.Lines[1].FrontQuery);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void ParseCsv_HeaderRow_DetectedAndSkipped()
    {
        var result = BatchImportParser.ParseCsv("Quantity,Front Query,Front Image ID,Back Query,Back Image ID\n2,island,,,");

        var line = Assert.Single(result.Lines);
        Assert.Equal("island", line.FrontQuery);
    }

    [Fact]
    public void ParseCsv_BlankQuantity_DefaultsToOne()
    {
        var result = BatchImportParser.ParseCsv(",island,,,");

        var line = Assert.Single(result.Lines);
        Assert.Equal(1, line.Quantity);
    }

    [Fact]
    public void ParseCsv_NonNumericQuantity_WarnsAndSkipsRow()
    {
        var result = BatchImportParser.ParseCsv("abc,island,,,");

        Assert.Empty(result.Lines);
        Assert.Single(result.Warnings);
        Assert.Contains("invalid quantity", result.Warnings[0]);
    }

    [Fact]
    public void ParseCsv_FrontImageIdPresent_SkipsSearchForFront()
    {
        var result = BatchImportParser.ParseCsv("1,island,abc123,,");

        var line = Assert.Single(result.Lines);
        Assert.Equal("abc123", line.FrontId);
    }

    [Fact]
    public void ParseCsv_BackQueryAndBackId_ParseIntoLine()
    {
        var result = BatchImportParser.ParseCsv("1,island,,forest,back123");

        var line = Assert.Single(result.Lines);
        Assert.Equal("forest", line.BackQuery);
        Assert.Equal("back123", line.BackId);
    }

    [Fact]
    public void ParseCsv_WrongColumnCount_WarnsAndSkipsOnlyThatRow()
    {
        var result = BatchImportParser.ParseCsv("2,island,,,\n1,goblin,extra,,,,\n3,plains,,,");

        Assert.Equal(2, result.Lines.Count);
        Assert.Single(result.Warnings);
        Assert.Contains("expected 5 columns", result.Warnings[0]);
    }

    [Fact]
    public void ParseCsv_BlankFrontQueryAndFrontId_WarnsAndSkips()
    {
        var result = BatchImportParser.ParseCsv(",,,,");

        Assert.Empty(result.Lines);
        Assert.Single(result.Warnings);
        Assert.Contains("no front query", result.Warnings[0]);
    }

    [Fact]
    public void ParseCsv_QuotedFieldWithComma_ParsesAsSingleField()
    {
        var result = BatchImportParser.ParseCsv("1,\"Lightning, the Bolt\",,,");

        var line = Assert.Single(result.Lines);
        Assert.Equal("Lightning, the Bolt", line.FrontQuery);
    }

    [Fact]
    public void ParseCsv_ExceedsProjectMaxSize_DropsRemainderWithOneWarning()
    {
        var rows = string.Join('\n', Enumerable.Range(0, 620).Select(i => $"1,card{i},,,"));
        var result = BatchImportParser.ParseCsv(rows);

        Assert.Equal(BracketCalculator.ProjectMaxSize, result.Lines.Sum(l => l.Quantity));
        Assert.Single(result.Warnings);
        Assert.Contains("project maximum", result.Warnings[0]);
    }
}
