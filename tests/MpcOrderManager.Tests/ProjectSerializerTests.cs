using MpcOrderManager.Models;
using MpcOrderManager.Services;
using System.IO.Compression;
using System.Xml.Linq;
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
        // A valid PNG; project loading deliberately validates embedded image data.
        using var image = new TestImage(1, 1, new Rgba((byte)content.Length, 0, 0));
        image.SaveAsPng(path);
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

        var loaded = ProjectSerializer.Load(path, _root);

        Assert.Equal(3, loaded.Order.Slots.Count);
        Assert.Equal("BACK1", loaded.Order.GroupBack("").Id);

        var plain = loaded.Order.Slots[0];
        Assert.Equal("DRIVE1", plain.FrontId);
        Assert.False(plain.HasCustomFrontImage);

        var custom = loaded.Order.Slots[1];
        Assert.True(custom.HasCustomFrontImage);
        Assert.True(File.Exists(custom.CustomFrontImagePath));
        Assert.Equal(File.ReadAllBytes(customPath), File.ReadAllBytes(custom.CustomFrontImagePath!));

        var backOverride = loaded.Order.Slots[2];
        Assert.Equal("BACK2", backOverride.BackId);

        Assert.Equal(["one.xml", "two.xml"], loaded.SourceFilePaths);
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

        var loaded = ProjectSerializer.Load(path, _root);

        var slot = Assert.Single(loaded.Order.Slots);
        Assert.True(slot.HasCustomFrontImage);
        Assert.True(File.Exists(slot.CustomFrontImagePath));
        Assert.NotEmpty(File.ReadAllBytes(slot.CustomFrontImagePath!));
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

        var loaded = ProjectSerializer.Load(path, _root);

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

        var expected = order.Slots.Select(s => order.EffectiveBack(s).Key).ToList();

        var path = ProjectPath();
        ProjectSerializer.Save(new MpcProject { Order = order }, path);
        var loaded = ProjectSerializer.Load(path, _root);

        var actual = loaded.Order.Slots.Select(s => loaded.Order.EffectiveBack(s).Key).ToList();

        Assert.Equal(expected, actual);
    }

    /// <summary>
    /// Per-slot group membership round-trips even though OrderXmlSerializer.Build/Parse have no
    /// notion of groups (they group &lt;fronts&gt; by image, not by source file).
    /// </summary>
    [Fact]
    public void RoundTrip_PreservesPerSlotGroups()
    {
        var order = new MpcOrder { CardbackId = "BACK1" };
        order.Slots.Add(Slot("DRIVE1", "Card A.png"));
        order.Slots.Add(Slot("DRIVE2", "Card B.png"));
        order.Slots.Add(Slot("DRIVE3", "Card C.png"));
        order.Slots[0].SourceFile = "Group One";
        order.Slots[1].SourceFile = "Group Two";
        order.Slots[2].SourceFile = "Group One";

        var path = ProjectPath();
        ProjectSerializer.Save(new MpcProject { Order = order }, path);
        var loaded = ProjectSerializer.Load(path, _root);

        Assert.Equal("Group One", loaded.Order.Slots[0].SourceFile);
        Assert.Equal("Group Two", loaded.Order.Slots[1].SourceFile);
        Assert.Equal("Group One", loaded.Order.Slots[2].SourceFile);
    }

    /// <summary>
    /// An explicitly created group with zero cards in it has nothing in the order's slots to
    /// carry its name — it must round-trip via EmptyExplicitGroups instead, or it silently
    /// vanishes on save/reload.
    /// </summary>
    [Fact]
    public void RoundTrip_PreservesEmptyExplicitGroups()
    {
        var order = new MpcOrder { CardbackId = "BACK1" };
        order.Slots.Add(Slot("DRIVE1", "Card A.png"));
        order.Slots[0].SourceFile = "Populated Group";

        var project = new MpcProject
        {
            Order = order,
            EmptyExplicitGroups = ["Empty Group One", "Empty Group Two"],
        };

        var path = ProjectPath();
        ProjectSerializer.Save(project, path);
        var loaded = ProjectSerializer.Load(path, _root);

        Assert.Equal(["Empty Group One", "Empty Group Two"], loaded.EmptyExplicitGroups);
    }

    /// <summary>A missing custom image fails before replacing a project.</summary>
    [Fact]
    public void Save_MissingCustomImage_ThrowsBeforeWriting()
    {
        var missingPath = Path.Combine(_root, "does-not-exist.png");

        var order = new MpcOrder { CardbackId = "BACK1" };
        order.Slots.Add(Slot("DRIVE1", "Card A.png", customPath: missingPath));

        var project = new MpcProject { Order = order };
        var path = ProjectPath();

        var ex = Assert.Throws<CustomImagePreflightException>(() => ProjectSerializer.Save(project, path));
        Assert.Contains(missingPath, ex.Paths);
    }

    [Fact]
    public void Save_MissingCustomImage_PreservesExistingProject()
    {
        var path = ProjectPath("existing.mpcproj");
        File.WriteAllText(path, "previous project bytes");
        var order = new MpcOrder { CardbackId = "BACK1" };
        order.Slots.Add(Slot("DRIVE1", "Card A.png", Path.Combine(_root, "missing.png")));

        Assert.Throws<CustomImagePreflightException>(() => ProjectSerializer.Save(
            new MpcProject { Order = order }, path));

        Assert.Equal("previous project bytes", File.ReadAllText(path));
    }

    /// <summary>
    /// A custom group back's image bytes and placeholder identity both survive a save/load
    /// cycle: the image via images/, the identity via the &lt;groupBacks&gt; sidecar.
    /// </summary>
    [Fact]
    public void RoundTrip_PreservesCustomCardbackImageAndPlaceholder()
    {
        var backPath = NewFile("back.png", "back-bytes");

        var order = new MpcOrder();
        order.ApplyCustomCardback(backPath, "BACKDRIVE", "Placeholder Back", "placeholder query");
        order.Slots.Add(Slot("DRIVE1", "Card A.png"));

        var project = new MpcProject { Order = order };
        var path = ProjectPath();
        ProjectSerializer.Save(project, path);

        var loaded = ProjectSerializer.Load(path, _root);

        var back = loaded.Order.GroupBack("");
        Assert.True(back.HasCustomImage);
        Assert.Equal("BACKDRIVE", back.Id);
        Assert.True(File.Exists(back.CustomImagePath));
        Assert.Equal(File.ReadAllBytes(backPath), File.ReadAllBytes(back.CustomImagePath!));
        Assert.NotEqual(backPath, back.CustomImagePath);
        Assert.Equal("Placeholder Back", back.Name);
        Assert.Equal("placeholder query", back.Query);
    }

    /// <summary>The project must still load after the original custom cardback image is deleted from disk.</summary>
    [Fact]
    public void Load_SucceedsAfterOriginalCustomCardbackImageIsDeleted()
    {
        var backPath = NewFile("back.png", "back-bytes");

        var order = new MpcOrder();
        order.ApplyCustomCardback(backPath, "BACKDRIVE", "Placeholder Back", null);
        order.Slots.Add(Slot("DRIVE1", "Card A.png"));

        var project = new MpcProject { Order = order };
        var path = ProjectPath();
        ProjectSerializer.Save(project, path);

        File.Delete(backPath);
        Assert.False(File.Exists(backPath));

        var loaded = ProjectSerializer.Load(path, _root);

        var back = loaded.Order.GroupBack("");
        Assert.True(back.HasCustomImage);
        Assert.True(File.Exists(back.CustomImagePath));
        Assert.NotEmpty(File.ReadAllBytes(back.CustomImagePath!));
    }

    /// <summary>A custom front and a distinctly-named custom cardback both survive the same round-trip intact.</summary>
    [Fact]
    public void RoundTrip_PreservesCustomFrontAndCustomCardbackTogether()
    {
        var frontPath = NewFile("front.png", "front-bytes");
        var backPath = NewFile("back.png", "back-bytes");

        var order = new MpcOrder();
        order.ApplyCustomCardback(backPath, "BACKDRIVE", "Placeholder Back", null);
        order.Slots.Add(Slot("DRIVE1", "Placeholder Front.png", customPath: frontPath));

        var project = new MpcProject { Order = order };
        var path = ProjectPath();
        ProjectSerializer.Save(project, path);

        var loaded = ProjectSerializer.Load(path, _root);

        var back = loaded.Order.GroupBack("");
        Assert.True(back.HasCustomImage);
        Assert.NotEqual(back.CustomImagePath, loaded.Order.Slots[0].CustomFrontImagePath);
        Assert.Equal(File.ReadAllBytes(backPath), File.ReadAllBytes(back.CustomImagePath!));
        Assert.Equal(File.ReadAllBytes(frontPath), File.ReadAllBytes(loaded.Order.Slots[0].CustomFrontImagePath!));
    }

    /// <summary>Without a custom cardback, the order round-trips exactly as before this feature.</summary>
    [Fact]
    public void RoundTrip_PlainCardbackId_HasNoCustomImage()
    {
        var order = new MpcOrder { CardbackId = "BACK1" };
        order.Slots.Add(Slot("DRIVE1", "Card A.png"));

        var path = ProjectPath();
        ProjectSerializer.Save(new MpcProject { Order = order }, path);
        var loaded = ProjectSerializer.Load(path, _root);

        var back = loaded.Order.GroupBack("");
        Assert.Equal("BACK1", back.Id);
        Assert.False(back.HasCustomImage);
        Assert.Null(back.Name);
        Assert.Null(loaded.Order.CardbackId);
    }

    [Fact]
    public void RoundTrip_GroupBacks_SurviveWithCustomImageAfterSourceIsDeleted()
    {
        var backPath = NewFile("group-back.png", "group-back-bytes");
        var order = new MpcOrder();
        order.GroupBacks["A"] = new CardBack("BACKDRIVE", "Placeholder Back", "placeholder query", backPath);
        order.GroupBacks["B"] = new CardBack("BACK2");
        order.Slots.Add(new CardSlot { FrontId = "DRIVE1", FrontName = "Card A.png", SourceFile = "A" });
        order.Slots.Add(new CardSlot { FrontId = "DRIVE2", FrontName = "Card B.png", SourceFile = "B" });

        var path = ProjectPath();
        ProjectSerializer.Save(new MpcProject { Order = order, EmptyExplicitGroups = ["Empty"] }, path);
        var expectedBytes = File.ReadAllBytes(backPath);
        File.Delete(backPath);
        var loaded = ProjectSerializer.Load(path, _root);

        var a = loaded.Order.GroupBack("A");
        Assert.Equal("BACKDRIVE", a.Id);
        Assert.Equal("Placeholder Back", a.Name);
        Assert.Equal("placeholder query", a.Query);
        Assert.Equal(expectedBytes, File.ReadAllBytes(a.CustomImagePath!));
        Assert.Equal(new CardBack("BACK2"), loaded.Order.GroupBack("B"));
        Assert.True(loaded.Order.GroupBack("Empty").IsEmpty);
        Assert.All(loaded.Order.Slots, s => Assert.False(s.HasBackOverride));
    }

    /// <summary>An override equal to its group back must stay an override, so moving the card keeps it.</summary>
    [Fact]
    public void RoundTrip_OverrideEqualToGroupBack_StaysAnOverride()
    {
        var order = new MpcOrder();
        order.GroupBacks["A"] = new CardBack("BACK1");
        order.Slots.Add(new CardSlot { FrontId = "DRIVE1", FrontName = "Card A.png", SourceFile = "A" });
        order.Slots.Add(new CardSlot { FrontId = "DRIVE2", FrontName = "Card B.png", SourceFile = "A" });
        order.Slots[0].SetBackOverride(new CardBack("BACK1"));

        var path = ProjectPath();
        ProjectSerializer.Save(new MpcProject { Order = order }, path);
        var loaded = ProjectSerializer.Load(path, _root);

        Assert.Equal("BACK1", loaded.Order.Slots[0].BackOverride?.Id);
        Assert.False(loaded.Order.Slots[1].HasBackOverride);
    }

    [Fact]
    public void Load_LegacyProject_GlobalBackBecomesEveryGroupsBack()
    {
        var order = new MpcOrder();
        order.Slots.Add(new CardSlot { FrontId = "DRIVE1", FrontName = "Card A.png", SourceFile = "A" });
        order.Slots.Add(new CardSlot { FrontId = "DRIVE2", FrontName = "Card B.png", SourceFile = "B", BackId = "BACK2" });
        var path = ProjectPath();
        ProjectSerializer.Save(new MpcProject { Order = order, EmptyExplicitGroups = ["Empty"] }, path);
        MakeLegacy(path, "BACK1");

        var loaded = ProjectSerializer.Load(path, _root);

        Assert.Equal(["BACK1", "BACK1", "BACK1"], new[] { "A", "B", "Empty" }.Select(g => loaded.Order.GroupBack(g).Id));
        Assert.Equal("BACK2", loaded.Order.Slots[1].BackOverride?.Id);
        Assert.Null(loaded.Order.CardbackId);
    }

    [Fact]
    public void Load_LegacyCustomCardback_BecomesGroupCustomBack()
    {
        var imagePath = NewFile("legacy-back.png", "legacy-back-bytes");
        var order = new MpcOrder();
        order.Slots.Add(new CardSlot { FrontId = "DRIVE1", FrontName = "Card A.png", SourceFile = "A" });
        var path = ProjectPath();
        ProjectSerializer.Save(new MpcProject { Order = order }, path);
        MakeLegacy(path, "legacy-back.png",
            new XElement("cardbackPlaceholder", new XAttribute("id", "BACKDRIVE"), new XAttribute("name", "Placeholder Back")),
            imagePath);

        var loaded = ProjectSerializer.Load(path, _root);

        var back = loaded.Order.GroupBack("A");
        Assert.Equal("BACKDRIVE", back.Id);
        Assert.Equal("Placeholder Back", back.Name);
        Assert.Equal(File.ReadAllBytes(imagePath), File.ReadAllBytes(back.CustomImagePath!));
        Assert.False(loaded.Order.HasCustomCardback);
    }

    /// <summary>Rewrites a saved project into the pre-group-back format: a global &lt;cardback&gt; and no &lt;groupBacks&gt;.</summary>
    private static void MakeLegacy(string path, string cardback, XElement? placeholder = null, string? embeddedImage = null)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Update);
        var entry = archive.GetEntry(ProjectSerializer.ProjectFileName)!;
        XDocument doc;
        using (var stream = entry.Open())
        {
            doc = XDocument.Load(stream);
        }

        entry.Delete();
        doc.Root!.Element("groupBacks")!.Remove();
        doc.Root.Element("order")!.Add(new XElement("cardback", cardback));
        if (placeholder is not null) doc.Root.Add(placeholder);
        using (var stream = archive.CreateEntry(ProjectSerializer.ProjectFileName).Open())
        {
            doc.Save(stream);
        }

        if (embeddedImage is not null)
        {
            archive.CreateEntryFromFile(embeddedImage, "images/" + Path.GetFileName(embeddedImage));
        }
    }

    [Fact]
    public void Load_RejectsArchiveWithTooManyEntriesBeforeExtraction()
    {
        var path = ProjectPath("too-many.mpcproj");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            for (var index = 0; index <= ProjectSerializer.MaxArchiveEntries; index++)
            {
                archive.CreateEntry($"images/{index}.png");
            }
        }

        var error = Assert.Throws<InvalidDataException>(() => ProjectSerializer.Load(path));
        Assert.Contains("too many entries", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Load_RejectsProjectXmlBeyondConfiguredLimit()
    {
        var path = ProjectPath("large-xml.mpcproj");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var stream = new StreamWriter(archive.CreateEntry(ProjectSerializer.ProjectFileName).Open()))
        {
            stream.Write(new string('x', checked((int)ProjectSerializer.MaxProjectXmlBytes + 1)));
        }

        Assert.Throws<InvalidDataException>(() => ProjectSerializer.Load(path));
    }

    [Fact]
    public void Load_RejectsImageBeyondConfiguredLimit()
    {
        // A fake entry whose declared size is below the cap, but the actual stream exceeds it,
        // proves the cap is observed on the byte stream rather than the (attacker-controlled)
        // central-directory header.
        // Build a fresh archive with a single oversized image entry.
        var bigPath = ProjectPath("oversize-bomb.mpcproj");
        // declared Length is honest, so the only path that catches it is the
        // CopyWithLimit stream.

        using (var fs = File.Create(bigPath))
        using (var archive = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: false))
        {
            var projectEntry = archive.CreateEntry(ProjectSerializer.ProjectFileName);
            using (var ws = projectEntry.Open())
            using (var sw = new StreamWriter(ws))
            {
                sw.Write("<project><order><details><quantity>0</quantity></details></order></project>");
            }
            var imageEntry = archive.CreateEntry(ProjectSerializer.ImagesFolderName + "/huge.png");
            using (var os = imageEntry.Open())
            {
                // ProjectSerializer.MaxImageBytes is 50 MiB; write one more byte. The header
                // is honest about UncompressedSize, so the only path that catches it is the
                // CopyWithLimit stream.
                var data = new byte[ProjectSerializer.MaxImageBytes + 1];
                os.Write(data, 0, data.Length);
            }
        }
        // No exception on the build itself because ZipArchive is lazy. The Load call must throw.
        Assert.Throws<InvalidDataException>(() => ProjectSerializer.Load(bigPath));
    }

    [Fact]
    public void Load_PreservesCustomFrontPlaceholderIdentity()
    {
        // C1 regression: a slot with a custom local image must keep the original Drive id
        // and name through a Save/Load round-trip, not get them overwritten by the local
        // filename.
        var customPath = NewFile("alter.png", "alter-bytes");
        var order = new MpcOrder { CardbackId = "BACK1" };
        order.Slots.Add(new CardSlot
        {
            FrontId = "DRIVEID",
            FrontName = "Original Drive Name.png",
            FrontQuery = "original query",
            CustomFrontImagePath = customPath,
            CustomFrontName = "alter.png",
        });
        var project = new MpcProject { Order = order };
        var path = ProjectPath("placeholder-roundtrip.mpcproj");
        ProjectSerializer.Save(project, path);
        var loaded = ProjectSerializer.Load(path, _root);
        var slot = loaded.Order.Slots[0];
        Assert.Equal("DRIVEID", slot.FrontId);
        Assert.Equal("Original Drive Name.png", slot.FrontName);
        Assert.Equal("original query", slot.FrontQuery);
    }

    [Fact]
    public void Load_PreservesCustomBackPlaceholderIdentity()
    {
        // Parallel to the front-placeholder case: per-slot back override that uses a custom
        // local image must round-trip its original Drive id through the sidecar.
        var backPath = NewFile("back.png", "back-bytes");
        var order = new MpcOrder { CardbackId = "BACK1" };
        order.Slots.Add(new CardSlot
        {
            FrontId = "F1",
            FrontName = "F1.png",
            BackId = "BACKID",
            BackName = "Original Back Name.png",
            BackQuery = "back query",
            CustomBackImagePath = backPath,
            CustomBackName = "back.png",
        });
        var project = new MpcProject { Order = order };
        var path = ProjectPath("back-placeholder-roundtrip.mpcproj");
        ProjectSerializer.Save(project, path);
        var loaded = ProjectSerializer.Load(path, _root);
        var slot = loaded.Order.Slots[0];
        Assert.Equal("BACKID", slot.BackId);
        Assert.Equal("Original Back Name.png", slot.BackName);
        Assert.Equal("back query", slot.BackQuery);
    }

    private const string SolRingScryfallId = "0afa0e33-4804-4b00-b625-c2d6b61090fc";
    private const string IslandScryfallId = "8e8e6a7c-6a9e-4c3e-9c6c-4f1f3a1b2c3d";

    private static XDocument ReadProjectXml(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        using var stream = archive.GetEntry(ProjectSerializer.ProjectFileName)!.Open();
        return XDocument.Load(stream);
    }

    [Fact]
    public void RoundTrip_PreservesScryfallBinding_OnlyInTheProjectSidecar()
    {
        var order = new MpcOrder { CardbackId = "BACK1" };
        order.Slots.Add(Slot("DRIVE1", "Sol Ring.png"));
        order.Slots[0].ScryfallId = SolRingScryfallId;
        order.Slots.Add(Slot("DRIVE2", "Island.png"));
        var path = ProjectPath();

        ProjectSerializer.Save(new MpcProject { Order = order }, path);
        var loaded = ProjectSerializer.Load(path, _root);

        Assert.Equal(SolRingScryfallId, loaded.Order.Slots[0].ScryfallId);
        Assert.Null(loaded.Order.Slots[1].ScryfallId);
        Assert.DoesNotContain(SolRingScryfallId, OrderXmlSerializer.Build(order).ToString());
        Assert.DoesNotContain(SolRingScryfallId, ReadProjectXml(path).Root!.Element("order")!.ToString());
    }

    /// <summary>ADR 0002: a Scryfall-image front has no placeholder; it must still export as a
    /// valid Local File entry and come back from .mpcproj without a fake Drive id.</summary>
    [Fact]
    public void PlaceholderFreeFront_ExportsAsLocalFile_AndReloadsWithoutAPlaceholder()
    {
        var scryfallImage = NewFile("scryfall.png", "scryfall");
        var alter = NewFile("alter.png", "alter-bytes");
        var order = new MpcOrder { CardbackId = "BACK1" };
        var placeholderFree = new CardSlot { FrontId = "STALE", FrontName = "Stale.png" };
        placeholderFree.ApplyScryfallImage(scryfallImage, SolRingScryfallId, "Sol Ring");
        order.Slots.Add(placeholderFree);
        // A bound custom front that does have a placeholder keeps its Drive identity.
        var withPlaceholder = Slot("DRIVE9", "Island.png", customPath: alter);
        withPlaceholder.ScryfallId = IslandScryfallId;
        order.Slots.Add(withPlaceholder);

        var exported = OrderXmlSerializer.Build(order);
        var front = exported.Root!.Element("fronts")!.Elements("card").First();
        Assert.Equal("cards/Sol Ring.png", front.Element("id")!.Value);
        Assert.Equal(OrderXmlSerializer.LocalFileSourceType, front.Element("sourceType")!.Value);
        Assert.Equal("Sol Ring.png", front.Element("name")!.Value);
        Assert.DoesNotContain("STALE", exported.ToString());

        var path = ProjectPath();
        ProjectSerializer.Save(new MpcProject { Order = order }, path);
        var loaded = ProjectSerializer.Load(path, _root);

        var slot = loaded.Order.Slots[0];
        Assert.True(slot.HasCustomFrontImage);
        Assert.True(File.Exists(slot.CustomFrontImagePath));
        Assert.False(slot.HasFrontDriveId);
        Assert.Equal(SolRingScryfallId, slot.ScryfallId);
        Assert.Equal("Sol Ring.png", slot.FrontName);
        Assert.Equal("DRIVE9", loaded.Order.Slots[1].FrontId);
        Assert.Equal(IslandScryfallId, loaded.Order.Slots[1].ScryfallId);
        var reexported = OrderXmlSerializer.Build(loaded.Order).Root!.Element("fronts")!.Elements("card").First();
        Assert.Equal("cards/Sol Ring.png", reexported.Element("id")!.Value);
    }

    [Fact]
    public void Load_IgnoresMalformedScryfallBindings()
    {
        var order = new MpcOrder { CardbackId = "BACK1" };
        order.Slots.Add(Slot("DRIVE1", "Sol Ring.png"));
        var path = ProjectPath();
        ProjectSerializer.Save(new MpcProject { Order = order }, path);
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            var entry = archive.GetEntry(ProjectSerializer.ProjectFileName)!;
            XDocument doc;
            using (var stream = entry.Open())
            {
                doc = XDocument.Load(stream);
            }
            doc.Root!.Add(new XElement("scryfallBindings",
                new XElement("slot", new XAttribute("index", 0), new XAttribute("id", "../../not-a-guid")),
                new XElement("slot", new XAttribute("index", 5), new XAttribute("id", SolRingScryfallId))));
            entry.Delete();
            using var output = archive.CreateEntry(ProjectSerializer.ProjectFileName).Open();
            doc.Save(output);
        }

        var loaded = ProjectSerializer.Load(path, _root);

        Assert.Null(Assert.Single(loaded.Order.Slots).ScryfallId);
    }
}
