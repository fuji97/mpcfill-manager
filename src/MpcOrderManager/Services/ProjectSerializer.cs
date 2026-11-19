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
///                         plus &lt;sourceFiles&gt; provenance, &lt;groups&gt; (per-slot group
///                         membership), &lt;emptyExplicitGroups&gt; (user-created groups with
///                         no cards in them), &lt;frontPlaceholders&gt;/&lt;backPlaceholders&gt;
///                         (per-slot Drive id/name/query that local custom faces overwrite
///                         in plain &lt;fronts&gt;/&lt;backs&gt; text), &lt;groupBacks&gt;
///                         (each group's back: Drive id/name/query plus an embedded image file
///                         for a custom back), and &lt;scryfallBindings&gt; (per-slot Scryfall
///                         printing id)
/// images/
///     My Custom Alter.png   &lt;- copies of every custom front/back image used by any slot,
///                              plus every custom group back image
/// </code>
///
/// Unlike <see cref="OrderPackageExporter"/> (which leaves Drive images to be re-downloaded by
/// the desktop tool), a project embeds only the user's own custom images — Drive-backed images
/// stay addressed by id and are re-fetched through <see cref="ImageCache"/> on demand. This is
/// what makes a saved project self-contained: reloading it never depends on the original custom
/// image files, or the original source XMLs, still existing at their original paths.
///
/// <see cref="OrderXmlSerializer.Build"/>/<see cref="OrderXmlSerializer.Parse"/> have no notion
/// of groups — &lt;fronts&gt;/&lt;backs&gt; group by image, and Parse stamps every slot with a
/// single file name. Group membership (<see cref="CardSlot.SourceFile"/> per slot, plus any
/// empty explicit groups) is therefore recorded and restored separately by this class, in
/// &lt;groups&gt;/&lt;emptyExplicitGroups&gt;.
///
/// The &lt;order&gt; element has no &lt;cardback&gt;: its &lt;backs&gt; holds exactly the card back
/// overrides, and group backs live in &lt;groupBacks&gt;. A project without &lt;groupBacks&gt; is
/// legacy: its global &lt;cardback&gt; (a custom one recognised by matching an entry embedded under
/// images/, its placeholder identity in &lt;cardbackPlaceholder&gt;) becomes every group's back.
/// </summary>
public static class ProjectSerializer
{
    public const string ProjectFileName = "project.xml";
    public const string ImagesFolderName = "images";
    public const int MaxArchiveEntries = 625;
    public const long MaxProjectXmlBytes = 5L * 1024 * 1024;
    public const long MaxImageBytes = 50L * 1024 * 1024;
    public const long MaxExtractedBytes = 250L * 1024 * 1024;
    public const long MaxImagePixels = 100_000_000;
    private const long MaxCompressionRatio = 250;

    public static void Save(MpcProject project, string path)
    {
        var imagePlan = OrderPackageExporter.CreatePlan(project.Order);
        OrderPackageExporter.Preflight(imagePlan);

        using var staging = new ScopedTempDirectory("mpc-project-save");
        var stagingDirectory = staging.Path;

        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            var imagesDirectory = Path.Combine(stagingDirectory, ImagesFolderName);
            Directory.CreateDirectory(imagesDirectory);

            foreach (var item in imagePlan.Items)
            {
                File.Copy(item.SourcePath, Path.Combine(imagesDirectory, item.FileName));
            }

            SaveProjectXml(project, Path.Combine(stagingDirectory, ProjectFileName), imagePlan);

            ZipFile.CreateFromDirectory(stagingDirectory, temporary);
            // File.Replace is itself atomic on the same volume and leaves the destination intact
            // on failure; when the destination does not yet exist, fall back to a simple move.
            if (File.Exists(path))
            {
                File.Replace(temporary, path, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temporary, path);
            }
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    /// <summary>
    /// Loads a project, extracting any embedded custom images to a per-project cache directory
    /// under <c>%LOCALAPPDATA%\MpcOrderManager\projects\</c> and rewriting each slot's
    /// <see cref="CardSlot.CustomFrontImagePath"/> to point there — the extracted copy, not
    /// whatever path the image originally lived at when the project was saved.
    /// </summary>
    public static MpcProject Load(string path, string? extractionBaseDirectory = null)
    {
        using var archive = ZipFile.OpenRead(path);
        ValidateArchive(archive);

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
        var localFrontImageSlots = FindLocalImageSlots(orderElement, "fronts");
        var localBackImageSlots = FindLocalImageSlots(orderElement, "backs");

        var order = OrderXmlSerializer.Parse(
            new XDocument(orderElement), Path.GetFileNameWithoutExtension(path));

        // Parse stamped every slot with the project's own file name as SourceFile, since
        // OrderXmlSerializer has no notion of groups. Restore the real per-slot group here from
        // the sidecar <groups> element this class writes on save.
        foreach (var slotElement in root.Element("groups")?.Elements("slot") ?? [])
        {
            if (!int.TryParse(slotElement.Attribute("index")?.Value, out var index)
                || index < 0 || index >= order.Slots.Count)
            {
                continue;
            }

            order.Slots[index].SourceFile = slotElement.Value;
        }

        var emptyExplicitGroups = root.Element("emptyExplicitGroups")?
            .Elements("group")
            .Select(e => e.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .ToList() ?? [];

        var sourceFilePaths = root.Element("sourceFiles")?
            .Elements("file")
            .Select(e => e.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .ToList() ?? [];

        extractionBaseDirectory ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MpcOrderManager", "projects");
        var extractDirectory = Path.Combine(extractionBaseDirectory, Guid.NewGuid().ToString("N"));

        var extractedByFileName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (slotIndex, fileName) in localFrontImageSlots)
        {
            if (slotIndex >= order.Slots.Count)
            {
                continue;
            }

            var archiveFileName = Path.GetFileName(fileName);
            if (!extractedByFileName.TryGetValue(archiveFileName, out var extractedPath))
            {
                var entry = archive.GetEntry($"{ImagesFolderName}/{archiveFileName}");
                if (entry is null)
                {
                    // The image was unreadable at save time and got skipped; leave the slot
                    // pointing at Drive rather than fabricate a path that doesn't exist.
                    continue;
                }

                Directory.CreateDirectory(extractDirectory);
                extractedPath = Path.Combine(extractDirectory, archiveFileName);
                ExtractImage(entry, extractedPath);
                extractedByFileName[archiveFileName] = extractedPath;
            }

            order.Slots[slotIndex].CustomFrontImagePath = extractedPath;
            order.Slots[slotIndex].CustomFrontName = order.Slots[slotIndex].FrontName;
        }

        foreach (var (slotIndex, fileName) in localBackImageSlots)
        {
            if (slotIndex >= order.Slots.Count)
            {
                continue;
            }

            var archiveFileName = Path.GetFileName(fileName);
            if (!extractedByFileName.TryGetValue(archiveFileName, out var extractedPath))
            {
                var entry = archive.GetEntry($"{ImagesFolderName}/{archiveFileName}");
                if (entry is null)
                {
                    continue;
                }

                Directory.CreateDirectory(extractDirectory);
                extractedPath = Path.Combine(extractDirectory, archiveFileName);
                ExtractImage(entry, extractedPath);
                extractedByFileName[archiveFileName] = extractedPath;
            }

            order.Slots[slotIndex].CustomBackImagePath = extractedPath;
            order.Slots[slotIndex].CustomBackName = order.Slots[slotIndex].BackName;
            order.Slots[slotIndex].BackId = null;
        }

        // Restore the placeholder identity for each slot that uses a custom local image. The
        // <id>/<name>/<query> in <fronts>/<backs> is the local filename after a Save round-trip
        // (OrderXmlSerializer.Build overwrites them), so the original Drive identity is
        // recovered from the <frontPlaceholders>/<backPlaceholders> sidecar elements.
        var restoredFrontPlaceholders = new HashSet<int>();
        foreach (var placeholder in root.Element("frontPlaceholders")?.Elements("slot") ?? [])
        {
            if (!int.TryParse(placeholder.Attribute("index")?.Value, out var index)
                || index < 0 || index >= order.Slots.Count)
            {
                continue;
            }
            var slot = order.Slots[index];
            if (!slot.HasCustomFrontImage) continue;
            slot.FrontId = placeholder.Attribute("id")?.Value ?? slot.FrontId;
            slot.FrontName = placeholder.Attribute("name")?.Value ?? slot.FrontName;
            slot.FrontQuery = placeholder.Attribute("query")?.Value;
            restoredFrontPlaceholders.Add(index);
        }
        foreach (var placeholder in root.Element("backPlaceholders")?.Elements("slot") ?? [])
        {
            if (!int.TryParse(placeholder.Attribute("index")?.Value, out var index)
                || index < 0 || index >= order.Slots.Count)
            {
                continue;
            }
            var slot = order.Slots[index];
            if (!slot.HasCustomBackImage) continue;
            slot.BackId = placeholder.Attribute("id")?.Value ?? slot.BackId;
            slot.BackName = placeholder.Attribute("name")?.Value ?? slot.BackName;
            slot.BackQuery = placeholder.Attribute("query")?.Value;
        }

        foreach (var binding in root.Element("scryfallBindings")?.Elements("slot") ?? [])
        {
            if (int.TryParse(binding.Attribute("index")?.Value, out var index)
                && index >= 0 && index < order.Slots.Count
                && Guid.TryParse(binding.Attribute("id")?.Value, out var scryfallId))
            {
                order.Slots[index].ScryfallId = scryfallId.ToString("D");
            }
        }

        // A placeholder-free front (ADR 0002) has no placeholder sidecar, so Parse left the Local
        // File path "cards/<file>" in FrontId; its identity is the binding, not a Drive id.
        foreach (var slotIndex in localFrontImageSlots.Keys)
        {
            if (slotIndex < order.Slots.Count
                && order.Slots[slotIndex] is { HasCustomFrontImage: true, ScryfallId: not null } slot
                && !restoredFrontPlaceholders.Contains(slotIndex))
            {
                slot.FrontId = string.Empty;
            }
        }

        // Unlike a Local-File front, plain <cardback>text</cardback> carries no sourceType
        // marker distinguishing "this is a local filename" from "this is a real Drive id" — so
        // the signal used here is whether that exact text matches an image actually embedded in
        // this archive's images/ folder.
        if (!string.IsNullOrWhiteSpace(order.CardbackId)
            && archive.GetEntry($"{ImagesFolderName}/{order.CardbackId}") is { } cardbackEntry)
        {
            if (!extractedByFileName.TryGetValue(order.CardbackId, out var extractedCardbackPath))
            {
                Directory.CreateDirectory(extractDirectory);
                extractedCardbackPath = Path.Combine(extractDirectory, Path.GetFileName(cardbackEntry.FullName));
                ExtractImage(cardbackEntry, extractedCardbackPath);
                extractedByFileName[order.CardbackId] = extractedCardbackPath;
            }

            order.CustomCardbackImagePath = extractedCardbackPath;

            var placeholder = root.Element("cardbackPlaceholder");
            // project.xml uses the embedded image filename in <cardback> so it can find the
            // archive entry. Restore the actual placeholder id before this order can be
            // exported again; the desktop package must write that id, never the filename.
            order.CardbackId = placeholder?.Attribute("id")?.Value ?? order.CardbackId;
            order.CardbackName = placeholder?.Attribute("name")?.Value;
            order.CardbackQuery = placeholder?.Attribute("query")?.Value;
        }

        var groupBacks = root.Element("groupBacks");
        if (groupBacks is null)
        {
            // Legacy project: its one global back becomes every group's back.
            var legacyBack = order.GlobalBack;
            foreach (var group in order.Slots.Select(s => s.SourceFile).Concat(emptyExplicitGroups))
            {
                order.GroupBacks[group] = legacyBack;
            }
        }
        else
        {
            foreach (var element in groupBacks.Elements("group"))
            {
                var file = element.Attribute("file")?.Value;
                order.GroupBacks[element.Attribute("name")?.Value ?? string.Empty] = new CardBack(
                    element.Attribute("id")?.Value,
                    element.Attribute("backName")?.Value,
                    element.Attribute("query")?.Value,
                    // A missing image leaves the placeholder id, like a custom front.
                    string.IsNullOrWhiteSpace(file) ? null : ExtractEmbedded(file));
            }
        }

        order.CardbackId = null;
        order.CardbackName = null;
        order.CardbackQuery = null;
        order.CustomCardbackImagePath = null;

        return new MpcProject
        {
            Order = order,
            SourceFilePaths = sourceFilePaths,
            EmptyExplicitGroups = emptyExplicitGroups,
        };

        string? ExtractEmbedded(string fileName)
        {
            var archiveFileName = Path.GetFileName(fileName);
            if (extractedByFileName.TryGetValue(archiveFileName, out var extracted)) return extracted;
            if (archive.GetEntry($"{ImagesFolderName}/{archiveFileName}") is not { } entry) return null;

            Directory.CreateDirectory(extractDirectory);
            extracted = Path.Combine(extractDirectory, archiveFileName);
            ExtractImage(entry, extracted);
            extractedByFileName[archiveFileName] = extracted;
            return extracted;
        }
    }

    /// <summary>Maps each slot index carrying a "Local File" face to its images/ file name.</summary>
    private static Dictionary<int, string> FindLocalImageSlots(XElement orderElement, string faceElement)
    {
        var result = new Dictionary<int, string>();

        foreach (var card in orderElement.Element(faceElement)?.Elements("card") ?? [])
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

    private static void SaveProjectXml(MpcProject project, string path, CustomImageExportPlan imagePlan)
    {
        // No global back: <backs> then holds exactly the card back overrides, and group backs
        // go in the <groupBacks> sidecar below.
        var orderDoc = OrderXmlSerializer.Build(
            new MpcOrder { Slots = project.Order.Slots, Details = project.Order.Details }, imagePlan);

        var root = new XElement("project", orderDoc.Root);

        if (project.SourceFilePaths.Count > 0)
        {
            root.Add(new XElement("sourceFiles",
                project.SourceFilePaths.Select(p => new XElement("file", Path.GetFileName(p)))));
        }

        // OrderXmlSerializer.Build has no notion of per-card groups — it groups <fronts>/<backs>
        // entries by image, which can merge slots from different groups into one <card> element.
        // Group membership is therefore recorded separately here, by slot index, rather than
        // relying on anything recoverable from <fronts>/<backs> itself.
        root.Add(new XElement("groups",
            project.Order.Slots.Select((slot, index) =>
                new XElement("slot", new XAttribute("index", index), slot.SourceFile))));

        if (project.EmptyExplicitGroups.Count > 0)
        {
            root.Add(new XElement("emptyExplicitGroups",
                project.EmptyExplicitGroups.Select(name => new XElement("group", name))));
        }

        // The Scryfall binding is project-only: order XML has no place for it and never needs it.
        var scryfallBindings = project.Order.Slots
            .Select((slot, index) => (slot, index))
            .Where(x => x.slot.ScryfallId is not null)
            .Select(x => new XElement("slot", new XAttribute("index", x.index), new XAttribute("id", x.slot.ScryfallId!)))
            .ToList();
        if (scryfallBindings.Count > 0)
        {
            root.Add(new XElement("scryfallBindings", scryfallBindings));
        }

        // Custom-front and custom-back placeholder identity never round-trips through plain
        // <fronts>/<backs> text (OrderXmlSerializer overwrites FrontId/BackId with the filename
        // when a slot uses a custom image). Sidecar each slot's original Drive id/name/query
        // by slot index so Load can restore the identity a card "pretends to be".
        var frontPlaceholders = new List<XElement>();
        var backPlaceholders = new List<XElement>();
        for (var i = 0; i < project.Order.Slots.Count; i++)
        {
            var slot = project.Order.Slots[i];
            if (slot.HasCustomFrontImage && !string.IsNullOrWhiteSpace(slot.FrontId))
            {
                frontPlaceholders.Add(new XElement("slot",
                    new XAttribute("index", i),
                    new XAttribute("id", slot.FrontId),
                    new XAttribute("name", slot.FrontName ?? string.Empty),
                    new XAttribute("query", slot.FrontQuery ?? string.Empty)));
            }
            if (slot.HasCustomBackImage && !string.IsNullOrWhiteSpace(slot.BackId))
            {
                backPlaceholders.Add(new XElement("slot",
                    new XAttribute("index", i),
                    new XAttribute("id", slot.BackId),
                    new XAttribute("name", slot.BackName ?? string.Empty),
                    new XAttribute("query", slot.BackQuery ?? string.Empty)));
            }
        }
        if (frontPlaceholders.Count > 0)
        {
            root.Add(new XElement("frontPlaceholders", frontPlaceholders));
        }
        if (backPlaceholders.Count > 0)
        {
            root.Add(new XElement("backPlaceholders", backPlaceholders));
        }

        // Group backs are .mpcproj-only, like <groups>. Every group is written, so a project
        // without this element is a legacy one whose global <cardback> applied to every group.
        root.Add(new XElement("groupBacks",
            project.Order.Slots.Select(s => s.SourceFile)
                .Concat(project.EmptyExplicitGroups)
                .Distinct(StringComparer.Ordinal)
                .Select(group => GroupBackElement(group, project.Order.GroupBack(group), imagePlan))));

        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "    ",
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };

        using var writer = XmlWriter.Create(path, settings);
        new XDocument(root).Save(writer);
    }

    private static XElement GroupBackElement(string group, CardBack back, CustomImageExportPlan imagePlan)
    {
        var element = new XElement("group", new XAttribute("name", group));
        if (!string.IsNullOrWhiteSpace(back.Id)) element.Add(new XAttribute("id", back.Id));
        if (!string.IsNullOrWhiteSpace(back.Name)) element.Add(new XAttribute("backName", back.Name));
        if (!string.IsNullOrWhiteSpace(back.Query)) element.Add(new XAttribute("query", back.Query));
        if (back.HasCustomImage) element.Add(new XAttribute("file", imagePlan.FileNameFor(back)));
        return element;
    }

    private static void ValidateArchive(ZipArchive archive)
    {
        if (archive.Entries.Count > MaxArchiveEntries) throw new InvalidDataException("Project archive has too many entries.");
        // Total declared uncompressed size: an upper bound on what we would extract. The
        // limit-aware CopyWithLimit stream below is the actual byte-count enforcement.
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            if (entry.Length > MaxImageBytes) throw new InvalidDataException("Project archive entry is too large.");
            if (entry.Length > MaxCompressionRatio * entry.CompressedLength)
                throw new InvalidDataException("Project archive entry has an unsafe compression ratio.");
            total = checked(total + entry.Length);
            if (total > MaxExtractedBytes) throw new InvalidDataException("Project archive exceeds the extraction limit.");
        }
        var project = archive.GetEntry(ProjectFileName);
        if (project is not null && project.Length > MaxProjectXmlBytes) throw new InvalidDataException("Project XML is too large.");
    }

    /// <summary>
    /// Copies from <paramref name="source"/> to <paramref name="destination"/>, throwing
    /// <see cref="InvalidDataException"/> once the *counted* byte count exceeds
    /// <paramref name="byteLimit"/>. Used so the size cap is observed on the actual stream
    /// rather than trusting the (attacker-controlled) central-directory header.
    /// </summary>
    private static long CopyWithLimitAsync(Stream source, Stream destination, long byteLimit, CancellationToken cancellationToken = default)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            total += read;
            if (total > byteLimit)
            {
                throw new InvalidDataException("Project archive entry exceeds size limit.");
            }
            destination.Write(buffer, 0, read);
        }
        return total;
    }

    private static void ExtractImage(ZipArchiveEntry entry, string destination)
    {
        var temp = destination + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var input = entry.Open())
            using (var output = File.Create(temp))
            {
                CopyWithLimitAsync(input, output, MaxImageBytes);
            }
            var image = ImageCodec.Identify(temp);
            if (image is not { } size || (long)size.Width * size.Height > MaxImagePixels)
                throw new InvalidDataException("Embedded image is invalid or exceeds the pixel limit.");
            File.Move(temp, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch (IOException) { /* best-effort */ }
            }
        }
    }
}
