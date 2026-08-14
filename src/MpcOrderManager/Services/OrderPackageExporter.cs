using MpcOrderManager.Models;

namespace MpcOrderManager.Services;

/// <summary>
/// Writes an order out as a folder the mpc-autofill desktop tool can be pointed straight at:
///
/// <code>
/// &lt;package&gt;/
///     order.xml
///     cards/
///         Mana Vault (1AbC…).png     &lt;- pre-populated Drive images
///         My Custom Alter.png        &lt;- user-supplied replacements
/// </code>
///
/// The tool resolves images as <c>&lt;working dir&gt;/cards/&lt;sanitised name&gt;</c> and skips
/// downloading anything already present there, so shipping the folder alongside the XML turns an
/// export into an offline, ready-to-run project. Custom images additionally get
/// <c>&lt;sourceType&gt;Local File&lt;/sourceType&gt;</c> in the XML so the tool never looks at Drive
/// for them at all.
/// </summary>
public sealed class OrderPackageExporter(ImageCache imageCache)
{
    public const string CardsFolderName = "cards";
    public const string OrderFileName = "order.xml";

    public sealed record Progress(int Completed, int Total, string CurrentItem);

    public sealed record Result(string Directory, int CustomImages, int DownloadedImages, int FailedImages)
    {
        public bool HasFailures => FailedImages > 0;
    }

    /// <summary>
    /// Builds the package at <paramref name="destinationDirectory"/>, copying custom images and
    /// fetching the rest. Images that cannot be retrieved are reported rather than thrown, so a
    /// couple of dead Drive links still leave a usable package the user can fill in by hand.
    /// </summary>
    public async Task<Result> ExportAsync(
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
        var downloaded = 0;
        var failed = 0;

        var work = BuildWorkList(order, taken);
        var completed = 0;

        foreach (var item in work)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new Progress(completed, work.Count, item.FileName));

            var target = Path.Combine(cardsDirectory, item.FileName);

            if (item.SourcePath is not null)
            {
                try
                {
                    File.Copy(item.SourcePath, target, overwrite: true);
                    customImages++;
                }
                catch (Exception)
                {
                    // The user may have moved or deleted the image since choosing it.
                    failed++;
                }
            }
            else
            {
                if (await CopyFromCacheAsync(item.DriveId!, target, cancellationToken).ConfigureAwait(false))
                {
                    downloaded++;
                }
                else
                {
                    failed++;
                }
            }

            completed++;
        }

        progress?.Report(new Progress(completed, work.Count, "Done"));
        return new Result(destinationDirectory, customImages, downloaded, failed);
    }

    private async Task<bool> CopyFromCacheAsync(string driveId, string target, CancellationToken cancellationToken)
    {
        try
        {
            var cached = await imageCache.GetFullImageAsync(driveId, cancellationToken).ConfigureAwait(false);
            if (cached is null)
            {
                return false;
            }

            File.Copy(cached, target, overwrite: true);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal sealed record WorkItem(string FileName, string? SourcePath, string? DriveId);

    /// <summary>
    /// One entry per distinct image in the order — deduplicated, because a 200-card order
    /// typically uses far fewer distinct images and each only needs downloading once.
    /// </summary>
    private static List<WorkItem> BuildWorkList(MpcOrder order, HashSet<string> taken)
    {
        var items = CustomImageWorkList(order, taken);
        var seenDrive = new HashSet<string>(StringComparer.Ordinal);

        foreach (var slot in order.Slots)
        {
            if (!slot.HasCustomFrontImage)
            {
                AddDriveImage(items, taken, seenDrive, slot.FrontId, slot.FrontName);
            }

            if (slot.HasCustomBack)
            {
                AddDriveImage(items, taken, seenDrive, slot.BackId!, slot.BackName);
            }
        }

        // The global cardback is referenced by every plain slot but appears in no <card> entry.
        if (!string.IsNullOrWhiteSpace(order.CardbackId))
        {
            AddDriveImage(items, taken, seenDrive, order.CardbackId, null);
        }

        return items;
    }

    /// <summary>
    /// One entry per distinct custom (locally supplied) front image in the order, named the
    /// same way a full package export would — shared with <see cref="ProjectSerializer"/> so a
    /// saved project's <c>images/</c> folder uses identical file names to a package's
    /// <c>cards/</c> folder.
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
                items.Add(new WorkItem(name, slot.CustomFrontImagePath, null));
            }
        }

        return items;
    }

    private static void AddDriveImage(
        List<WorkItem> items,
        HashSet<string> taken,
        HashSet<string> seen,
        string driveId,
        string? name)
    {
        if (string.IsNullOrWhiteSpace(driveId) || !seen.Add(driveId))
        {
            return;
        }

        // Matches the tool's own "{stem} ({id}).{ext}" convention, which is what it looks for
        // second (and what its own downloads produce), so the file is recognised as cached.
        var fileName = FilenameSanitizer.MakeUnique(
            FilenameSanitizer.DriveImageFileName(
                string.IsNullOrWhiteSpace(name) ? driveId + ".png" : name,
                driveId),
            taken);

        items.Add(new WorkItem(fileName, null, driveId));
    }
}
