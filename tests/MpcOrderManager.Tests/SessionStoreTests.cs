using MpcOrderManager.Models;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public sealed class SessionStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"MpcOrderManagerTests-{Guid.NewGuid():N}");

    private static MpcProject Project(params (string Id, string Group)[] cards)
    {
        var order = new MpcOrder { CardbackId = "BACK1", Details = { Foil = true } };
        foreach (var (id, group) in cards)
        {
            order.Slots.Add(new CardSlot { FrontId = id, FrontName = $"{id}.png", SourceFile = group });
        }

        return new MpcProject { Order = order, EmptyExplicitGroups = ["Empty group"] };
    }

    [Fact]
    public async Task SaveThenLoad_RestoresCardsGroupsProjectPathAndDirtyFlag()
    {
        var store = new SessionStore(_directory);

        await store.SaveAsync(Project(("A", "Deck"), ("B", "Tokens"), ("C", "Deck")), @"C:\Projects\deck.mpcproj", isDirty: true);
        var restored = new SessionStore(_directory).Load();

        Assert.NotNull(restored);
        Assert.Equal(["A", "B", "C"], restored.Project.Order.Slots.Select(s => s.FrontId));
        Assert.Equal(["Deck", "Tokens", "Deck"], restored.Project.Order.Slots.Select(s => s.SourceFile));
        Assert.Equal(["Empty group"], restored.Project.EmptyExplicitGroups);
        Assert.Equal("BACK1", restored.Project.Order.GroupBack("Tokens").Id);
        Assert.True(restored.Project.Order.Details.Foil);
        Assert.Equal(@"C:\Projects\deck.mpcproj", restored.ProjectPath);
        Assert.True(restored.IsDirty);
    }

    [Fact]
    public async Task SaveThenLoad_RestoresCleanUntitledSession()
    {
        var store = new SessionStore(_directory);

        await store.SaveAsync(Project(("A", "Deck")), projectPath: null, isDirty: false);
        var restored = store.Load();

        Assert.NotNull(restored);
        Assert.Null(restored.ProjectPath);
        Assert.False(restored.IsDirty);
    }

    [Fact]
    public async Task Clear_DeletesBothFilesSoNoSessionIsRestored()
    {
        var store = new SessionStore(_directory);
        await store.SaveAsync(Project(("A", "Deck")), projectPath: null, isDirty: true);

        await store.ClearAsync();

        Assert.False(File.Exists(Path.Combine(_directory, SessionStore.ProjectFileName)));
        Assert.False(File.Exists(Path.Combine(_directory, SessionStore.InfoFileName)));
        Assert.Null(store.Load());
    }

    [Fact]
    public void Load_WithNoSession_ReturnsNull()
    {
        Assert.Null(new SessionStore(_directory).Load());
    }

    [Fact]
    public void Load_CorruptSession_IsRenamedWithTimestampAndReportsNoSession()
    {
        Directory.CreateDirectory(_directory);
        var sessionPath = Path.Combine(_directory, SessionStore.ProjectFileName);
        File.WriteAllText(sessionPath, "not a zip");
        var reported = new List<Exception>();

        var restored = new SessionStore(_directory).Load(reported.Add);

        Assert.Null(restored);
        Assert.Single(reported);
        Assert.False(File.Exists(sessionPath));
        var corrupt = Assert.Single(Directory.GetFiles(_directory, "*.corrupt.mpcproj"));
        Assert.Matches(@"^session-\d{8}-\d{6}\.corrupt\.mpcproj$", Path.GetFileName(corrupt));
        Assert.Equal("not a zip", File.ReadAllText(corrupt));
    }

    [Fact]
    public async Task Load_WithoutSessionJson_TreatsSessionAsUnsavedAndUntitled()
    {
        var store = new SessionStore(_directory);
        await store.SaveAsync(Project(("A", "Deck")), @"C:\Projects\deck.mpcproj", isDirty: false);
        File.Delete(Path.Combine(_directory, SessionStore.InfoFileName));

        var restored = store.Load();

        Assert.NotNull(restored);
        Assert.Null(restored.ProjectPath);
        Assert.True(restored.IsDirty);
    }

    [Fact]
    public async Task QueuedWrites_LandInCallOrder()
    {
        var store = new SessionStore(_directory);

        // Not awaited between calls: the debounced autosave and the close-time write can overlap.
        var first = store.SaveAsync(Project(Enumerable.Range(0, 200).Select(i => ($"OLD{i}", "Deck")).ToArray()), null, isDirty: true);
        var cleared = store.ClearAsync();
        var last = store.SaveAsync(Project(("NEW", "Deck")), @"C:\Projects\new.mpcproj", isDirty: false);
        await Task.WhenAll(first, cleared, last);

        var restored = store.Load();
        Assert.NotNull(restored);
        Assert.Equal("NEW", Assert.Single(restored.Project.Order.Slots).FrontId);
        Assert.Equal(@"C:\Projects\new.mpcproj", restored.ProjectPath);
    }

    [Fact]
    public void Ownership_IsExclusiveUntilTheOwnerIsDisposed()
    {
        var first = new SessionStore(_directory);
        using var second = new SessionStore(_directory);

        Assert.True(first.TryAcquireOwnership());
        Assert.False(second.TryAcquireOwnership());

        first.Dispose();
        Assert.True(second.TryAcquireOwnership());
    }

    [Fact]
    public async Task Load_DeletesEarlierRestoresImagesAndKeepsTheRestoredOnes()
    {
        Directory.CreateDirectory(_directory);
        var source = Path.Combine(_directory, "alter.png");
        using (var image = new TestImage(1, 1, Rgba.Red))
        {
            image.SaveAsPng(source);
        }

        var project = Project(("A", "Deck"));
        project.Order.Slots[0].CustomFrontImagePath = source;
        var store = new SessionStore(_directory);
        await store.SaveAsync(project, projectPath: null, isDirty: true);

        // Each launch restores once; the first launch's extracted images are stale at the second.
        var earlierImage = Assert.Single(store.Load()!.Project.Order.Slots).CustomFrontImagePath;
        var restoredImage = Assert.Single(store.Load()!.Project.Order.Slots).CustomFrontImagePath;

        Assert.False(File.Exists(earlierImage));
        Assert.True(File.Exists(restoredImage));
        Assert.Single(Directory.GetDirectories(Path.Combine(_directory, "images")));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leaked temp directory must not fail the suite.
        }
    }
}
