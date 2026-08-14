using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using MpcOrderManager.Models;

namespace MpcOrderManager.Services;

/// <summary>
/// Reads and writes <c>.mpcproj</c> project files — a zip archive containing:
///
/// <code>
/// project.xml         &lt;- &lt;project&gt; wrapping the same &lt;order&gt; element order.xml uses,
///                         plus &lt;sourceFiles&gt; provenance
/// images/
///     My Custom Alter.png   &lt;- copies of every custom front image used by any slot
/// </code>
///
/// Unlike <see cref="OrderPackageExporter"/> (which leaves Drive images to be re-downloaded by
/// the desktop tool), a project embeds only the user's own custom images — Drive-backed images
/// stay addressed by id and are re-fetched through <see cref="ImageCache"/> on demand. This is
/// what makes a saved project self-contained: reloading it never depends on the original custom
/// image files, or the original source XMLs, still existing at their original paths.
/// </summary>
public static class ProjectSerializer
{
    public const string ProjectFileName = "project.xml";
    public const string ImagesFolderName = "images";

    public static void Save(MpcProject project, string path)
    {
        var stagingDirectory = Path.Combine(
            Path.GetTempPath(), "mpc-project-save", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDirectory);

        try
        {
            var imagesDirectory = Path.Combine(stagingDirectory, ImagesFolderName);
            Directory.CreateDirectory(imagesDirectory);

            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in OrderPackageExporter.CustomImageWorkList(project.Order, taken))
            {
                // The user may have moved or deleted a custom image since choosing it; skip it
                // rather than fail the whole save — the project still round-trips for every
                // other slot, and this one just falls back to showing nothing until re-set.
                try
                {
                    File.Copy(item.SourcePath!, Path.Combine(imagesDirectory, item.FileName), overwrite: true);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            SaveProjectXml(project, Path.Combine(stagingDirectory, ProjectFileName));

            if (File.Exists(path))
            {
                File.Delete(path);
            }

            ZipFile.CreateFromDirectory(stagingDirectory, path);
        }
        finally
        {
            Directory.Delete(stagingDirectory, recursive: true);
        }
    }

    /// <summary>
    /// Loads a project, extracting any embedded custom images to a per-project cache directory
    /// under <c>%LOCALAPPDATA%\MpcOrderManager\projects\</c> and rewriting each slot's
    /// <see cref="CardSlot.CustomFrontImagePath"/> to point there — the extracted copy, not
    /// whatever path the image originally lived at when the project was saved.
    /// </summary>
    public static MpcProject Load(string path)
    {
        using var archive = ZipFile.OpenRead(path);

        var projectEntry = archive.GetEntry(ProjectFileName)
            ?? throw new InvalidDataException($"Project archive has no {ProjectFileName}.");

        XDocument doc;
        using (var entryStream = projectEntry.Open())
        using (var reader = new StreamReader(entryStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            doc = XDocument.Load(reader, LoadOptions.None);
        }

        var root = doc.Root
            ?? throw new InvalidDataException("Project XML has no root element.");

        if (!string.Equals(root.Name.LocalName, "project", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Expected a <project> root element but found <{root.Name.LocalName}>.");
        }

        var orderElement = root.Element("order")
            ?? throw new InvalidDataException("Project XML has no <order> element.");

        // OrderXmlSerializer.Parse treats every front <id> as a Drive id — it has no notion of
        // "Local File" entries pointing into a project's own images/ folder. So the slot indices
        // carrying a local image are read directly off the raw XML first, before Parse discards
        // the <sourceType> markers that identify them.
        var localImageSlots = FindLocalImageSlots(orderElement);

        var order = OrderXmlSerializer.Parse(
            new XDocument(orderElement), Path.GetFileNameWithoutExtension(path));

        var sourceFilePaths = root.Element("sourceFiles")?
            .Elements("file")
            .Select(e => e.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .ToList() ?? [];

        var extractDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MpcOrderManager", "projects", Guid.NewGuid().ToString("N"));

        var extractedByFileName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (slotIndex, fileName) in localImageSlots)
        {
            if (slotIndex >= order.Slots.Count)
            {
                continue;
            }

            if (!extractedByFileName.TryGetValue(fileName, out var extractedPath))
            {
                var entry = archive.GetEntry($"{ImagesFolderName}/{fileName}");
                if (entry is null)
                {
                    // The image was unreadable at save time and got skipped; leave the slot
                    // pointing at Drive rather than fabricate a path that doesn't exist.
                    continue;
                }

                Directory.CreateDirectory(extractDirectory);
                extractedPath = Path.Combine(extractDirectory, Path.GetFileName(entry.FullName));
                entry.ExtractToFile(extractedPath, overwrite: true);
                extractedByFileName[fileName] = extractedPath;
            }

            order.Slots[slotIndex].CustomFrontImagePath = extractedPath;
        }

        return new MpcProject { Order = order, SourceFilePaths = sourceFilePaths };
    }

    /// <summary>Maps each slot index carrying a "Local File" front to its images/ file name.</summary>
    private static Dictionary<int, string> FindLocalImageSlots(XElement orderElement)
    {
        var result = new Dictionary<int, string>();

        foreach (var card in orderElement.Element("fronts")?.Elements("card") ?? [])
        {
            var sourceType = card.Element("sourceType")?.Value?.Trim();
            if (!string.Equals(sourceType, OrderXmlSerializer.LocalFileSourceType, StringComparison.Ordinal))
            {
                continue;
            }

            var fileName = card.Element("id")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(fileName))
            {
                continue;
            }

            foreach (var part in (card.Element("slots")?.Value ?? "")
                         .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(part, out var slotIndex))
                {
                    result[slotIndex] = fileName;
                }
            }
        }

        return result;
    }

    private static void SaveProjectXml(MpcProject project, string path)
    {
        var orderDoc = OrderXmlSerializer.Build(project.Order);

        var root = new XElement("project", orderDoc.Root);

        if (project.SourceFilePaths.Count > 0)
        {
            root.Add(new XElement("sourceFiles",
                project.SourceFilePaths.Select(p => new XElement("file", p))));
        }

        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "    ",
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };

        using var writer = XmlWriter.Create(path, settings);
        new XDocument(root).Save(writer);
    }
}
