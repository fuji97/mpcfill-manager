using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public sealed class TagSelectionTreeTests
{
    [Fact]
    public void Build_RestoresSelectionsAtEveryHierarchyLevel()
    {
        TagOption[] catalogue =
        [
            new("Treatment",
            [
                new("Borderless", []),
                new("Frame",
                [
                    new("Extended Art", []),
                ]),
            ]),
        ];

        var result = TagSelectionTree.Build(catalogue, ["Borderless", "Extended Art"]);

        Assert.False(result[0].IsSelected);
        Assert.True(result[0].Children[0].IsSelected);
        Assert.False(result[0].Children[1].IsSelected);
        Assert.True(result[0].Children[1].Children[0].IsSelected);
    }

    [Fact]
    public void Build_PreservesSavedTagMissingFromCurrentCatalogue()
    {
        var result = TagSelectionTree.Build([], ["Retired tag"]);

        var tag = Assert.Single(result);
        Assert.Equal("Retired tag", tag.Name);
        Assert.True(tag.IsSelected);
    }
}
