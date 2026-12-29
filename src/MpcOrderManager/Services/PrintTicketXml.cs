using System.Xml.Linq;

namespace MpcOrderManager.Services;

public sealed record PrinterOption(XName Name, string DisplayName);

public sealed record PrinterFeature(XName Name, string DisplayName, IReadOnlyList<PrinterOption> Options);

/// <summary>Pure XML handling for Windows PrintCapabilities / PrintTicket documents.</summary>
public static class PrintTicketXml
{
    public static readonly XNamespace Psf = "http://schemas.microsoft.com/windows/2003/08/printing/printschemaframework";
    public static readonly XNamespace Psk = "http://schemas.microsoft.com/windows/2003/08/printing/printschemakeywords";
    public static readonly XName Duplex = Psk + "JobDuplexAllDocumentsContiguously";
    public static readonly XName MediaType = Psk + "PageMediaType";
    public static readonly XName InputBin = Psk + "PageInputBin";
    public static readonly XName TwoSidedLongEdge = Psk + "TwoSidedLongEdge";

    private static readonly XName PageMediaSize = Psk + "PageMediaSize";
    private static readonly XName PageOrientation = Psk + "PageOrientation";
    private static readonly XName PageBorderless = Psk + "PageBorderless";
    private static readonly XName JobPageOrder = Psk + "JobPageOrder";
    private static readonly XName StandardPageOrder = Psk + "Standard";
    private static readonly XName ReversePageOrder = Psk + "Reverse";

    private static readonly XName[] PrintSetupFeatures =
    [
        Psk + "JobInputBin",
        Psk + "DocumentInputBin",
        InputBin,
        MediaType,
        Psk + "PageOutputColor",
        Psk + "PageOutputQuality",
        Psk + "PageResolution",
    ];

    /// <summary>Order of common settings in Print setup; −1 leaves a feature in Advanced.</summary>
    public static int PrintSetupOrder(XName name) => Array.IndexOf(PrintSetupFeatures, name);

    // Paper size and orientation come from the PDF; the others rescale the page.
    private static readonly HashSet<XName> AppControlled =
    [
        PageMediaSize,
        PageOrientation,
        PageBorderless,
        Psk + "JobNUpAllDocumentsContiguously",
        Psk + "DocumentNUp",
        Psk + "PageScaling",
    ];

    public static IReadOnlyList<PrinterFeature> ParseCapabilities(string capabilitiesXml)
    {
        var root = XDocument.Parse(capabilitiesXml).Root;
        var result = new List<PrinterFeature>();
        if (root is null) return result;

        foreach (var feature in root.Elements(Psf + "Feature"))
        {
            var name = Resolve(feature, (string?)feature.Attribute("name"));
            if (name is null) continue;

            var options = new List<PrinterOption>();
            var valid = true;
            foreach (var option in feature.Elements(Psf + "Option"))
            {
                var optionName = Resolve(option, (string?)option.Attribute("name"));
                if (optionName is null) { valid = false; break; } // N-up and bpe:* features use unnamed options
                options.Add(new PrinterOption(optionName, DisplayNameOf(option) ?? optionName.LocalName));
            }

            if (!valid || options.Count == 0) continue;
            result.Add(new PrinterFeature(name, DisplayNameOf(feature) ?? name.LocalName, options));
        }

        return result;
    }

    public static IReadOnlyList<PrinterFeature> UserEditable(IReadOnlyList<PrinterFeature> features) =>
        features.Where(f => f.Options.Count >= 2 && !AppControlled.Contains(f.Name)).ToList();

    public static PrinterFeature? ReversePageOrderFeature(IReadOnlyList<PrinterFeature> capabilities)
    {
        foreach (var feature in capabilities)
        {
            if (feature.Name != JobPageOrder) continue;
            var standard = feature.Options.FirstOrDefault(o => o.Name == StandardPageOrder);
            var reverse = feature.Options.FirstOrDefault(o => o.Name == ReversePageOrder);
            if (standard is not null && reverse is not null)
                return feature with { Options = [standard, reverse] };
        }

        return null;
    }

    public static IReadOnlyDictionary<XName, XName> ReadSelections(string ticketXml)
    {
        var result = new Dictionary<XName, XName>();
        var root = XDocument.Parse(ticketXml).Root;
        if (root is null) return result;

        foreach (var feature in root.Elements(Psf + "Feature"))
        {
            var name = Resolve(feature, (string?)feature.Attribute("name"));
            if (name is null) continue;
            foreach (var option in feature.Elements(Psf + "Option"))
            {
                var optionName = Resolve(option, (string?)option.Attribute("name"));
                if (optionName is null) continue;
                result[name] = optionName;
                break;
            }
        }

        return result;
    }

    public static string BuildDelta(IReadOnlyDictionary<XName, XName> selections)
    {
        var prefixes = new Dictionary<XNamespace, string> { [Psf] = "psf" };
        string PrefixOf(XNamespace ns)
        {
            if (!prefixes.TryGetValue(ns, out var prefix))
            {
                prefix = "n" + (prefixes.Count - 1);
                prefixes[ns] = prefix;
            }
            return prefix;
        }

        string Qualified(XName name) => PrefixOf(name.Namespace) + ":" + name.LocalName;

        var root = new XElement(Psf + "PrintTicket", new XAttribute("version", "1"));
        foreach (var (feature, option) in selections)
        {
            root.Add(new XElement(Psf + "Feature",
                new XAttribute("name", Qualified(feature)),
                new XElement(Psf + "Option", new XAttribute("name", Qualified(option)))));
        }

        foreach (var (ns, prefix) in prefixes)
            root.Add(new XAttribute(XNamespace.Xmlns + prefix, ns.NamespaceName));

        return root.ToString(SaveOptions.DisableFormatting);
    }

    public static IReadOnlyDictionary<XName, XName> ForcedSelections(
        bool letter, bool landscape, IReadOnlyList<PrinterFeature> capabilities)
    {
        var candidates = new (XName Feature, XName Option)[]
        {
            (PageMediaSize, letter ? Psk + "NorthAmericaLetter" : Psk + "ISOA4"),
            (PageOrientation, landscape ? Psk + "Landscape" : Psk + "Portrait"),
            (PageBorderless, Psk + "None"),
        };

        var result = new Dictionary<XName, XName>();
        foreach (var (feature, option) in candidates)
        {
            var supported = capabilities.FirstOrDefault(f => f.Name == feature);
            if (supported is not null && supported.Options.Any(o => o.Name == option))
                result[feature] = option;
        }

        return result;
    }

    public static bool SupportsAutomaticTwoSided(IReadOnlyList<PrinterFeature> capabilities) =>
        capabilities.Any(f => f.Name == Duplex && f.Options.Any(o => o.Name == TwoSidedLongEdge));

    /// <summary>The driver selections a print flow needs, limited to what the printer offers.</summary>
    public static IReadOnlyDictionary<XName, XName> FlowSelections(
        PrintFlow flow, IReadOnlyList<PrinterFeature> capabilities)
    {
        var result = new Dictionary<XName, XName>();

        void Select(XName feature, Func<PrinterOption, bool> match)
        {
            var option = capabilities.FirstOrDefault(f => f.Name == feature)?.Options.FirstOrDefault(match);
            if (option is not null) result[feature] = option.Name;
        }

        var automatic = flow == PrintFlow.AutomaticTwoSided;
        Select(Duplex, o => o.Name == (automatic ? TwoSidedLongEdge : Psk + "OneSided"));
        if (automatic)
        {
            Select(MediaType, o => o.Name == Psk + "Plain");
            // ET-8500: automatic duplex only feeds plain paper from the lower cassette.
            Select(InputBin, o => o.Name.LocalName == "Cassette2");
        }

        return result;
    }

    private static XName? Resolve(XElement scope, string? qname)
    {
        if (qname is null) return null;
        var colon = qname.IndexOf(':');
        if (colon < 0) return null;
        var ns = scope.GetNamespaceOfPrefix(qname[..colon]);
        return ns is null ? null : ns + qname[(colon + 1)..];
    }

    private static string? DisplayNameOf(XElement element)
    {
        foreach (var property in element.Elements(Psf + "Property"))
        {
            if (Resolve(property, (string?)property.Attribute("name")) != Psk + "DisplayName") continue;
            var text = property.Element(Psf + "Value")?.Value.Trim();
            return string.IsNullOrEmpty(text) ? null : text;
        }

        return null;
    }
}
