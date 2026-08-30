// Copyright (c) 2026. All rights reserved.
// SPDX-License-Identifier: Proprietary
//
// Atomic file replace: write to a unique temp file, then File.Move(overwrite: true).
// The temp name uses a GUID so two concurrent writes to the same destination never collide.
// The original file is never touched until the move succeeds.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MpcOrderManager.Services;

/// <summary>
/// Helpers for atomic file replacement.
/// </summary>
public static class AtomicFile
{
    /// <summary>
    /// Writes <paramref name="destinationPath"/> atomically by calling
    /// <paramref name="writeToTemp"/> with a unique temp path, then moving the temp over the
    /// destination. The destination is never opened or truncated before the move; an interrupted
    /// write leaves the original file intact.
    /// </summary>
    public static void Replace(string destinationPath, Action<string> writeToTemp)
    {
        ArgumentNullException.ThrowIfNull(destinationPath);
        ArgumentNullException.ThrowIfNull(writeToTemp);

        var tempPath = MakeTempPath(destinationPath);
        try
        {
            writeToTemp(tempPath);
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    /// <summary>
    /// Async version of <see cref="Replace"/>. Observes <paramref name="cancellationToken"/>
    /// before the move; the temp file is best-effort deleted on cancellation, throw, or success.
    /// </summary>
    public static async Task ReplaceAsync(
        string destinationPath,
        Func<string, CancellationToken, Task> writeToTemp,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destinationPath);
        ArgumentNullException.ThrowIfNull(writeToTemp);

        var tempPath = MakeTempPath(destinationPath);
        try
        {
            await writeToTemp(tempPath, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static string MakeTempPath(string destinationPath)
    {
        var dir = Path.GetDirectoryName(destinationPath);
        var name = Path.GetFileName(destinationPath);
        var dirPart = string.IsNullOrEmpty(dir) ? string.Empty : dir + Path.DirectorySeparatorChar;
        return $"{dirPart}{name}.tmp-{Guid.NewGuid():N}";
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }
}
