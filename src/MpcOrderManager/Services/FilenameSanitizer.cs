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

        if (CountCodePoints(result) > 255)
        {
            result = Truncate(result);
        }

        return result;
    }


    /// <summary>
    /// Counts user-perceived characters (text elements) rather than UTF-16 code units, so that
    /// astral characters and combining sequences are each worth one. The Python implementation
    /// operates on code points (Python 3 strings), so this matches its notion of "length".
    /// </summary>
    private static int CountCodePoints(string s)
    {
        var count = 0;
        var enumerator = System.Globalization.StringInfo.GetTextElementEnumerator(s);
        while (enumerator.MoveNext())
        {
            count++;
        }
        return count;
    }

    /// <summary>
    /// Trims an over-long name to 255 characters while keeping its extension, mirroring the
    /// Python branch (including its odd <c>ext[254:]</c> handling of absurdly long extensions).
    /// </summary>
    private static string Truncate(string filename)
    {
        // Python's truncate: slices on code points. Match that by truncating on grapheme
        // boundaries so astral and combining characters are not split.
        var ext = string.Empty;
        var lastDot = filename.LastIndexOf('.');
        if (lastDot > 0)
        {
            ext = filename[lastDot..];
            filename = filename[..lastDot];
        }

        if (filename.Length == 0)
        {
            filename = "__";
        }

        // The Python implementation slices "name[:255-len(ext)]" (code-point counts) and
        // does the same for ext. We mirror that with grapheme counts.
        if (CountCodePoints(ext) > 254)
        {
            ext = TruncateToCodePoints(ext, 254);
        }
        var maxNamePoints = 255 - CountCodePoints(ext);
        if (CountCodePoints(filename) > maxNamePoints)
        {
            filename = TruncateToCodePoints(filename, maxNamePoints);
        }

        var combined = filename + ext;
        combined = combined.TrimEnd('.', ' ');
        return combined.Length == 0 ? "__" : combined;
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

        // The candidate "<stem> (i)<ext>" must fit in 255 code points. Pre-trim stem so we
        // can simply compose without re-truncating.
        var suffix = " (1)";
        var maxStemPoints = 255 - CountCodePoints(ext) - CountCodePoints(suffix);
        if (maxStemPoints > 0 && CountCodePoints(stem) > maxStemPoints)
        {
            stem = TruncateToCodePoints(stem, maxStemPoints);
        }

        for (var i = 2; ; i++)
        {
            var candidate = string.Create(Invariant, $"{stem} ({i}){ext}");
            if (taken.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private static string TruncateToCodePoints(string s, int maxPoints)
    {
        var taken = 0;
        var idx = 0;
        var enumerator = System.Globalization.StringInfo.GetTextElementEnumerator(s);
        while (enumerator.MoveNext())
        {
            if (taken >= maxPoints)
            {
                break;
            }
            taken++;
            idx += enumerator.GetTextElement().Length;
        }
        return s[..idx];
    }
}
