using System.Globalization;
using System.Text;

namespace MpcOrderManager.Services;

/// <summary>
/// A byte-for-byte port of the Python <c>sanitize_filename.sanitize</c> function
/// (PyPI <c>sanitize-filename</c>, gitlab.com/jplusplus/sanitize-filename).
///
/// The mpc-autofill desktop tool runs every card name through that function to derive the
/// file it looks for under <c>cards/</c>. Our exported package has to name its files the
/// same way, otherwise the tool decides the image is missing and re-downloads it from
/// Drive — silently discarding the user's custom image. So this is not "a" sanitizer:
/// it has to agree with that specific implementation, including its quirks.
/// </summary>
public static class FilenameSanitizer
{
    private static readonly char[] Blacklist = ['\\', '/', ':', '*', '?', '"', '<', '>', '|', '\0'];

    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string Sanitize(string filename)
    {
        // Drop blacklisted characters and everything below code point 32, in one pass.
        var builder = new StringBuilder(filename.Length);
        foreach (var c in filename)
        {
            if (c > 31 && Array.IndexOf(Blacklist, c) < 0)
            {
                builder.Append(c);
            }
        }

        // NFKD to match Python's unicodedata.normalize("NFKD", ...).
        var result = builder.ToString().Normalize(NormalizationForm.FormKD);

        // Windows rejects trailing dots and spaces. Python does .rstrip(". ") then .strip().
        result = result.TrimEnd('.', ' ').Trim();

        if (result.Length > 0 && result.All(c => c == '.'))
        {
            result = "__" + result;
        }

        if (Reserved.Contains(result))
        {
            result = "__" + result;
        }

        if (result.Length == 0)
        {
            result = "__";
        }

        if (result.Length > 255)
        {
            result = Truncate(result);
        }

        return result;
    }

    /// <summary>
    /// Trims an over-long name to 255 characters while keeping its extension, mirroring the
    /// Python branch (including its odd <c>ext[254:]</c> handling of absurdly long extensions).
    /// </summary>
    private static string Truncate(string filename)
    {
        var lastSegment = filename.Split('/', '\\')[^1];
        var parts = lastSegment.Split('.');

        var ext = string.Empty;
        if (parts.Length > 1)
        {
            ext = "." + parts[^1];
            filename = filename[..^ext.Length];
        }

        if (filename.Length == 0)
        {
            filename = "__";
        }

        if (ext.Length > 254)
        {
            ext = ext[254..];
        }

        var maxLength = 255 - ext.Length;
        if (filename.Length > maxLength)
        {
            filename = filename[..maxLength];
        }

        filename += ext;

        // Re-check the last character, for the case where there was no extension.
        filename = filename.TrimEnd('.', ' ');
        return filename.Length == 0 ? "__" : filename;
    }

    /// <summary>
    /// Builds the file name the desktop tool expects for a Drive-sourced image:
    /// <c>"{stem} ({id}).{ext}"</c>. That parenthesised form is what actually lands on disk
    /// when the tool downloads from Drive, so packaging under it means an already-populated
    /// <c>cards/</c> folder is recognised and the download is skipped.
    /// </summary>
    public static string DriveImageFileName(string name, string driveId)
    {
        var dot = name.LastIndexOf('.');
        return dot <= 0
            ? Sanitize($"{name} ({driveId})")
            : Sanitize($"{name[..dot]} ({driveId}){name[dot..]}");
    }

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Ensures a name is unique within <paramref name="taken"/> by suffixing " (2)", " (3)", …</summary>
    public static string MakeUnique(string fileName, ISet<string> taken)
    {
        if (taken.Add(fileName))
        {
            return fileName;
        }

        var dot = fileName.LastIndexOf('.');
        var stem = dot <= 0 ? fileName : fileName[..dot];
        var ext = dot <= 0 ? string.Empty : fileName[dot..];

        for (var i = 2; ; i++)
        {
            var candidate = string.Create(Invariant, $"{stem} ({i}){ext}");
            if (taken.Add(candidate))
            {
                return candidate;
            }
        }
    }
}
