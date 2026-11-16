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
        Assert.Empty(loaded.ColorStates!);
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
            Presets = new(StringComparer.OrdinalIgnoreCase)
            {
                ["P"] = new() { ["Matte"] = new SavedColorPreset("<m/>", ColorCorrectionMode.InApp, new ColorAdjustment(Brightness: 10)) },
            },
            LastPresets = new(StringComparer.OrdinalIgnoreCase) { ["P"] = "Matte" },
            ColorStates = new(StringComparer.OrdinalIgnoreCase)
            {
                ["P"] = new SavedColorState(ColorCorrectionMode.Driver, new ColorAdjustment(Saturation: -20)),
            },
            PrintSelected = true,
            LastFlow = PrintFlow.AutomaticTwoSided,
        };

        store.Save(saved);
        var loaded = store.Load();

        var preset = loaded.Presets["p"]["matte"];
        Assert.Equal("<m/>", preset.Ticket);
        Assert.Equal(ColorCorrectionMode.InApp, preset.Mode);
        Assert.Equal(new ColorAdjustment(Brightness: 10), preset.InApp);
        Assert.Equal(new SavedColorState(ColorCorrectionMode.Driver, new ColorAdjustment(Saturation: -20)), loaded.ColorStates!["p"]);
        Assert.Equal("Matte", loaded.LastPresets["p"]);
        Assert.True(loaded.PrintSelected);
        Assert.Equal(PrintFlow.AutomaticTwoSided, loaded.LastFlow);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
