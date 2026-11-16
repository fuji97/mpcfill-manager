using System.Text.Json;

namespace MpcOrderManager.Services;

/// <summary>Per-printer settings: the printer used last and each printer's full validated PrintTicket XML.</summary>
public sealed record SavedPrintSettings(string? LastPrinter, Dictionary<string, string> Tickets)
{
    public static SavedPrintSettings Empty => new(null, new(StringComparer.OrdinalIgnoreCase));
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
                Tickets = new Dictionary<string, string>(
                    saved.Tickets ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase),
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
