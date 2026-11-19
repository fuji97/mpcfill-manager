using MpcOrderManager.Models;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public sealed class AppSettingsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"MpcOrderManagerTests-{Guid.NewGuid():N}");

    private string SettingsPath => Path.Combine(_directory, "app-settings.json");

    [Fact]
    public void Load_MissingFile_ReturnsDefaultCardSize() =>
        Assert.Equal(2, new AppSettingsStore(SettingsPath).Load().CardSizeStep);

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"cardSizeStep":7}""")]
    [InlineData("""{"cardSizeStep":-1}""")]
    [InlineData("null")]
    public void Load_UnreadableOrOutOfRange_ReturnsDefaultCardSize(string content)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(SettingsPath, content);

        Assert.Equal(2, new AppSettingsStore(SettingsPath).Load().CardSizeStep);
    }

    [Fact]
    public void SaveThenLoad_RoundTripsCardSizeAsCamelCase()
    {
        var store = new AppSettingsStore(SettingsPath);

        store.Save(new AppSettings(CardSizeStep: 4));

        Assert.Equal(4, store.Load().CardSizeStep);
        Assert.Contains("\"cardSizeStep\":4", File.ReadAllText(SettingsPath));
    }

    [Fact]
    public void Load_FileWithoutCardSize_ReturnsDefaultCardSize()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(SettingsPath, "{}");

        Assert.Equal(2, new AppSettingsStore(SettingsPath).Load().CardSizeStep);
    }

    [Fact]
    public void SaveThenLoad_RoundTripsDefaultCardBack()
    {
        var store = new AppSettingsStore(SettingsPath);
        var back = new CardBack("BACK1", "Back One", "back one", @"C:\backs\one.png");

        store.Save(new AppSettings(DefaultCardBack: back));

        Assert.Equal(back, store.Load().DefaultCardBack);
        Assert.Contains("\"defaultCardBack\"", File.ReadAllText(SettingsPath));
    }

    [Fact]
    public void SaveThenLoad_RoundTripsRecentProjects()
    {
        var store = new AppSettingsStore(SettingsPath);

        store.Save(new AppSettings(RecentProjects: [@"C:\a.mpcproj"]));

        Assert.Equal([@"C:\a.mpcproj"], store.Load().RecentProjects);
        Assert.Contains("\"recentProjects\"", File.ReadAllText(SettingsPath));
    }

    [Fact]
    public void Load_FileWithoutRecentProjects_ReturnsNull()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(SettingsPath, "{}");

        Assert.Null(new AppSettingsStore(SettingsPath).Load().RecentProjects);
    }

    [Fact]
    public void AddRecentProject_MovesExistingToFrontCaseInsensitiveAndCapsAtFive()
    {
        string[] paths = [@"C:\a.mpcproj", @"C:\b.mpcproj", @"C:\c.mpcproj", @"C:\d.mpcproj", @"C:\e.mpcproj"];

        var moved = AppSettings.AddRecentProject(paths, @"C:\C.MPCPROJ");

        Assert.Equal(5, moved.Count);
        Assert.Equal(@"C:\C.MPCPROJ", moved[0]);
        Assert.Single(moved, p => string.Equals(p, @"C:\c.mpcproj", StringComparison.OrdinalIgnoreCase));

        var capped = AppSettings.AddRecentProject(paths, @"C:\f.mpcproj");

        Assert.Equal(5, capped.Count);
        Assert.Equal(@"C:\f.mpcproj", capped[0]);
        Assert.DoesNotContain(@"C:\e.mpcproj", capped);
    }

    [Fact]
    public void CopyCardbackImage_CopiesIntoCardbacksFolderUnderAFreshName()
    {
        Directory.CreateDirectory(_directory);
        var source = Path.Combine(_directory, "mine.png");
        File.WriteAllBytes(source, [1, 2, 3]);
        var store = new AppSettingsStore(SettingsPath);

        var first = store.CopyCardbackImage(source);
        var second = store.CopyCardbackImage(source);

        Assert.Equal(Path.Combine(_directory, "cardbacks"), Path.GetDirectoryName(first));
        Assert.Equal(".png", Path.GetExtension(first));
        // Groups snapshot the earlier path, so a new default must never overwrite it.
        Assert.NotEqual(first, second);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(first));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
