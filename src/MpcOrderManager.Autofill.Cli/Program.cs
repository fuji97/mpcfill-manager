using MpcOrderManager.Autofill;
using MpcOrderManager.Models;
using MpcOrderManager.Services;

var arguments = args.ToList();
var orderPath = OptionValue(arguments, "--order");
var projectPath = OptionValue(arguments, "--project");
if ((string.IsNullOrWhiteSpace(orderPath) == string.IsNullOrWhiteSpace(projectPath))
    || !File.Exists(orderPath ?? projectPath))
{
    Console.Error.WriteLine("Usage: dotnet run --project src/MpcOrderManager.Autofill.Cli -- (--order <order.xml> | --project <project.mpcproj>) [--dry-run] [--anonymous] [--non-interactive]");
    return 64;
}

var inputPath = Path.GetFullPath(orderPath ?? projectPath!);
using var projectExtraction = projectPath is null ? null : new TemporaryDirectory();
var (order, skippedSlotReferences) = projectPath is not null
    ? (ProjectSerializer.Load(inputPath, projectExtraction!.Path).Order, 0)
    : LoadOrder(inputPath);
var anonymous = arguments.Contains("--anonymous", StringComparer.OrdinalIgnoreCase);
var nonInteractive = arguments.Contains("--non-interactive", StringComparer.OrdinalIgnoreCase);
var options = new AutofillOptions(
    AutoSaveThreshold: anonymous ? null : 5,
    ImagePostProcessing: new ImagePostProcessingOptions());
var plans = AutofillPreflight.Build(order, options);
Console.WriteLine($"Loaded {order.Quantity} cards from {Path.GetFileName(inputPath)}.");
if (skippedSlotReferences > 0)
    Console.WriteLine($"Skipped {skippedSlotReferences} invalid slot reference(s).");
Console.WriteLine($"Prepared {plans.Count} project(s) with {plans.Sum(plan => plan.ImageRequests.Count)} unique image request(s).");
if (anonymous)
    Console.WriteLine("Anonymous mode enabled: the new-project flow will not pause for sign-in.");

if (arguments.Contains("--dry-run", StringComparer.OrdinalIgnoreCase))
{
    Console.WriteLine("Dry run complete. No browser, image download, or remote project was created.");
    return 0;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

using var cache = new ImageCache();
var engine = new AutofillEngine();
var result = await engine.RunAsync(
    order,
    options,
    new ConsoleAutofillImageSource(cache, Path.GetDirectoryName(inputPath)!),
    new ConsoleProgress(),
    new ConsoleInteraction(nonInteractive),
    cancellation.Token);

Console.WriteLine(result.Completed
    ? "Autofill reached the browser review page. Cart and checkout were not automated."
    : result.Error ?? "Autofill cancelled.");
return result.Completed ? 0 : result.Cancelled ? 2 : 1;

static (MpcOrder Order, int SkippedSlotReferences) LoadOrder(string path)
{
    var loaded = OrderXmlSerializer.LoadSkippingInvalidSlots(path);
    return (loaded.Order, loaded.SkippedSlotReferences);
}

static string? OptionValue(IReadOnlyList<string> values, string option)
{
    for (var index = 0; index + 1 < values.Count; index++)
    {
        if (string.Equals(values[index], option, StringComparison.OrdinalIgnoreCase))
            return values[index + 1];
    }
    return null;
}

sealed class ConsoleAutofillImageSource(ImageCache cache, string orderDirectory) : IAutofillImageSource
{
    public async Task<string?> ResolveAsync(CardSlot? slot, MpcOrder order, string imageId, string? displayName,
        CancellationToken cancellationToken)
    {
        var packagedPath = Path.GetFullPath(Path.Combine(orderDirectory,
            imageId.Replace('/', Path.DirectorySeparatorChar)));
        if (IsWithinDirectory(packagedPath, orderDirectory) && File.Exists(packagedPath))
            return packagedPath;

        var cardsDirectory = Path.Combine(orderDirectory, "cards");
        if (Directory.Exists(cardsDirectory))
        {
            var packagedBack = Directory.EnumerateFiles(cardsDirectory, $"* ({imageId}).*").FirstOrDefault();
            if (packagedBack is not null)
                return packagedBack;
        }

        if (slot?.HasCustomFrontImage == true && string.Equals(slot.FrontId, imageId, StringComparison.Ordinal))
            return slot.CustomFrontImagePath;
        if (slot is null && order.HasCustomCardback && string.Equals(order.CardbackId, imageId, StringComparison.Ordinal))
            return order.CustomCardbackImagePath;
        return await cache.GetFullImageAsync(imageId, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsWithinDirectory(string path, string directory)
    {
        var relative = Path.GetRelativePath(directory, path);
        return !relative.Equals("..", StringComparison.Ordinal)
               && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}

sealed class TemporaryDirectory : IDisposable
{
    public TemporaryDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mpc-autofill-cli", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        if (Directory.Exists(Path))
            Directory.Delete(Path, recursive: true);
    }
}

sealed class ConsoleProgress : IProgress<AutofillProgress>
{
    public void Report(AutofillProgress value)
    {
        var uploadCompleted = value.Uploaded + value.UploadSkipped;
        Console.WriteLine(
            $"[{value.Phase}] {value.Message} | "
            + $"prepare {value.Downloaded}/{value.DownloadTotal} ({value.PreparationState}) | "
            + $"upload {uploadCompleted}/{value.UploadTotal} ({value.UploadState})");
    }
}

sealed class ConsoleInteraction(bool nonInteractive) : IAutofillInteraction
{
    public Task WaitForUserAsync(string title, string instructions, CancellationToken cancellationToken)
    {
        if (nonInteractive)
            throw new InvalidOperationException($"{title}: {instructions}");
        Console.WriteLine();
        Console.WriteLine(title);
        Console.WriteLine(instructions);
        Console.Write("Press Enter to continue, or Ctrl+C to cancel: ");
        return Task.Run(Console.ReadLine, cancellationToken);
    }

    public async Task<AutofillFailureAction> ResolveFailureAsync(string title, string message, CancellationToken cancellationToken)
    {
        if (nonInteractive)
        {
            Console.WriteLine($"{title}: {message}");
            return AutofillFailureAction.Stop;
        }
        Console.WriteLine();
        Console.WriteLine($"{title}: {message}");
        Console.Write("Choose [R]etry, [S]kip, or s[T]op: ");
        var choice = await Task.Run(Console.ReadLine, cancellationToken);
        return choice?.Trim().ToUpperInvariant() switch
        {
            "R" or "RETRY" => AutofillFailureAction.Retry,
            "S" or "SKIP" => AutofillFailureAction.Skip,
            _ => AutofillFailureAction.Stop,
        };
    }
}
