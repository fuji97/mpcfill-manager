using System.Text.Json;

namespace MpcOrderManager.Services;

/// <summary>
/// Per-printer settings: the printer used last, each printer's validated PrintTicket XML, its named color
/// presets, and the last output mode and print flow.
/// </summary>
public sealed record SavedPrintSettings(
    string? LastPrinter,
    Dictionary<string, string> Tickets,
    Dictionary<string, Dictionary<string, string>> Presets,   // printer -> preset name -> ticket XML
    Dictionary<string, string> LastPresets,                   // printer -> preset name in use
    bool PrintSelected = false,
    PrintFlow LastFlow = PrintFlow.ManualTwoSided)            // defaults also cover files written before these fields existed
{
    public static SavedPrintSettings Empty =>
        new(null, NewMap(), new(StringComparer.OrdinalIgnoreCase), NewMap(), false, PrintFlow.ManualTwoSided);

    private static Dictionary<string, string> NewMap() => new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Persists print settings independently of any order or project file.</summary>
public sealed class PrintSettingsStore
{
    private const string FileName = "print-settings.json";
    private readonly string _path;

    public PrintSettingsStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MpcOrderManager",
            FileName);
    }

    /// <summary>Returns saved settings, or empty settings when no valid local cache exists.</summary>
    public SavedPrintSettings Load()
    {
        try
        {
            var saved = JsonSerializer.Deserialize<SavedPrintSettings>(File.ReadAllText(_path));
            if (saved is null) return SavedPrintSettings.Empty;
            return saved with
            {
                Tickets = Normalise(saved.Tickets),
                Presets = new Dictionary<string, Dictionary<string, string>>(
                    (saved.Presets ?? []).Select(p => KeyValuePair.Create(p.Key, Normalise(p.Value))),
                    StringComparer.OrdinalIgnoreCase),
                LastPresets = Normalise(saved.LastPresets),
                LastFlow = Enum.IsDefined(saved.LastFlow) ? saved.LastFlow : PrintFlow.ManualTwoSided,
            };
        }
        catch (IOException)
        {
            return SavedPrintSettings.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return SavedPrintSettings.Empty;
        }
        catch (JsonException)
        {
            return SavedPrintSettings.Empty;
        }
    }

    private static Dictionary<string, string> Normalise(Dictionary<string, string>? map) =>
        new(map ?? [], StringComparer.OrdinalIgnoreCase);

    /// <summary>Atomically replaces the local cache. Storage failures never block printing.</summary>
    public void Save(SavedPrintSettings value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var json = JsonSerializer.Serialize(value);
            AtomicFile.Replace(_path, temporaryPath => File.WriteAllText(temporaryPath, json));
        }
        catch (IOException)
        {
            // A read-only or temporarily unavailable profile must not stop the app from printing.
        }
        catch (UnauthorizedAccessException)
        {
            // A read-only or temporarily unavailable profile must not stop the app from printing.
        }
    }
}
