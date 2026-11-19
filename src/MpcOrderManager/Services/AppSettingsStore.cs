using System.Text.Json;
using MpcOrderManager.Models;

namespace MpcOrderManager.Services;

/// <summary>
/// App-wide preferences shared by every project. <c>DefaultCardBack</c> is the back every newly
/// created group starts with (null: none). <c>RecentProjects</c> lists the last opened or saved
/// project files, newest first (null: none).
/// </summary>
public sealed record AppSettings(
    int CardSizeStep = CardTileLayout.DefaultSizeStep,
    CardBack? DefaultCardBack = null,
    IReadOnlyList<string>? RecentProjects = null)
{
    public const int MaxRecentProjects = 5;

    public static AppSettings Default { get; } = new();

    /// <summary>Puts <paramref name="path"/> first, dropping any earlier entry for it and the oldest beyond the cap.</summary>
    public static IReadOnlyList<string> AddRecentProject(IReadOnlyList<string>? recent, string path)
    {
        var full = Path.GetFullPath(path);
        return [full, .. RemoveRecentProject(recent, full).Take(MaxRecentProjects - 1)];
    }

    public static IReadOnlyList<string> RemoveRecentProject(IReadOnlyList<string>? recent, string path) =>
        (recent ?? []).Where(p => !string.Equals(p, path, StringComparison.OrdinalIgnoreCase)).ToList();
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

    /// <summary>
    /// Copies a custom default card back image to <c>cardbacks/&lt;guid&gt;&lt;ext&gt;</c> next to the
    /// settings file, so the default survives the original file moving. Copies are never deleted:
    /// groups snapshot the path when they are created.
    /// </summary>
    public string CopyCardbackImage(string sourcePath)
    {
        var directory = Path.Combine(Path.GetDirectoryName(_path)!, "cardbacks");
        Directory.CreateDirectory(directory);
        var destination = Path.Combine(directory, Guid.NewGuid().ToString("N") + Path.GetExtension(sourcePath));
        File.Copy(sourcePath, destination);
        return destination;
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
