using MpcOrderManager.Models;
using Xunit;

namespace MpcOrderManager.Tests;

public class CardSlotTests
{
    [Theory]
    [InlineData("0AFA0E33-4804-4B00-B625-C2D6B61090FC", "0afa0e33-4804-4b00-b625-c2d6b61090fc")]
    [InlineData("{0afa0e33-4804-4b00-b625-c2d6b61090fc}", "0afa0e33-4804-4b00-b625-c2d6b61090fc")]
    [InlineData("0afa0e3348044b00b625c2d6b61090fc", "0afa0e33-4804-4b00-b625-c2d6b61090fc")]
    [InlineData("not-a-guid", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ScryfallId_NormalisesToLowerCaseGuid_OrNull(string? assigned, string? expected)
    {
        var slot = new CardSlot { FrontId = "x", FrontName = "x", ScryfallId = assigned };

        Assert.Equal(expected, slot.ScryfallId);
    }

    [Fact]
    public void CloneAndCopyFrom_CarryEveryField()
    {
        var src = new CardSlot
        {
            FrontId = "f", FrontName = "fn", FrontQuery = "fq", BackId = "b", BackName = "bn", BackQuery = "bq",
            CustomBackImagePath = "cb", CustomBackName = "cbn", SourceFile = "g", CustomFrontImagePath = "cf",
            CustomFrontName = "cfn", ScryfallId = "0afa0e33-4804-4b00-b625-c2d6b61090fc",
        };
        var clone = src.Clone();
        Assert.True(clone.HasSameContent(src));

        clone.ScryfallId = "1afa0e33-4804-4b00-b625-c2d6b61090fc";
        Assert.False(clone.HasSameContent(src));

        clone.CopyFrom(src);
        Assert.True(clone.HasSameContent(src));
    }
}
