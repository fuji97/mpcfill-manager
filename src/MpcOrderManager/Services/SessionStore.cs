using System.Text.Json;
using MpcOrderManager.Models;

namespace MpcOrderManager.Services;

/// <summary>The working set restored from the last session, plus the project file it belongs to.</summary>
public sealed record RestoredSession(MpcProject Project, string? ProjectPath, bool IsDirty);

/// <summary>
/// Autosaves the working project to <c>%LocalAppData%/MpcOrderManager/session/</c> so the next
/// launch restores it, saved or not: <c>session.mpcproj</c> holds the project itself and
/// <c>session.json</c> its file path and unsaved-changes flag.
/// </summary>
public sealed class SessionStore
{
    public const string ProjectFileName = "session.mpcproj";
    public const string InfoFileName = "session.json";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private Task _pendingWrite = Task.CompletedTask;

    public SessionStore(string? directory = null)
    {
        Directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MpcOrderManager",
            "session");
    }

    public string Directory { get; }

    private string ProjectPath => Path.Combine(Directory, ProjectFileName);

    private string InfoPath => Path.Combine(Directory, InfoFileName);

    /// <summary>
    /// Writes the session on the thread pool, behind any earlier write, so writes land in call
    /// order and an older snapshot can never overwrite a newer one. Call from one thread only.
    /// </summary>
    public Task SaveAsync(MpcProject project, string? projectPath, bool isDirty) => Enqueue(() =>
    {
        System.IO.Directory.CreateDirectory(Directory);
        ProjectSerializer.Save(project, ProjectPath);
        var json = JsonSerializer.Serialize(new SessionInfo(projectPath, isDirty), JsonOptions);
        AtomicFile.Replace(InfoPath, temporaryPath => File.WriteAllText(temporaryPath, json));
    });

    /// <summary>Deletes both session files, queued like <see cref="SaveAsync"/>.</summary>
    public Task ClearAsync() => Enqueue(() =>
    {
        // File.Delete ignores a missing file but throws for a missing directory.
        if (!System.IO.Directory.Exists(Directory)) return;
        File.Delete(ProjectPath);
        File.Delete(InfoPath);
    });

    /// <summary>
    /// Loads the last session, or returns null when there is none. A session that cannot be
    /// loaded is reported to <paramref name="onCorrupt"/> and renamed to
    /// <c>session-&lt;yyyyMMdd-HHmmss&gt;.corrupt.mpcproj</c>, so its data is kept but the
    /// app starts empty instead of failing on every launch.
    /// </summary>
    public RestoredSession? Load(Action<Exception>? onCorrupt = null)
    {
        if (!File.Exists(ProjectPath))
        {
            return null;
        }

        try
        {
            // shortcut: every restore extracts custom images to a new images/<guid> folder and old ones are never pruned, like ProjectSerializer's projects/ cache; prune once a single-instance guard exists.
            var project = ProjectSerializer.Load(ProjectPath, Path.Combine(Directory, "images"));
            var info = ReadInfo();
            return new RestoredSession(project, info.ProjectPath, info.IsDirty);
        }
        catch (Exception ex)
        {
            // Any failure to read the session must leave the app usable; the file is kept for recovery.
            onCorrupt?.Invoke(ex);
            try
            {
                File.Move(ProjectPath, Path.Combine(Directory, $"session-{DateTime.Now:yyyyMMdd-HHmmss}.corrupt.mpcproj"));
            }
            catch (Exception renameEx) when (renameEx is IOException or UnauthorizedAccessException)
            {
                onCorrupt?.Invoke(renameEx);
            }

            return null;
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
