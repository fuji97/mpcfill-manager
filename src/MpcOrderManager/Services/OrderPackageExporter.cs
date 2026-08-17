using MpcOrderManager.Models;

namespace MpcOrderManager.Services;

/// <summary>Thrown before writing when custom image files are unavailable.</summary>
public sealed class CustomImagePreflightException(IReadOnlyList<string> paths) : IOException(
    "The following custom image files are unavailable: " + string.Join(", ", paths))
{
    public IReadOnlyList<string> Paths { get; } = paths;
}

/// <summary>A collision-safe filename mapping shared by XML and copy operations.</summary>
public sealed class CustomImageExportPlan
{
    private readonly Dictionary<string, string> _names;
    internal CustomImageExportPlan(Dictionary<string, string> names, IReadOnlyList<OrderPackageExporter.WorkItem> items)
    {
        _names = names;
        Items = items;
    }

    internal IReadOnlyList<OrderPackageExporter.WorkItem> Items { get; }
    public string FileNameFor(CardSlot slot) => _names[slot.CustomFrontImagePath!];
    public string FileNameFor(MpcOrder order) => _names[order.CustomCardbackImagePath!];
}

/// <summary>Writes a complete, self-consistent mpc-autofill package.</summary>
public sealed class OrderPackageExporter
{
    public const string CardsFolderName = "cards";
    public const string OrderFileName = "order.xml";
    public sealed record Progress(int Completed, int Total, string CurrentItem);
    public sealed record Result(string Directory, int CustomImages, int FailedImages)
    {
        public bool HasFailures => FailedImages > 0;
    }
    internal sealed record WorkItem(string FileName, string SourcePath);

    public Task<Result> ExportAsync(MpcOrder order, string destinationDirectory,
        IProgress<Progress>? progress = null, CancellationToken cancellationToken = default)
    {
        var plan = CreatePlan(order);
        Preflight(plan);
        var parent = Path.GetDirectoryName(Path.GetFullPath(destinationDirectory))!;
        var staging = Path.Combine(parent, $".{Path.GetFileName(destinationDirectory)}.staging-{Guid.NewGuid():N}");
        try
        {
            var cards = Path.Combine(staging, CardsFolderName);
            Directory.CreateDirectory(cards);
            for (var i = 0; i < plan.Items.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = plan.Items[i];
                progress?.Report(new Progress(i, plan.Items.Count, item.FileName));
                File.Copy(item.SourcePath, Path.Combine(cards, item.FileName));
            }
            OrderXmlSerializer.Save(order, Path.Combine(staging, OrderFileName), plan);
            ValidatePackage(staging, plan);
            ReplaceDirectory(staging, destinationDirectory);
            progress?.Report(new Progress(plan.Items.Count, plan.Items.Count, "Done"));
            return Task.FromResult(new Result(destinationDirectory, plan.Items.Count, 0));
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    internal static CustomImageExportPlan CreatePlan(MpcOrder order)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<WorkItem>();
        void Add(string path, string preferred)
        {
            if (names.ContainsKey(path)) return;
            var name = FilenameSanitizer.MakeUnique(preferred, taken);
            names[path] = name;
            items.Add(new WorkItem(name, path));
        }
        foreach (var slot in order.Slots.Where(s => s.HasCustomFrontImage))
            Add(slot.CustomFrontImagePath!, OrderXmlSerializer.LocalFileName(slot));
        if (order.HasCustomCardback) Add(order.CustomCardbackImagePath!, OrderXmlSerializer.LocalFileName(order));
        return new CustomImageExportPlan(names, items);
    }

    internal static void Preflight(CustomImageExportPlan plan)
    {
        var missing = plan.Items.Where(i => !File.Exists(i.SourcePath) || new FileInfo(i.SourcePath).Length == 0)
            .Select(i => i.SourcePath).ToList();
        if (missing.Count > 0) throw new CustomImagePreflightException(missing);
    }

    private static void ValidatePackage(string directory, CustomImageExportPlan plan)
    {
        var doc = System.Xml.Linq.XDocument.Load(Path.Combine(directory, OrderFileName));
        var ids = doc.Descendants("card").Where(c => c.Element("sourceType")?.Value == OrderXmlSerializer.LocalFileSourceType)
            .Select(c => c.Element("id")?.Value).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids)
            if (!File.Exists(Path.Combine(directory, CardsFolderName, id!))) throw new InvalidDataException($"Package XML references missing image '{id}'.");
        foreach (var item in plan.Items)
            if (!File.Exists(Path.Combine(directory, CardsFolderName, item.FileName))) throw new InvalidDataException("Package image copy failed.");
    }

    internal static void ReplaceDirectory(string staging, string destination)
    {
        var backup = destination + ".backup-" + Guid.NewGuid().ToString("N");
        var hadDestination = Directory.Exists(destination);
        try
        {
            if (hadDestination) Directory.Move(destination, backup);
            Directory.Move(staging, destination);
            if (hadDestination) Directory.Delete(backup, recursive: true);
        }
        catch
        {
            if (!Directory.Exists(destination) && hadDestination && Directory.Exists(backup)) Directory.Move(backup, destination);
            throw;
        }
    }
}
