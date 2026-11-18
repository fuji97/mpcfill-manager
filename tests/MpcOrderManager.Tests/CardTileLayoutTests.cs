using MpcOrderManager.Models;
using Xunit;

namespace MpcOrderManager.Tests;

public class CardTileLayoutTests
{
    [Fact]
    public void TileWidths_AreTheFiveStepsWithTheOldSizeAsDefault()
    {
        Assert.Equal([120.0, 160.0, 200.0, 250.0, 300.0], CardTileLayout.TileWidths);
        Assert.Equal(200, CardTileLayout.TileWidth(CardTileLayout.DefaultSizeStep));
    }

    [Theory]
    [InlineData(0, 8)]  // 1000 / 124
    [InlineData(1, 6)]  // 1000 / 164
    [InlineData(2, 4)]  // 1000 / 204
    [InlineData(3, 3)]  // 1000 / 254
    [InlineData(4, 3)]  // 1000 / 304
    public void Columns_FitWholeTilesIncludingGutter(int step, int expected) =>
        Assert.Equal(expected, CardTileLayout.Columns(1000, step));

    [Fact]
    public void Columns_ExactFitIncludesTheLastColumn() =>
        Assert.Equal(5, CardTileLayout.Columns(5 * 204, 2));

    [Theory]
    [InlineData(0, 12)] // 1600 / 124
    [InlineData(1, 9)]  // 1600 / 164
    [InlineData(2, 7)]  // 1600 / 204
    [InlineData(3, 6)]  // 1600 / 254
    [InlineData(4, 5)]  // 1600 / 304
    public void Columns_AreCappedAt1600Dip(int step, int expected) =>
        Assert.Equal(expected, CardTileLayout.Columns(5000, step));

    [Theory]
    [InlineData(0.0)]
    [InlineData(50.0)]
    [InlineData(-200.0)]
    public void Columns_NeverDropBelowOne(double width)
    {
        for (var step = 0; step < CardTileLayout.TileWidths.Count; step++)
        {
            Assert.Equal(1, CardTileLayout.Columns(width, step));
        }
    }
}
