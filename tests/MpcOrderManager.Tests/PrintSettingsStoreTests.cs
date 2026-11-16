using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public sealed class PrintSettingsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"MpcOrderManagerTests-{Guid.NewGuid():N}");

    [Fact]
    public void Load_AcceptsFileWrittenBeforePresetsExisted()
    {
        var path = Path.Combine(_directory, "print-settings.json");
        Directory.CreateDirectory(_directory);
        File.WriteAllText(path, """{"LastPrinter":"P","Tickets":{"P":"<t/>"}}""");

        var loaded = new PrintSettingsStore(path).Load();

        Assert.Empty(loaded.Presets);
        Assert.Empty(loaded.LastPresets);
        Assert.False(loaded.PrintSelected);
        Assert.Equal(PrintFlow.ManualTwoSided, loaded.LastFlow);
        Assert.Equal("<t/>", loaded.Tickets["p"]);
    }

    [Fact]
    public void SaveThenLoad_RoundTripsPresetsAndFlowCaseInsensitively()
    {
        var store = new PrintSettingsStore(Path.Combine(_directory, "print-settings.json"));
        var saved = SavedPrintSettings.Empty with
        {
            LastPrinter = "P",
            Presets = new(StringComparer.OrdinalIgnoreCase) { ["P"] = new() { ["Matte"] = "<m/>" } },
            LastPresets = new(StringComparer.OrdinalIgnoreCase) { ["P"] = "Matte" },
            PrintSelected = true,
            LastFlow = PrintFlow.AutomaticTwoSided,
        };

        store.Save(saved);
        var loaded = store.Load();

        Assert.Equal("<m/>", loaded.Presets["p"]["matte"]);
        Assert.Equal("Matte", loaded.LastPresets["p"]);
        Assert.True(loaded.PrintSelected);
        Assert.Equal(PrintFlow.AutomaticTwoSided, loaded.LastFlow);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
