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

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
