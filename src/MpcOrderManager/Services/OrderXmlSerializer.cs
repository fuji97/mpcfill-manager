using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using MpcOrderManager.Models;

namespace MpcOrderManager.Services;

/// <summary>
/// Reads and writes MPC Autofill order XML.
///
/// Load expands each &lt;card&gt; across the slot indices in its &lt;slots&gt; element
/// (which may be a comma-separated list) into individual <see cref="CardSlot"/>s.
/// Save reverses that, regrouping identical images into one entry and emitting
/// &lt;backs&gt; only for slots whose back differs from the global cardback.
/// </summary>
public static class OrderXmlSerializer
{
    public static MpcOrder Load(string path)
        => LoadCore(path, skipInvalidSlots: false).Order;

    /// <summary>
    /// Loads an order while discarding malformed, duplicate, sparse, and orphaned slot
    /// declarations. Remaining front slots are compacted into a valid physical-card sequence.
    /// Intended for user-supplied imports where retaining valid cards is preferable to rejecting
    /// the entire file; exported files always use the strict, contiguous representation.
    /// </summary>
    public static OrderXmlLoadResult LoadSkippingInvalidSlots(string path) =>
        LoadCore(path, skipInvalidSlots: true);

    private static OrderXmlLoadResult LoadCore(string path, bool skipInvalidSlots)
    {
        // Explicit UTF-8 so typographic characters in names (e.g. "Yuna’s Pilgrimage") survive.
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var doc = XDocument.Load(reader, LoadOptions.None);
        return ParseCore(doc, Path.GetFileNameWithoutExtension(path), skipInvalidSlots);
    }

    public static MpcOrder Parse(XDocument doc, string sourceFile)
        => ParseCore(doc, sourceFile, skipInvalidSlots: false).Order;

    /// <summary>Parses XML while retaining and compacting only valid front slots.</summary>
    public static OrderXmlLoadResult ParseSkippingInvalidSlots(XDocument doc, string sourceFile) =>
        ParseCore(doc, sourceFile, skipInvalidSlots: true);

    private static OrderXmlLoadResult ParseCore(XDocument doc, string sourceFile, bool skipInvalidSlots)
    {
        var root = doc.Root
            ?? throw new InvalidDataException("Order XML has no root element.");

        if (!string.Equals(root.Name.LocalName, "order", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Expected a <order> root element but found <{root.Name.LocalName}>.");
        }

        var order = new MpcOrder
        {
            CardbackId = Trimmed(root.Element("cardback")?.Value),
        };
        order.SourceFiles.Add(sourceFile);

        var details = root.Element("details");
        if (details is not null)
        {
            order.Details.Stock = Trimmed(details.Element("stock")?.Value) ?? OrderDetails.DefaultStock;
            order.Details.Foil = ParseBool(details.Element("foil")?.Value);
        }
        else if (!skipInvalidSlots)
        {
            throw new InvalidDataException("Order XML must contain a <details> element with <quantity>.");
        }

        // Slot index -> card. Input may be out of order, but must ultimately be contiguous.
        var bySlot = new SortedDictionary<int, CardSlot>();

        var skippedReferences = 0;
        foreach (var card in root.Element("fronts")?.Elements("card") ?? [])
        {
            var id = Trimmed(card.Element("id")?.Value);
            if (id is null)
            {
                if (skipInvalidSlots) skippedReferences += CountSlotReferences(card.Element("slots")?.Value);
                else throw new InvalidDataException("A <card> entry in <fronts> is missing its <id>.");
                continue;
            }

            var name = Trimmed(card.Element("name")?.Value) ?? id;
            var query = Trimmed(card.Element("query")?.Value);

            var slots = ParseSlots(card.Element("slots")?.Value, skipInvalidSlots);
            skippedReferences += slots.SkippedReferences;
            foreach (var slot in slots.Slots)
            {
                if (bySlot.ContainsKey(slot))
                {
                    if (skipInvalidSlots)
                    {
                        skippedReferences++;
                        continue;
                    }
                    throw new InvalidDataException($"Slot {slot} is declared more than once.");
                }
                bySlot[slot] = new CardSlot
                {
                    FrontId = id,
                    FrontName = name,
                    FrontQuery = query,
                    SourceFile = sourceFile,
                };
            }
        }

        // <backs> is sparse: it only names slots that override the global cardback.
        var backSlotsAssigned = new HashSet<int>();
        foreach (var card in root.Element("backs")?.Elements("card") ?? [])
        {
            var id = Trimmed(card.Element("id")?.Value);
            if (id is null)
            {
                if (skipInvalidSlots) skippedReferences += CountSlotReferences(card.Element("slots")?.Value);
                else throw new InvalidDataException("A <card> entry in <backs> is missing its <id>.");
                continue;
            }

            var name = Trimmed(card.Element("name")?.Value) ?? id;
            var query = Trimmed(card.Element("query")?.Value);

            var slots = ParseSlots(card.Element("slots")?.Value, skipInvalidSlots);
            skippedReferences += slots.SkippedReferences;
            foreach (var slot in slots.Slots)
            {
                if (!backSlotsAssigned.Add(slot))
                {
                    if (skipInvalidSlots)
                    {
                        skippedReferences++;
                        continue;
                    }
                    throw new InvalidDataException($"Back slot {slot} is declared more than once.");
                }
                if (!bySlot.TryGetValue(slot, out var target))
                {
                    if (skipInvalidSlots)
                    {
                        skippedReferences++;
                        continue;
                    }
                    throw new InvalidDataException($"Back slot {slot} has no corresponding front.");
                }

                target.BackId = id;
                target.BackName = name;
                target.BackQuery = query;
            }
        }

        if (skipInvalidSlots)
        {
            order.Slots.AddRange(bySlot.Values);
        }
        else
        {
            for (var i = 0; i < bySlot.Count; i++)
            {
                if (!bySlot.ContainsKey(i)) throw new InvalidDataException("Order slots must be contiguous and zero-based.");
                order.Slots.Add(bySlot[i]);
            }
        }

        var quantityText = Trimmed(details?.Element("quantity")?.Value);
        if (quantityText is not null)
        {
            if (!int.TryParse(quantityText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var declaredQuantity)
                || declaredQuantity < 0)
            {
                throw new InvalidDataException("The declared order quantity must match the contiguous slot count.");
            }

            if (skipInvalidSlots)
            {
                skippedReferences += Math.Max(0, declaredQuantity - order.Slots.Count);
            }
            else if (declaredQuantity != order.Slots.Count)
            {
                throw new InvalidDataException("The declared order quantity must match the contiguous slot count.");
            }
        }
        return new OrderXmlLoadResult(order, skippedReferences);
    }

    public static void Save(
        MpcOrder order,
        string path,
        CustomImageExportPlan? imagePlan = null,
        bool useCustomCardbackPlaceholderId = false)
    {
        var doc = Build(order, imagePlan, useCustomCardbackPlaceholderId);
        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "    ",
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };

        // Write to a GUID-suffixed temp file first, then atomically move over the destination.
        // An interrupted write leaves the original <order> XML intact.
        var tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var writer = XmlWriter.Create(tempPath, settings))
            {
                doc.Save(writer);
            }
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best-effort */ }
            throw;
        }
    }

    public static XDocument Build(
        MpcOrder order,
        CustomImageExportPlan? imagePlan = null,
        bool useCustomCardbackPlaceholderId = false)
    {
        // Group backs become the most-used back as <cardback> plus <backs> for every other card.
        order = order.WithResolvedBacks();

        // Slots carrying a custom image are grouped by that image's path rather than by the
        // Drive id, so two slots that replaced the same card with different pictures stay
        // separate entries — grouping them by FrontId would collapse them into one image.
        var fronts = new XElement("fronts");
        foreach (var (card, slots) in GroupSlots(
                     order.Slots,
                     s => s.HasCustomFrontImage ? "\0local\0" + s.CustomFrontImagePath : s.FrontId,
                     s => s.HasCustomFrontImage ? s.CustomFrontName ?? s.FrontName : s.FrontName,
                     s => s.FrontQuery))
        {
            var first = order.Slots[slots[0]];
            if (first.HasCustomFrontImage)
            {
                // <sourceType>Local File</sourceType> makes the desktop tool treat <id> as a path
                // and skip Drive entirely. The id is relative to the working directory, where
                // the package's copied files live under cards/.
                fronts.Add(CardElement(
                    LocalFilePath(imagePlan?.FileNameFor(first) ?? LocalFileName(first)),
                    slots,
                    first.CustomFrontName ?? first.FrontName,
                    first.CustomFrontName ?? first.FrontQuery,
                    sourceType: LocalFileSourceType));
            }
            else
            {
                fronts.Add(CardElement(card.Id, slots, card.Name, card.Query));
            }
        }

        var root = new XElement("order",
            new XElement("details",
                new XElement("quantity", order.Quantity),
                new XElement("bracket", BracketCalculator.ForQuantity(order.Quantity)),
                new XElement("stock", order.Details.Stock),
                new XElement("foil", order.Details.Foil ? "true" : "false")),
            fronts);

        // Only slots whose back differs from the global cardback belong in <backs>.
        var overrides = order.Slots
            .Select((slot, index) => (slot, index))
            .Where(x => x.slot.HasBackOverride
                && (x.slot.HasCustomBackImage
                    || order.HasCustomCardback
                    || x.slot.BackId != order.CardbackId))
            .ToList();

        if (overrides.Count > 0)
        {
            var backs = new XElement("backs");
            foreach (var group in overrides.GroupBy(x => x.slot.HasCustomBackImage
                         ? "\0local\0" + x.slot.CustomBackImagePath
                         : x.slot.BackId!))
            {
                var first = group.First().slot;
                backs.Add(CardElement(
                    first.HasCustomBackImage
                        ? LocalFilePath(imagePlan?.FileNameForCustomBack(first) ?? LocalBackFileName(first))
                        : first.BackId!,
                    group.Select(x => x.index).OrderBy(i => i),
                    first.HasCustomBackImage ? first.CustomBackName ?? first.BackName : first.BackName,
                    first.HasCustomBackImage ? first.CustomBackName ?? first.BackQuery : first.BackQuery,
                    first.HasCustomBackImage ? LocalFileSourceType : null));
            }

            root.Add(backs);
        }

        if (order.HasCustomCardback)
        {
            // The desktop tool retains the placeholder Drive id in <cardback> and derives its
            // own "name (id).ext" cache path. Package exports opt into that id while copying
            // the custom image under the matching derived filename.
            root.Add(new XElement(
                "cardback",
                useCustomCardbackPlaceholderId
                    ? order.CardbackId
                    : imagePlan?.FileNameFor(order) ?? LocalFileName(order)));
        }
        else if (!string.IsNullOrWhiteSpace(order.CardbackId))
        {
            root.Add(new XElement("cardback", order.CardbackId));
        }

        return new XDocument(root);
    }

    /// <summary>
    /// The desktop tool's <c>SourceType.LOCAL_FILE</c> value. Matched by exact string against
    /// its <c>SourceType.get_all()</c> list, so the spelling and casing are load-bearing.
    /// </summary>
    public const string LocalFileSourceType = "Local File";

    /// <summary>
    /// File name used for a slot's custom image inside the package's <c>cards/</c> folder.
    /// Derived from the card's display name so the folder is browsable, falling back to the
    /// original file's name, and always run through the tool's own sanitiser.
    /// </summary>
    public static string LocalFileName(CardSlot slot) =>
        LocalFileNameFor(slot.CustomFrontImagePath, slot.CustomFrontName ?? slot.FrontName);

    public static string LocalBackFileName(CardSlot slot) =>
        LocalFileNameFor(slot.CustomBackImagePath, slot.CustomBackName ?? slot.BackName);

    /// <summary>File name embedding a custom group back in a project's <c>images/</c> folder.</summary>
    public static string LocalFileName(CardBack back) =>
        LocalFileNameFor(back.CustomImagePath, back.Name);

    private static string LocalFilePath(string fileName) => $"cards/{fileName}";

    /// <summary>
    /// File name used for the order's custom global back inside the package's <c>cards/</c>
    /// folder. Unlike a Local-File front, the desktop tool derives global-back paths using the
    /// placeholder Drive identity, so retain its <c>"name (id).ext"</c> convention.
    /// </summary>
    public static string LocalFileName(MpcOrder order) =>
        string.IsNullOrWhiteSpace(order.CardbackId)
            ? LocalFileNameFor(order.CustomCardbackImagePath, order.CardbackName)
            : FilenameSanitizer.DriveImageFileName(
                LocalFileNameFor(order.CustomCardbackImagePath, order.CardbackName),
                order.CardbackId);

    private static string LocalFileNameFor(string? customImagePath, string? displayName)
    {
        var extension = Path.GetExtension(customImagePath);
        if (string.IsNullOrWhiteSpace(extension))
        {
            extension = ".png";
        }

        var stem = Path.GetFileNameWithoutExtension(displayName);
        if (string.IsNullOrWhiteSpace(stem))
        {
            stem = Path.GetFileNameWithoutExtension(customImagePath) ?? "custom";
        }

        return FilenameSanitizer.Sanitize(stem + extension);
    }

    private static XElement CardElement(
        string id,
        IEnumerable<int> slots,
        string? name,
        string? query,
        string? sourceType = null)
    {
        var element = new XElement("card",
            new XElement("id", id),
            new XElement("slots", string.Join(",", slots)));

        if (!string.IsNullOrWhiteSpace(sourceType))
        {
            element.Add(new XElement("sourceType", sourceType));
        }

        if (!string.IsNullOrWhiteSpace(name))
        {
            element.Add(new XElement("name", name));
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            element.Add(new XElement("query", query));
        }

        return element;
    }

    /// <summary>
    /// Regroups slots that share the same image into a single entry, preserving first-appearance order.
    /// </summary>
    private static List<((string Id, string? Name, string? Query) Card, List<int> Slots)> GroupSlots(
        List<CardSlot> slots,
        Func<CardSlot, string> idOf,
        Func<CardSlot, string?> nameOf,
        Func<CardSlot, string?> queryOf)
    {
        var order = new List<(string, string?, string?)>();
        var grouped = new Dictionary<(string, string?, string?), List<int>>();

        for (var i = 0; i < slots.Count; i++)
        {
            var key = (idOf(slots[i]), nameOf(slots[i]), queryOf(slots[i]));
            if (!grouped.TryGetValue(key, out var list))
            {
                list = [];
                grouped[key] = list;
                order.Add(key);
            }

            list.Add(i);
        }

        return order.Select(k => (k, grouped[k])).ToList();
    }

    /// <summary>Parses validated zero-based slot indices.</summary>
    private static ParsedSlots ParseSlots(string? raw, bool skipInvalidSlots)
    {
        var slots = new List<int>();
        var skippedReferences = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            if (!skipInvalidSlots)
            {
                throw new InvalidDataException("A <card> entry is missing its <slots>.");
            }
            return new(slots, skippedReferences);
        }

        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var slot) || slot < 0)
            {
                if (skipInvalidSlots)
                {
                    skippedReferences++;
                    continue;
                }
                throw new InvalidDataException($"Invalid slot index '{part}'.");
            }
            slots.Add(slot);
        }
        return new(slots, skippedReferences);
    }

    private static int CountSlotReferences(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? 0 : raw.Split(',', StringSplitOptions.RemoveEmptyEntries).Length;

    private sealed record ParsedSlots(IReadOnlyList<int> Slots, int SkippedReferences);

    private static bool ParseBool(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && (value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) || value.Trim() == "1");

    private static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>Result of a recovering order import.</summary>
public sealed record OrderXmlLoadResult(MpcOrder Order, int SkippedSlotReferences);
