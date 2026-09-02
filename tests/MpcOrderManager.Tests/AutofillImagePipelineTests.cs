using System.Collections.Concurrent;
using MpcOrderManager.Autofill;
using MpcOrderManager.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace MpcOrderManager.Tests;

public sealed class AutofillImagePipelineTests
{
    [Fact]
    public async Task Preparation_IsBoundedAtEightWorkers()
    {
        using var files = new TestImageDirectory();
        var requests = CreateRequests(12);
        var source = new GatedImageSource(files.ImagePath, expectedConcurrent: 8);
        var progress = new AutofillProgressTracker(null, 1, 1, requests.Count, 12);
        var plan = new AutofillProjectPlan(1, 1, new MpcOrder(), requests);

        await using var pipeline = new AutofillImagePipeline(plan, source, null, progress, CancellationToken.None);
        await source.ExpectedConcurrencyReached.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(AutofillImagePipeline.MaxConcurrency, source.MaximumConcurrency);
        source.ReleaseAll();
        foreach (var request in requests)
            await pipeline.GetAsync(request);
    }

    [Fact]
    public async Task Consumer_KeepsRequestOrderAndStartsBeforeAllPreparationCompletes()
    {
        using var files = new TestImageDirectory();
        var requests = CreateRequests(3);
        var source = new IndividuallyGatedImageSource(files.ImagePath, requests.Select(x => x.Id));
        var progress = new AutofillProgressTracker(null, 1, 1, requests.Count, 3);
        var plan = new AutofillProjectPlan(1, 1, new MpcOrder(), requests);

        await using var pipeline = new AutofillImagePipeline(plan, source, null, progress, CancellationToken.None);
        await source.AllStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        source.Release(requests[1].Id);
        var first = pipeline.GetAsync(requests[0]);
        await Task.Delay(50);
        Assert.False(first.IsCompleted);

        source.Release(requests[0].Id);
        Assert.Equal(requests[0].Key, (await first).Key);
        Assert.False(pipeline.GetAsync(requests[2]).IsCompleted);
        Assert.Equal(requests[1].Key, (await pipeline.GetAsync(requests[1])).Key);

        source.Release(requests[2].Id);
        Assert.Equal(requests[2].Key, (await pipeline.GetAsync(requests[2])).Key);
    }

    [Fact]
    public async Task BackPreparation_StartsWhileFrontConsumerIsStillWaiting()
    {
        using var files = new TestImageDirectory();
        var requests = new List<AutofillImageRequest>
        {
            new("front:first", null, "front-first", "First front", [0]),
            new("front:second", null, "front-second", "Second front", [1]),
            new("back:shared", null, "back-shared", "Shared back", [0, 1]),
        };
        var source = new IndividuallyGatedImageSource(files.ImagePath, requests.Select(x => x.Id));
        var progress = new AutofillProgressTracker(null, 1, 1, requests.Count, 4);
        var plan = new AutofillProjectPlan(1, 1, new MpcOrder(), requests);

        await using var pipeline = new AutofillImagePipeline(plan, source, null, progress, CancellationToken.None);
        var firstFront = pipeline.GetAsync(requests[0]);
        await source.AllStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("back-shared", source.StartedIds);
        Assert.False(firstFront.IsCompleted);

        foreach (var request in requests) source.Release(request.Id);
        await Task.WhenAll(requests.Select(pipeline.GetAsync));
    }

    [Fact]
    public async Task Processing_DownscalesToConfiguredDpiAndDeletesRunDirectory()
    {
        using var files = new TestImageDirectory(width: 2448, height: 3330);
        var request = Assert.Single(CreateRequests(1));
        var source = new ImmediateImageSource(files.ImagePath);
        var progress = new AutofillProgressTracker(null, 1, 1, 1, 1);
        var plan = new AutofillProjectPlan(1, 1, new MpcOrder(), [request]);
        string processedPath;
        string runDirectory;

        await using (var pipeline = new AutofillImagePipeline(
            plan, source, new ImagePostProcessingOptions(), progress, CancellationToken.None))
        {
            runDirectory = Assert.IsType<string>(pipeline.TemporaryDirectory);
            processedPath = (await pipeline.GetAsync(request)).Path;
            Assert.NotEqual(files.ImagePath, processedPath);
            using var result = Image.Load(processedPath);
            Assert.Equal(2176, result.Width);
            Assert.Equal(2960, result.Height);
        }

        Assert.False(Directory.Exists(runDirectory));
        Assert.False(File.Exists(processedPath));
        Assert.True(File.Exists(files.ImagePath));
    }

    [Fact]
    public void Processing_DoesNotRewriteSmallOrDisabledImages()
    {
        using var files = new TestImageDirectory();
        var temporary = Path.Combine(files.DirectoryPath, "processed");
        Directory.CreateDirectory(temporary);

        var small = AutofillImagePipeline.ProcessImage(
            files.ImagePath, new ImagePostProcessingOptions(), temporary, 0, CancellationToken.None);
        var disabled = AutofillImagePipeline.ProcessImage(
            files.ImagePath, new ImagePostProcessingOptions(Enabled: false), temporary, 1, CancellationToken.None);

        Assert.Equal(files.ImagePath, small);
        Assert.Equal(files.ImagePath, disabled);
        Assert.Empty(Directory.EnumerateFiles(temporary));
    }

    [Fact]
    public async Task Failure_IsObservedAndDisposalCancelsOtherWorkersAndCleansTemporaryFiles()
    {
        using var files = new TestImageDirectory();
        var invalidPath = Path.Combine(files.DirectoryPath, "invalid.img");
        await File.WriteAllTextAsync(invalidPath, "not an image");
        var requests = CreateRequests(2);
        var source = new FailingImageSource(invalidPath);
        var progress = new AutofillProgressTracker(null, 1, 1, requests.Count, 2);
        var plan = new AutofillProjectPlan(1, 1, new MpcOrder(), requests);
        var pipeline = new AutofillImagePipeline(
            plan, source, new ImagePostProcessingOptions(), progress, CancellationToken.None);
        var runDirectory = Assert.IsType<string>(pipeline.TemporaryDirectory);

        await Assert.ThrowsAnyAsync<Exception>(() => pipeline.GetAsync(requests[0]));
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await pipeline.DisposeAsync();

        await source.CancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(Directory.Exists(runDirectory));
    }

    [Fact]
    public void ProgressTracker_KeepsStagesIndependentAndCountersMonotonic()
    {
        var sink = new ImmediateProgress();
        var tracker = new AutofillProgressTracker(sink, 1, 1, imageTotal: 2, placeTotal: 4);

        tracker.StartPreparation();
        tracker.Prepared("First");
        tracker.Overall(AutofillPhase.StartingBrowser, "Opening browser");
        tracker.StartUpload(AutofillPhase.UploadingFronts, "Uploading fronts");
        tracker.WaitingToUpload("First");
        tracker.Prepared("Second");
        tracker.Uploading("First");
        tracker.Uploaded("First", 2);
        tracker.UploadSkipped("Second");

        Assert.Equal(
            sink.Values.Select(x => x.Downloaded).Order(),
            sink.Values.Select(x => x.Downloaded));
        Assert.Equal(
            sink.Values.Select(x => x.Uploaded + x.UploadSkipped).Order(),
            sink.Values.Select(x => x.Uploaded + x.UploadSkipped));
        var secondPrepared = Assert.Single(sink.Values, x => x.EventMessage == "Prepared Second.");
        Assert.Equal(AutofillPhase.UploadingFronts, secondPrepared.Phase);
        Assert.Equal(AutofillStageState.Completed, secondPrepared.PreparationState);
        Assert.Equal(AutofillStageState.Waiting, secondPrepared.UploadState);
        Assert.Equal(AutofillStageState.Completed, sink.Values[^1].UploadState);
        Assert.Equal(1, sink.Values[^1].UploadSkipped);
    }

    private static List<AutofillImageRequest> CreateRequests(int count) =>
        Enumerable.Range(0, count)
            .Select(index => new AutofillImageRequest(
                $"front:{index}", null, $"image-{index}", $"Image {index}", [index]))
            .ToList();

    private sealed class ImmediateProgress : IProgress<AutofillProgress>
    {
        public List<AutofillProgress> Values { get; } = [];
        public void Report(AutofillProgress value) => Values.Add(value);
    }

    private sealed class ImmediateImageSource(string path) : IAutofillImageSource
    {
        public Task<string?> ResolveAsync(CardSlot? slot, MpcOrder order, string imageId,
            string? displayName, CancellationToken cancellationToken) => Task.FromResult<string?>(path);
    }

    private sealed class GatedImageSource(string path, int expectedConcurrent) : IAutofillImageSource
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _active;
        private int _maximum;

        public TaskCompletionSource ExpectedConcurrencyReached { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int MaximumConcurrency => Volatile.Read(ref _maximum);

        public async Task<string?> ResolveAsync(CardSlot? slot, MpcOrder order, string imageId,
            string? displayName, CancellationToken cancellationToken)
        {
            var active = Interlocked.Increment(ref _active);
            UpdateMaximum(active);
            if (active == expectedConcurrent) ExpectedConcurrencyReached.TrySetResult();
            try
            {
                await _release.Task.WaitAsync(cancellationToken);
                return path;
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }

        public void ReleaseAll() => _release.TrySetResult();

        private void UpdateMaximum(int active)
        {
            while (true)
            {
                var current = Volatile.Read(ref _maximum);
                if (active <= current || Interlocked.CompareExchange(ref _maximum, active, current) == current)
                    return;
            }
        }
    }

    private sealed class IndividuallyGatedImageSource : IAutofillImageSource
    {
        private readonly string _path;
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _gates;
        private int _started;

        public IndividuallyGatedImageSource(string path, IEnumerable<string> ids)
        {
            _path = path;
            _gates = new(ids.Select(id => new KeyValuePair<string, TaskCompletionSource>(
                id, new(TaskCreationOptions.RunContinuationsAsynchronously))));
        }

        public TaskCompletionSource AllStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentBag<string> StartedIds { get; } = [];

        public async Task<string?> ResolveAsync(CardSlot? slot, MpcOrder order, string imageId,
            string? displayName, CancellationToken cancellationToken)
        {
            StartedIds.Add(imageId);
            if (Interlocked.Increment(ref _started) == _gates.Count) AllStarted.TrySetResult();
            await _gates[imageId].Task.WaitAsync(cancellationToken);
            return _path;
        }

        public void Release(string id) => _gates[id].TrySetResult();
    }

    private sealed class FailingImageSource(string invalidPath) : IAutofillImageSource
    {
        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CancellationObserved { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<string?> ResolveAsync(CardSlot? slot, MpcOrder order, string imageId,
            string? displayName, CancellationToken cancellationToken)
        {
            if (imageId == "image-0") return invalidPath;
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return null;
            }
            catch (OperationCanceledException)
            {
                CancellationObserved.TrySetResult();
                throw;
            }
        }
    }

    private sealed class TestImageDirectory : IDisposable
    {
        public TestImageDirectory(int width = 816, int height = 1110)
        {
            DirectoryPath = Path.Combine(Path.GetTempPath(), "mpc-autofill-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirectoryPath);
            ImagePath = Path.Combine(DirectoryPath, "source.png");
            using var image = new Image<Rgba32>(width, height, new Rgba32(20, 40, 80));
            image.SaveAsPng(ImagePath);
        }

        public string DirectoryPath { get; }
        public string ImagePath { get; }

        public void Dispose()
        {
            if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, recursive: true);
        }
    }
}
