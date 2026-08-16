using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public class BatchImportUrlResolverTests
{
    [Theory]
    [InlineData("https://drive.google.com/file/d/1AbCdEfGhIjKlMnOpQr/view?usp=sharing", "1AbCdEfGhIjKlMnOpQr")]
    [InlineData("https://drive.google.com/uc?id=1AbCdEfGhIjKlMnOpQr&export=download", "1AbCdEfGhIjKlMnOpQr")]
    [InlineData("https://drive.google.com/open?id=1AbCdEfGhIjKlMnOpQr", "1AbCdEfGhIjKlMnOpQr")]
    public void TryExtractFileId_RecognisedShareLinkForms_ExtractsId(string url, string expectedId)
    {
        Assert.Equal(expectedId, BatchImportUrlResolver.TryExtractFileId(url));
    }

    [Theory]
    [InlineData("not a url at all")]
    [InlineData("https://example.com/some/other/page")]
    [InlineData("")]
    public void TryExtractFileId_GarbageOrUnrecognisedUrl_ReturnsNull(string url)
    {
        Assert.Null(BatchImportUrlResolver.TryExtractFileId(url));
    }

    [Theory]
    [InlineData("https://drive.google.com/drive/folders/1AbCdEfGhIjKlMnOpQr")]
    [InlineData("https://drive.google.com/folderview?id=1AbCdEfGhIjKlMnOpQr")]
    public void IsFolderLink_FolderForms_ReturnsTrue(string url)
    {
        Assert.True(BatchImportUrlResolver.IsFolderLink(url));
    }

    [Fact]
    public void IsFolderLink_FileLink_ReturnsFalse()
    {
        Assert.False(BatchImportUrlResolver.IsFolderLink("https://drive.google.com/file/d/1AbCdEfGhIjKlMnOpQr/view"));
    }

    [Fact]
    public void TryExtractFileId_FolderLink_ReturnsNull()
    {
        Assert.Null(BatchImportUrlResolver.TryExtractFileId("https://drive.google.com/drive/folders/1AbCdEfGhIjKlMnOpQr"));
    }
}
