using MpcOrderManager.Models;

namespace MpcOrderManager.Services;

/// <summary>
/// Writes an order out as a folder the mpc-autofill desktop tool can be pointed straight at:
///
/// <code>
/// &lt;package&gt;/
///     order.xml
///     cards/
///         My Custom Alter.png        &lt;- user-supplied replacements only
/// </code>
///
/// Drive-backed images are deliberately **not** downloaded here — the desktop tool already
/// fetches those itself from <c>order.xml</c> on its own first run, so duplicating that work
/// would just mean downloading the whole deck twice (once into <see cref="ImageCache"/> for
/// on-screen previews, once again into the package). Only custom local images need shipping,
/// since they have no Drive id for the tool to fall back to — this includes the order's custom
/// global back (<see cref="MpcOrder.CustomCardbackImagePath"/>), not just slot fronts. The tool
/// resolves images as <c>&lt;working dir&gt;/cards/&lt;sanitised name&gt;</c> and skips
/// downloading anything already present there; custom front images additionally get
/// <c>&lt;sourceType&gt;Local File&lt;/sourceType&gt;</c> in the XML so the tool never looks at
/// Drive for them at all, while a custom back is written as a plain filename the same way it
/// resolves from <c>cards/</c> regardless of face.
/// </summary>
public sealed class OrderPackageExporter
{
    public const string CardsFolderName = "cards";
    public const string OrderFileName = "order.xml";

    public sealed record Progress(int Completed, int Total, string CurrentItem);

    public sealed record Result(string Directory, int CustomImages, int FailedImages)
    {
        public bool HasFailures => FailedImages > 0;
    }

    /// <summary>
    /// Builds the package at <paramref name="destinationDirectory"/>, copying only the order's
    /// custom local images. Images that cannot be copied are reported rather than thrown, so a
    /// custom file the user has since moved or deleted still leaves a usable package.
    /// </summary>
    public Task<Result> ExportAsync(
        MpcOrder order,
        string destinationDirectory,
        IProgress<Progress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destinationDirectory);
        var cardsDirectory = Path.Combine(destinationDirectory, CardsFolderName);
        Directory.CreateDirectory(cardsDirectory);

        OrderXmlSerializer.Save(order, Path.Combine(destinationDirectory, OrderFileName));

        // Names must be unique within cards/ — two different cards can sanitise to the same
        // string, and one silently overwriting the other would print the wrong card.
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var customImages = 0;
        var failed = 0;

        var work = CustomImageWorkList(order, taken);
        var completed = 0;

        foreach (var item in work)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new Progress(completed, work.Count, item.FileName));

            var target = Path.Combine(cardsDirectory, item.FileName);

            try
            {
                File.Copy(item.SourcePath!, target, overwrite: true);
                customImages++;
            }
            catch (Exception)
            {
                // The user may have moved or deleted the image since choosing it.
                failed++;
            }

            completed++;
        }

        progress?.Report(new Progress(completed, work.Count, "Done"));
        return Task.FromResult(new Result(destinationDirectory, customImages, failed));
    }

    internal sealed record WorkItem(string FileName, string? SourcePath);

    /// <summary>
    /// One entry per distinct custom (locally supplied) image in the order — slot fronts plus
    /// the order's custom global back, if set — named the same way a full package export would.
    /// Shared with <see cref="ProjectSerializer"/> so a saved project's <c>images/</c> folder
    /// uses identical file names to a package's <c>cards/</c> folder.
    /// </summary>
    internal static List<WorkItem> CustomImageWorkList(MpcOrder order, HashSet<string> taken)
    {
        var items = new List<WorkItem>();
        var seenCustom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var slot in order.Slots)
        {
            if (!slot.HasCustomFrontImage)
            {
                continue;
            }

            // Two slots sharing one custom image resolve to a single file, and the XML
            // groups them into one <card> entry, so the names must agree.
            if (!seenCustom.ContainsKey(slot.CustomFrontImagePath!))
            {
                var name = FilenameSanitizer.MakeUnique(OrderXmlSerializer.LocalFileName(slot), taken);
                seenCustom[slot.CustomFrontImagePath!] = name;
                items.Add(new WorkItem(name, slot.CustomFrontImagePath));
            }
        }

        if (order.HasCustomCardback)
        {
            var backName = FilenameSanitizer.MakeUnique(OrderXmlSerializer.LocalFileName(order), taken);
            items.Add(new WorkItem(backName, order.CustomCardbackImagePath));
        }

        return items;
    }
}
