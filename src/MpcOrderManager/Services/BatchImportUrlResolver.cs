using System.Text.RegularExpressions;

namespace MpcOrderManager.Services;

/// <summary>
/// Extracts a Google Drive file id directly from a pasted share-link URL — no network call, same
/// zero-API-call approach the app's thumbnail/download URL builders already use. Folder links are
/// detected only so callers can reject them with an explicit message: enumerating a folder's
/// contents needs an authenticated Drive API call this app has no infrastructure for.
/// </summary>
public static partial class BatchImportUrlResolver
{
    [GeneratedRegex(@"/file/d/([a-zA-Z0-9_-]{10,})")]
    private static partial Regex FilePathPattern();

    [GeneratedRegex(@"[?&]id=([a-zA-Z0-9_-]{10,})")]
    private static partial Regex IdParamPattern();

    [GeneratedRegex(@"/drive/folders/([a-zA-Z0-9_-]{10,})")]
    private static partial Regex FolderPathPattern();

    [GeneratedRegex(@"/folderview")]
    private static partial Regex FolderViewPattern();

    /// <summary>Matches /file/d/{id}/, ?id={id}, and /open?id={id} share-link forms.</summary>
    public static string? TryExtractFileId(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || IsFolderLink(url))
        {
            return null;
        }

        var fileMatch = FilePathPattern().Match(url);
        if (fileMatch.Success)
        {
            return fileMatch.Groups[1].Value;
        }

        var idMatch = IdParamPattern().Match(url);
        return idMatch.Success ? idMatch.Groups[1].Value : null;
    }

    /// <summary>True for /drive/folders/{id} or /folderview?id={id} links — never enumerated.</summary>
    public static bool IsFolderLink(string url) =>
        !string.IsNullOrWhiteSpace(url)
        && (FolderPathPattern().IsMatch(url) || FolderViewPattern().IsMatch(url));
}
