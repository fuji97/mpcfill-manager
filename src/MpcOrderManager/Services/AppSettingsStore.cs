using System.Text.Json;
using MpcOrderManager.Models;

namespace MpcOrderManager.Services;

/// <summary>App-wide preferences shared by every project.</summary>
public sealed record AppSettings(int CardSizeStep = CardTileLayout.DefaultSizeStep)
{
    public static AppSettings Default { get; } = new();
}

/// <summary>Persists <see cref="AppSettings"/> independently of any order or project file.</summary>
public sealed class AppSettingsStore
{
    private const string FileName = "app-settings.json";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _path;

    public AppSettingsStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MpcOrderManager",
            FileName);
    }

    /// <summary>Returns saved settings, or defaults when no valid local file exists.</summary>
    public AppSettings Load()
    {
        try
        {
            var saved = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), JsonOptions);
            if (saved is null) return AppSettings.Default;
            return CardTileLayout.IsValidStep(saved.CardSizeStep)
                ? saved
                : saved with { CardSizeStep = CardTileLayout.DefaultSizeStep };
        }
        catch (IOException)
        {
            return AppSettings.Default;
        }
        catch (UnauthorizedAccessException)
        {
            return AppSettings.Default;
        }
        catch (JsonException)
        {
            return AppSettings.Default;
        }
    }

    /// <summary>Atomically replaces the local file. Storage failures never block the app.</summary>
    public void Save(AppSettings value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var json = JsonSerializer.Serialize(value, JsonOptions);
            AtomicFile.Replace(_path, temporaryPath => File.WriteAllText(temporaryPath, json));
        }
        catch (IOException)
        {
            // A read-only or temporarily unavailable profile must not stop the app.
        }
        catch (UnauthorizedAccessException)
        {
            // A read-only or temporarily unavailable profile must not stop the app.
        }
    }
}
