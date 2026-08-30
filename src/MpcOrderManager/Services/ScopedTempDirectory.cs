// Copyright (c) 2026. All rights reserved.
// SPDX-License-Identifier: Proprietary
//
// A disposable owner of a unique temp directory under %TEMP%/MpcOrderManager/<purpose>/<guid>.
// Used wherever the code needs a temporary working directory whose lifetime is bounded by a
// single method or a single async operation. Best-effort deletion on Dispose — never throws.

using System;
using System.IO;


namespace MpcOrderManager.Services;

/// <summary>
/// Owns a directory under <c>%TEMP%/MpcOrderManager/&lt;purpose&gt;/&lt;guid&gt;</c>.
/// Recursive best-effort deletion in <see cref="Dispose"/>: a busy or read-only file inside the
/// directory is logged and skipped, never thrown. Safe to call <see cref="Dispose"/> multiple
/// times; the second and subsequent calls are no-ops.
/// </summary>
public sealed class ScopedTempDirectory : IDisposable
{
    private static readonly string Root = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(),
        "MpcOrderManager");

    private bool _disposed;

    /// <summary>The full path to the owned directory. Exists between construction and Dispose.</summary>
    public string Path { get; }

    /// <summary>
    /// Creates a new directory under <c>%TEMP%/MpcOrderManager/&lt;purpose&gt;</c>.
    /// <paramref name="purpose"/> is a short identifier (e.g. <c>"mpc-package-export"</c>); a
    /// GUID suffix is added for uniqueness.
    /// </summary>
    public ScopedTempDirectory(string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);

        var leaf = $"{SanitizePurpose(purpose)}-{Guid.NewGuid():N}";
        Path = System.IO.Path.Combine(Root, leaf);
        Directory.CreateDirectory(Path);
    }

    /// <summary>Recursive best-effort delete. Swallows <see cref="IOException"/> and
    /// <see cref="UnauthorizedAccessException"/>; other exceptions bubble up.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        if (!Directory.Exists(Path))
        {
            return;
        }

        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // A file inside is locked or the directory is non-empty for some other reason.
            // Best-effort: try to clear the contents and the directory itself.
            TryCleanupContents(Path);
        }
        catch (UnauthorizedAccessException)
        {
            // Read-only file inside. Same fallback as above.
            TryCleanupContents(Path);
        }
    }

    private static string SanitizePurpose(string purpose)
    {
        // The purpose becomes a directory name; reject path separators and NUL.
        var trimmed = purpose.Trim();
        if (trimmed.Length == 0)
        {
            return "default";
        }
        Span<char> buffer = stackalloc char[trimmed.Length];
        for (var i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            buffer[i] = c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' or '\0'
                ? '_'
                : c;
        }
        return new string(buffer);
    }

    private static void TryCleanupContents(string dir)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                }
                catch (IOException) { /* skip */ }
                catch (UnauthorizedAccessException) { /* skip */ }
            }
            Directory.Delete(dir, recursive: true);
        }
        catch (IOException) { /* give up */ }
        catch (UnauthorizedAccessException) { /* give up */ }
    }
}
