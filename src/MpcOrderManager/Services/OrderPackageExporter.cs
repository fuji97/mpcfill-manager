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
    public string FileNameForCustomBack(CardSlot slot) => _names[slot.CustomBackImagePath!];
    public string FileNameFor(MpcOrder order) => _names[order.CustomCardbackImagePath!];
    public string FileNameFor(CardBack back) => _names[back.CustomImagePath!];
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
        // Resolved first so the plan, XML and validation all see the same per-card backs.
        order = order.WithResolvedBacks();
        var plan = CreatePlan(order);
        Preflight(plan);
        var destination = Path.GetFullPath(destinationDirectory);
        // FolderPicker always gives us an existing folder.  Staging beside that folder requires
        // write access to its parent (which a user may not have, even when they can write inside
        // the chosen folder), and replacing the whole folder could remove unrelated files.
        // Stage the package contents inside an existing destination and replace only the two
        // files/directories owned by a package.  A new destination can still use the atomic
        // directory swap below.
        var stageInsideDestination = Directory.Exists(destination);
        var parent = Path.GetDirectoryName(destination)!;
        var staging = stageInsideDestination
            ? Path.Combine(destination, $".mpc-package.staging-{Guid.NewGuid():N}")
            : Path.Combine(parent, $".{Path.GetFileName(destination)}.staging-{Guid.NewGuid():N}");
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
            OrderXmlSerializer.Save(
                order,
                Path.Combine(staging, OrderFileName),
                plan,
                useCustomCardbackPlaceholderId: true);
            ValidatePackage(staging, plan, order);
            if (stageInsideDestination)
                ReplacePackageContents(staging, destination);
            else
                ReplaceDirectory(staging, destination);
            progress?.Report(new Progress(plan.Items.Count, plan.Items.Count, "Done"));
            return Task.FromResult(new Result(destination, plan.Items.Count, 0));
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
            // Defensive: a slot\'s custom image path could be attacker-controlled. Strip any
            // directory components and reject empty / dot / dot-dot names so the resulting
            // work-item is always a plain file name that lands under cards/.
            var safePreferred = Path.GetFileName(preferred);
            if (string.IsNullOrEmpty(safePreferred) || safePreferred == "." || safePreferred == "..")
            {
                safePreferred = "__custom";
            }
            var name = FilenameSanitizer.MakeUnique(safePreferred, taken);
            names[path] = name;
            items.Add(new WorkItem(name, path));
        }
        foreach (var slot in order.Slots.Where(s => s.HasCustomFrontImage))
            Add(slot.CustomFrontImagePath!, OrderXmlSerializer.LocalFileName(slot));
        foreach (var slot in order.Slots.Where(s => s.HasCustomBackImage))
            Add(slot.CustomBackImagePath!, OrderXmlSerializer.LocalBackFileName(slot));
        if (order.HasCustomCardback) Add(order.CustomCardbackImagePath!, OrderXmlSerializer.LocalFileName(order));
        foreach (var back in order.GroupBacks.Values.Where(b => b.HasCustomImage))
            Add(back.CustomImagePath!, OrderXmlSerializer.LocalFileName(back));
        return new CustomImageExportPlan(names, items);
    }

    internal static void Preflight(CustomImageExportPlan plan)
    {
        var missing = plan.Items.Where(i => !File.Exists(i.SourcePath) || new FileInfo(i.SourcePath).Length == 0)
            .Select(i => i.SourcePath).ToList();
        if (missing.Count > 0) throw new CustomImagePreflightException(missing);
    }

    private static void ValidatePackage(string directory, CustomImageExportPlan plan, MpcOrder expectedOrder)
    {
        var doc = System.Xml.Linq.XDocument.Load(Path.Combine(directory, OrderFileName));

        // Parse applies the format's slot invariants: fronts must cover every zero-based slot
        // exactly once and the declared quantity must match. Do this before replacing an existing
        // destination so a partial/malformed order can never be published as a successful package.
        var parsed = OrderXmlSerializer.Parse(doc, OrderFileName);
        if (parsed.Quantity != expectedOrder.Quantity)
            throw new InvalidDataException("Package XML does not contain the complete order slot set.");

        var exportedCardback = doc.Root?.Element("cardback")?.Value;
        if (!string.Equals(exportedCardback, expectedOrder.CardbackId, StringComparison.Ordinal))
            throw new InvalidDataException("Package XML does not contain the global cardback placeholder id.");

        var ids = doc.Descendants("card").Where(c => c.Element("sourceType")?.Value == OrderXmlSerializer.LocalFileSourceType)
            .Select(c => c.Element("id")?.Value).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids)
            if (!File.Exists(Path.Combine(directory, id!))) throw new InvalidDataException($"Package XML references missing image '{id}'.");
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
        }
        catch
        {
            if (!Directory.Exists(destination) && hadDestination && Directory.Exists(backup)) Directory.Move(backup, destination);
            throw;
        }
        finally
        {
            // Best-effort cleanup. We do not raise from the finally block, but we also do not
            // report the publish as failed when the only thing left to do is remove a backup.
            if (hadDestination)
            {
                TryDeleteDirectory(backup);
            }
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    /// <summary>
    /// Commits a staged package into an existing user-selected directory without requiring write
    /// access to its parent or disturbing files outside the package.  The old package contents
    /// are kept in a sibling backup within the selected folder until both replacements succeed.
    /// </summary>
    internal static void ReplacePackageContents(string staging, string destination)
    {
        var backup = Path.Combine(destination, $".mpc-package.backup-{Guid.NewGuid():N}");
        var destinationCards = Path.Combine(destination, CardsFolderName);
        var destinationOrder = Path.Combine(destination, OrderFileName);
        var stagedCards = Path.Combine(staging, CardsFolderName);
        var stagedOrder = Path.Combine(staging, OrderFileName);
        var backupCards = Path.Combine(backup, CardsFolderName);
        var backupOrder = Path.Combine(backup, OrderFileName);
        var movedCards = false;
        var movedOrder = false;
        var hadBackup = false;

        Directory.CreateDirectory(backup);
        hadBackup = true;
        try
        {
            if (Directory.Exists(destinationCards)) Directory.Move(destinationCards, backupCards);
            if (File.Exists(destinationOrder)) File.Move(destinationOrder, backupOrder);

            Directory.Move(stagedCards, destinationCards);
            movedCards = true;
            File.Move(stagedOrder, destinationOrder);
            movedOrder = true;
            Directory.Delete(backup, recursive: true);
            hadBackup = false;
        }
        catch
        {
            if (movedOrder && File.Exists(destinationOrder)) File.Delete(destinationOrder);
            if (movedCards && Directory.Exists(destinationCards)) Directory.Delete(destinationCards, recursive: true);
            if (File.Exists(backupOrder)) File.Move(backupOrder, destinationOrder);
            if (Directory.Exists(backupCards)) Directory.Move(backupCards, destinationCards);
            throw;
        }
        finally
        {
            if (hadBackup)
            {
                TryDeleteDirectory(backup);
            }
        }
    }
}
