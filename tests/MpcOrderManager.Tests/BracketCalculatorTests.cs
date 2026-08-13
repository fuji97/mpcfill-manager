using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public class BracketCalculatorTests
{
    // Every quantity -> bracket pairing observed in the 12 real order files.
    [Theory]
    [InlineData(8, 18)]
    [InlineData(23, 36)]
    [InlineData(30, 36)]
    [InlineData(44, 55)]
    [InlineData(48, 55)]
    [InlineData(100, 108)]
    [InlineData(102, 108)]
    [InlineData(107, 108)]
    [InlineData(131, 144)]
    public void ForQuantity_MatchesRealOrders(int quantity, int expected) =>
        Assert.Equal(expected, BracketCalculator.ForQuantity(quantity));

    [Theory]
    [InlineData(1, 18)]
    [InlineData(18, 18)]   // exact bracket boundary stays put
    [InlineData(19, 36)]   // one over rolls to the next
    [InlineData(612, 612)]
    public void ForQuantity_HandlesBoundaries(int quantity, int expected) =>
        Assert.Equal(expected, BracketCalculator.ForQuantity(quantity));

    [Fact]
    public void ForQuantity_ClampsAboveMaxProjectSize()
    {
        Assert.Equal(612, BracketCalculator.ForQuantity(1000));
        Assert.True(BracketCalculator.ExceedsMaxSize(1000));
        Assert.False(BracketCalculator.ExceedsMaxSize(612));
    }

    [Fact]
    public void Brackets_AreAscending() =>
        Assert.Equal(BracketCalculator.Brackets.OrderBy(b => b), BracketCalculator.Brackets);
}
