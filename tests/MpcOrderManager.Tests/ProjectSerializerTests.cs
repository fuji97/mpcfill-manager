using MpcOrderManager.Models;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public class ProjectSerializerTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "mpc-project-tests", Guid.NewGuid().ToString("N"));

    public ProjectSerializerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leaked temp directory must not fail the suite.
        }

        GC.SuppressFinalize(this);
    }

    private string NewFile(string name, string content) =>
        NewFileAt(_root, name, content);

    private static string NewFileAt(string directory, string name, string content)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static CardSlot Slot(string id, string name, string? customPath = null, string? backId = null) => new()
    {
        FrontId = id,
        FrontName = name,
        BackId = backId,
        CustomFrontImagePath = customPath,
    };

    private string ProjectPath(string name = "test.mpcproj") => Path.Combine(_root, name);

    /// <summary>
    /// The core round-trip: every slot's data, plus a custom front image's bytes, survives a
    /// save/load cycle even for slots that never touch Google Drive.
    /// </summary>
    [Fact]
    public void RoundTrip_PreservesSlotDataAndCustomImageBytes()
    {
        var customPath = NewFile("alter.png", "alter-bytes");

        var order = new MpcOrder { CardbackId = "BACK1" };
        order.Slots.Add(Slot("DRIVE1", "Mana Vault.png"));
        order.Slots.Add(Slot("DRIVE2", "Sol Ring.png", customPath: customPath));
        order.Slots.Add(Slot("DRIVE3", "Island.png", backId: "BACK2"));

        var project = new MpcProject
        {
            Order = order,
            SourceFilePaths = ["C:\\orders\\one.xml", "C:\\orders\\two.xml"],
        };

        var path = ProjectPath();
        ProjectSerializer.Save(project, path);

        var loaded = ProjectSerializer.Load(path);

        Assert.Equal(3, loaded.Order.Slots.Count);
        Assert.Equal("BACK1", loaded.Order.CardbackId);

        var plain = loaded.Order.Slots[0];
        Assert.Equal("DRIVE1", plain.FrontId);
        Assert.False(plain.HasCustomFrontImage);

        var custom = loaded.Order.Slots[1];
        Assert.True(custom.HasCustomFrontImage);
        Assert.True(File.Exists(custom.CustomFrontImagePath));
        Assert.Equal("alter-bytes", File.ReadAllText(custom.CustomFrontImagePath!));

        var backOverride = loaded.Order.Slots[2];
        Assert.Equal("BACK2", backOverride.BackId);

        Assert.Equal(project.SourceFilePaths, loaded.SourceFilePaths);
    }

    /// <summary>
    /// The whole point of a project file: it must still load correctly after the original
    /// custom image (and the original source XMLs) are gone from disk.
    /// </summary>
    [Fact]
    public void Load_SucceedsAfterOriginalCustomImageIsDeleted()
    {
        var customPath = NewFile("alter.png", "alter-bytes");

        var order = new MpcOrder { CardbackId = "BACK1" };
        order.Slots.Add(Slot("DRIVE1", "Sol Ring.png", customPath: customPath));

        var project = new MpcProject { Order = order };
        var path = ProjectPath();
        ProjectSerializer.Save(project, path);

        File.Delete(customPath);
        Assert.False(File.Exists(customPath));

        var loaded = ProjectSerializer.Load(path);

        var slot = Assert.Single(loaded.Order.Slots);
        Assert.True(slot.HasCustomFrontImage);
        Assert.True(File.Exists(slot.CustomFrontImagePath));
        Assert.Equal("alter-bytes", File.ReadAllText(slot.CustomFrontImagePath!));
        Assert.NotEqual(customPath, slot.CustomFrontImagePath);
    }

    /// <summary>Two slots sharing one custom image resolve to one embedded file, not two.</summary>
    [Fact]
    public void Save_DeduplicatesSharedCustomImage()
    {
        var customPath = NewFile("shared.png", "shared-bytes");

        var order = new MpcOrder { CardbackId = "BACK1" };
        order.Slots.Add(Slot("DRIVE1", "Card A.png", customPath: customPath));
        order.Slots.Add(Slot("DRIVE1", "Card A.png", customPath: customPath));

        var project = new MpcProject { Order = order };
        var path = ProjectPath();
        ProjectSerializer.Save(project, path);

        var loaded = ProjectSerializer.Load(path);

        Assert.Equal(2, loaded.Order.Slots.Count);
        Assert.Equal(loaded.Order.Slots[0].CustomFrontImagePath, loaded.Order.Slots[1].CustomFrontImagePath);
    }

    /// <summary>
    /// Same safety property as CardbackIntegrityTests, but through the project round-trip
    /// instead of the plain order.xml one: no card may silently change which back it prints
    /// with just because it went through a project save/load cycle.
    /// </summary>
    [Fact]
    public void RoundTrip_NeverChangesAnyCardsEffectiveBack()
    {
        var order = new MpcOrder { CardbackId = "GLOBAL_BACK" };
        order.Slots.Add(Slot("DRIVE1", "Card A.png"));
        order.Slots.Add(Slot("DRIVE2", "Card B.png", backId: "OVERRIDE_BACK"));

        var expected = order.Slots.Select(s => s.BackId ?? order.CardbackId ?? "").ToList();

        var path = ProjectPath();
        ProjectSerializer.Save(new MpcProject { Order = order }, path);
        var loaded = ProjectSerializer.Load(path);

        var actual = loaded.Order.Slots.Select(s => s.BackId ?? loaded.Order.CardbackId ?? "").ToList();

        Assert.Equal(expected, actual);
    }

    /// <summary>A slot whose custom image cannot be read at save time is skipped, not fatal.</summary>
    [Fact]
    public void Save_SkipsUnreadableCustomImage_RatherThanThrowing()
    {
        var missingPath = Path.Combine(_root, "does-not-exist.png");

        var order = new MpcOrder { CardbackId = "BACK1" };
        order.Slots.Add(Slot("DRIVE1", "Card A.png", customPath: missingPath));

        var project = new MpcProject { Order = order };
        var path = ProjectPath();

        ProjectSerializer.Save(project, path);
        var loaded = ProjectSerializer.Load(path);

        var slot = Assert.Single(loaded.Order.Slots);
        Assert.False(slot.HasCustomFrontImage);
    }
}
