using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public class MpcCardInfoTests
{
    [Theory]
    [InlineData("Sol Ring (Dom)", "png", "Sol Ring (Dom).png")]
    [InlineData("Sol Ring (Dom).png", "png", "Sol Ring (Dom).png")]
    [InlineData("Sol Ring", null, "Sol Ring")]
    [InlineData("  ", "png", null)]
    public void OrderName_CombinesNameAndExtension(string name, string? extension, string? expected)
    {
        var info = new MpcCardInfo { Name = name, Extension = extension };

        Assert.Equal(expected, info.OrderName);
    }
}
