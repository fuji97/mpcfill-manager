using System.Text.Json;
using MpcOrderManager.Models;

namespace MpcOrderManager.Services;

/// <summary>The working set restored from the last session, plus the project file it belongs to.</summary>
public sealed record RestoredSession(MpcProject Project, string? ProjectPath, bool IsDirty);

/// <summary>
/// Autosaves the working project to <c>%LocalAppData%/MpcOrderManager/session/</c> so the next
/// launch restores it, saved or not: <c>session.mpcproj</c> holds the project itself and
/// <c>session.json</c> its file path and unsaved-changes flag. Only the instance holding
/// <see cref="TryAcquireOwnership"/> may restore or write it.
/// </summary>
public sealed class SessionStore : IDisposable
{
    public const string ProjectFileName = "session.mpcproj";
    public const string InfoFileName = "session.json";
    public const string LockFileName = "session.lock";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private Task _pendingWrite = Task.CompletedTask;
    private FileStream? _ownership;

    public SessionStore(string? directory = null)
    {
        DirectoryPath = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MpcOrderManager",
            "session");
    }

    public string DirectoryPath { get; }

    private string ProjectPath => Path.Combine(DirectoryPath, ProjectFileName);

    private string InfoPath => Path.Combine(DirectoryPath, InfoFileName);

    private string ImagesPath => Path.Combine(DirectoryPath, "images");

    /// <summary>
    /// Claims the session for this process until <see cref="Dispose"/> by holding
    /// <c>session.lock</c> open exclusively, so a second running instance can neither restore
    /// nor overwrite it. Returns false when another instance holds it (or the folder is unusable).
    /// </summary>
    public bool TryAcquireOwnership()
    {
        if (_ownership is not null) return true;

        try
        {
            Directory.CreateDirectory(DirectoryPath);
            _ownership = new FileStream(
                Path.Combine(DirectoryPath, LockFileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Releases ownership; the lock file itself stays, it is only ever held open.</summary>
    public void Dispose()
    {
        _ownership?.Dispose();
        _ownership = null;
    }

    /// <summary>
    /// Writes the session on the thread pool, behind any earlier write, so writes land in call
    /// order and an older snapshot can never overwrite a newer one. Call from one thread only.
    /// </summary>
    public Task SaveAsync(MpcProject project, string? projectPath, bool isDirty) => Enqueue(() =>
    {
        Directory.CreateDirectory(DirectoryPath);
        ProjectSerializer.Save(project, ProjectPath);
        var json = JsonSerializer.Serialize(new SessionInfo(projectPath, isDirty), JsonOptions);
        AtomicFile.Replace(InfoPath, temporaryPath => File.WriteAllText(temporaryPath, json));
    });

    /// <summary>Deletes both session files, queued like <see cref="SaveAsync"/>.</summary>
    public Task ClearAsync() => Enqueue(() =>
    {
        // File.Delete ignores a missing file but throws for a missing directory.
        if (!Directory.Exists(DirectoryPath)) return;
        File.Delete(ProjectPath);
        File.Delete(InfoPath);
    });

    /// <summary>
    /// Loads the last session, or returns null when there is none. A session that cannot be
    /// loaded is reported to <paramref name="onCorrupt"/> and renamed to
    /// <c>session-&lt;yyyyMMdd-HHmmss&gt;.corrupt.mpcproj</c>, so its data is kept but the
    /// app starts empty instead of failing on every launch. First deletes the custom images
    /// extracted by earlier restores, so call it once at startup and only as the owner.
    /// </summary>
    public RestoredSession? Load(Action<Exception>? onCorrupt = null)
    {
        DeletePreviousImages();
        if (!File.Exists(ProjectPath))
        {
            return null;
        }

        try
        {
            var project = ProjectSerializer.Load(ProjectPath, ImagesPath);
            var info = ReadInfo();
            return new RestoredSession(project, info.ProjectPath, info.IsDirty);
        }
        catch (Exception ex)
        {
            // Any failure to read the session must leave the app usable; the file is kept for recovery.
            onCorrupt?.Invoke(ex);
            try
            {
                File.Move(ProjectPath, Path.Combine(DirectoryPath, $"session-{DateTime.Now:yyyyMMdd-HHmmss}.corrupt.mpcproj"));
            }
            catch (Exception renameEx) when (renameEx is IOException or UnauthorizedAccessException)
            {
                onCorrupt?.Invoke(renameEx);
            }

            return null;
        }
    }

    // Each restore extracts into a new images/<guid> folder. Nothing in this process references
    // the earlier ones yet, and session.mpcproj embeds its own copies of every image.
    private void DeletePreviousImages()
    {
        if (!Directory.Exists(ImagesPath)) return;

        foreach (var folder in Directory.GetDirectories(ImagesPath))
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A folder still in use is retried at the next launch.
            }
        }
    }

    // Unknown state: show the project as unsaved rather than claim it matches a file on disk.
    private SessionInfo ReadInfo()
    {
        try
        {
            return JsonSerializer.Deserialize<SessionInfo>(File.ReadAllText(InfoPath), JsonOptions)
                ?? new SessionInfo(null, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new SessionInfo(null, true);
        }
    }

    private Task Enqueue(Action write) =>
        _pendingWrite = _pendingWrite.ContinueWith(_ => write(), CancellationToken.None,
            TaskContinuationOptions.None, TaskScheduler.Default);

    private sealed record SessionInfo(string? ProjectPath, bool IsDirty);
}
