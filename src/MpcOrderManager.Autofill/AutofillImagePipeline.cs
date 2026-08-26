using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;
using MpcOrderManager.Models;

namespace MpcOrderManager.Autofill;

internal sealed record PreparedAutofillImage(
    string Key,
    string Name,
    string Path,
    IReadOnlyList<int> Slots);

/// <summary>
/// Starts a bounded set of image producers immediately and exposes their results in the
/// deterministic request order chosen by the consumer.
/// </summary>
internal sealed class AutofillImagePipeline : IAsyncDisposable
{
    internal const int MaxConcurrency = 8;

    private readonly CancellationTokenSource _cancellation;
    private readonly IReadOnlyDictionary<string, Task<PreparedAutofillImage>> _tasksByKey;
    private readonly Task[] _tasks;
    private readonly SemaphoreSlim _limit = new(MaxConcurrency, MaxConcurrency);
    private readonly string? _temporaryDirectory;
    private int _disposed;

    public AutofillImagePipeline(AutofillProjectPlan plan, IAutofillImageSource source,
        ImagePostProcessingOptions? processing, AutofillProgressTracker progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(progress);

        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (processing?.Enabled == true)
        {
            _temporaryDirectory = Path.Combine(
                Path.GetTempPath(), "mpc-order-manager", "autofill", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_temporaryDirectory);
        }

        progress.StartPreparation();
        var tasks = new Dictionary<string, Task<PreparedAutofillImage>>(StringComparer.Ordinal);
        for (var index = 0; index < plan.ImageRequests.Count; index++)
        {
            var request = plan.ImageRequests[index];
            var outputIndex = index;
            tasks.Add(request.Key, Task.Run(
                () => PrepareAsync(plan.Order, request, outputIndex, source, processing, progress, _cancellation.Token),
                CancellationToken.None));
        }

        _tasksByKey = tasks;
        _tasks = tasks.Values.Cast<Task>().ToArray();
    }

    internal string? TemporaryDirectory => _temporaryDirectory;

    public Task<PreparedAutofillImage> GetAsync(AutofillImageRequest request) =>
        _tasksByKey.TryGetValue(request.Key, out var task)
            ? task
            : throw new KeyNotFoundException($"Image request '{request.Key}' is not part of this pipeline.");

    private async Task<PreparedAutofillImage> PrepareAsync(MpcOrder order, AutofillImageRequest request,
        int outputIndex, IAutofillImageSource source, ImagePostProcessingOptions? processing,
        AutofillProgressTracker progress, CancellationToken token)
    {
        var name = request.Name ?? request.Id;
        await _limit.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            progress.Preparing(name);
            var path = await source.ResolveAsync(
                request.Slot, order, request.Id, request.Name, token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                throw new InvalidOperationException($"Could not prepare image '{name}'.");

            var preparedPath = ProcessImage(path, processing, _temporaryDirectory, outputIndex, token);
            progress.Prepared(name);
            return new(request.Key, name, preparedPath, request.Slots);
        }
        catch (OperationCanceledException)
        {
            progress.PreparationCancelled();
            throw;
        }
        catch (Exception ex)
        {
            progress.PreparationFailed(name, ex.Message);
            throw;
        }
        finally
        {
            _limit.Release();
        }
    }

    internal static string ProcessImage(string sourcePath, ImagePostProcessingOptions? options,
        string? temporaryDirectory, int outputIndex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var info = Image.Identify(sourcePath)
            ?? throw new InvalidDataException($"'{Path.GetFileName(sourcePath)}' is not a supported image.");

        if (options?.Enabled != true)
            return sourcePath;

        var maximumWidth = (int)Math.Floor(
            MpcCardDimensions.FullBleedWidth * options.MaxDpi / 300d);
        var maximumHeight = (int)Math.Floor(
            MpcCardDimensions.FullBleedHeight * options.MaxDpi / 300d);
        if (info.Width <= maximumWidth && info.Height <= maximumHeight)
            return sourcePath;

        if (string.IsNullOrWhiteSpace(temporaryDirectory))
            throw new InvalidOperationException("A temporary directory is required for processed images.");

        cancellationToken.ThrowIfCancellationRequested();
        using var image = Image.Load(sourcePath);
        image.Mutate(context => context.Resize(new ResizeOptions
        {
            Mode = ResizeMode.Max,
            Size = new Size(maximumWidth, maximumHeight),
            Sampler = KnownResamplers.Lanczos3,
        }));
        cancellationToken.ThrowIfCancellationRequested();

        var destination = Path.Combine(temporaryDirectory, $"{outputIndex:D4}.png");
        var temporary = destination + ".tmp";
        try
        {
            image.SaveAsPng(temporary);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
            return destination;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        _cancellation.Cancel();
        try
        {
            await Task.WhenAll(_tasks).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The consumer receives the actionable exception. Disposal observes every remaining
            // producer so no background task can become unobserved.
        }
        finally
        {
            _cancellation.Dispose();
            _limit.Dispose();
            if (_temporaryDirectory is not null && Directory.Exists(_temporaryDirectory))
                Directory.Delete(_temporaryDirectory, recursive: true);
        }
    }
}
