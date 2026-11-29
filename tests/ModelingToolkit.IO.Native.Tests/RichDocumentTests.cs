using ModelingToolkit.Core.Editing;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;
using ModelingToolkit.Kernel.Occt;
using ModelingToolkit.IO.Gltf;
using ModelingToolkit.Kernel.Occt.IO;

namespace ModelingToolkit.IO.Native.Tests;

/// <summary>
/// A document that uses every feature at once, carried through the paths that copy or move what it holds: the native
/// format, an import into another document, glTF. What a path keeps of each feature is checked together, so that a
/// feature added later and forgotten by one of them is noticed.
/// </summary>
public sealed class RichDocumentTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mtk-rich-").FullName;
    private readonly OcctKernel _kernel = new();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Everything_survives_the_native_format()
    {
        string path = Path.Combine(_folder, "rich.mtk");
        new NativeDocumentWriter().Write(Rich(), path);

        Document read = new NativeDocumentReader(_kernel).Read(path, []);

        AssertRich(read, read.Root, exact: true);
    }

    [Fact]
    public void Everything_survives_an_import_and_the_native_format_after_it()
    {
        var document = new Document();
        document.AddLayer(new Layer("Walls"));
        var session = new EditSession(document);
        var import = new ImportCommand(document, document.Root, Rich(), "Dining");
        session.Execute(import);
        AssertRich(document, import.Reference.Block, exact: true, ownSite: false);

        string path = Path.Combine(_folder, "imported.mtk");
        new NativeDocumentWriter().Write(document, path);
        Document read = new NativeDocumentReader(_kernel).Read(path, []);

        Assert.Equal(["Walls", "Furniture", "Lights"], read.Layers.Select(layer => layer.Name));
        AssertRich(read, ((BlockReference)read.Root.Entities[0]).Block, exact: true, ownSite: false);
    }

    [Fact]
    public void A_duplicate_keeps_the_name_the_visibility_and_the_layer()
    {
        Document document = Rich();

        foreach (Entity entity in document.Root.Entities)
        {
            Entity copy = TransformCommands.Duplicate(entity, Transform.Translation(10, 0, 0));
            Assert.Equal((entity.Name, entity.IsHidden, entity.Layer), (copy.Name, copy.IsHidden, copy.Layer));
        }
    }

    [Fact]
    public void What_glTF_keeps_survives_it()
    {
        string path = Path.Combine(_folder, "rich.glb");
        var warnings = new List<string>();
        new GltfWriter().Write(Rich(), path, warnings);

        Document read = new GltfReader(new OcctGltfSceneReader()).Read(path, []);

        AssertRich(read, read.Root, exact: false);
    }

    // A dining room: a table with an end where a chair follows it, a choice of top, a door that opens, layers, a hidden
    // part and a guide.
    private Document Rich()
    {
        var document = new Document
        {
            Root = { Name = "Dining" },
            Site = new Site { Latitude = 41.9, NorthAngle = 30, TimeOfDay = 9.5, Date = new DateOnly(2026, 6, 21) },
        };
        var oak = new Material("Oak") { BaseColor = new Color(0.6f, 0.4f, 0.2f) };
        var steel = new Material("Steel") { Metallic = 1, Roughness = 0.3f };
        document.Materials.AddRange([oak, steel]);
        var furniture = new Layer("Furniture");
        var lights = new Layer("Lights") { IsHidden = true };
        document.AddLayer(furniture);
        document.AddLayer(lights);

        var tableBlock = new Block("Table");
        tableBlock.Entities.Add(new BrepEntity(_kernel, _kernel.MakeBox(1000, 600, 40),
            new Dictionary<int, Material> { [0] = oak }) { Name = "Top" });
        tableBlock.Entities.Add(new AnchorEntity(Transform.Translation(1000, 300, 0)) { Name = "End" });
        var drawerBlock = new Block("Drawer");
        drawerBlock.Entities.Add(Triangle(steel, "Front"));
        tableBlock.Entities.Add(new BlockReference(drawerBlock, Transform.Translation(100, 0, -100)) { Name = "Drawer" });
        tableBlock.VariantSets =
        [
            new VariantSet("Finish",
            [
                VariantOption.AsItIs("Oak"),
                new VariantOption("Steel", new Dictionary<Material, Material> { [oak] = steel }),
            ]),
        ];
        var chairBlock = new Block("Chair");
        chairBlock.Entities.Add(Triangle(oak, "Seat"));
        chairBlock.Entities.Add(new AnchorEntity(Transform.Translation(0, 0, 1200), AnchorKind.PointOfView) { Name = "Eyes" });
        document.Blocks.AddRange([drawerBlock, tableBlock, chairBlock]);

        var table = new BlockReference(tableBlock, Transform.Translation(0, 0, 700))
        {
            Name = "Table",
            Layer = furniture,
            Variants = new Dictionary<string, string> { ["Finish"] = "Steel" },
        };
        var chair = new BlockReference(chairBlock, Transform.Translation(1200, 300, 0)) { Name = "Chair", Layer = furniture };
        document.Root.Entities.Add(table);
        document.Root.Entities.Add(chair);
        document.Root.Entities.Add(Triangle(null, "Lamp", layer: lights));
        document.Root.Entities.Add(Triangle(null, "Spare", hidden: true));
        document.Root.Entities.Add(new GuideEntity(new Point3d(0, 0, 0), Vector3d.UnitX) { Name = "Edge" });
        var end = (AnchorEntity)tableBlock.Entities[1];
        document.Attach(new Attachment(chair, [table], end, Attachment.OffsetOf(chair, [table], end)));
        var drawer = (BlockReference)tableBlock.Entities[2];
        document.Animations.Add(new Animation("Open",
        [
            new AnimationChannel(drawer, AnimatedProperty.Translation, AnimationInterpolation.Linear, [0, 1],
                [0, 0, 0, 0, -400, 0]),
        ]));
        return document;
    }

    private static MeshEntity Triangle(Material? material, string name, Layer? layer = null, bool hidden = false) =>
        new([new(0, 0, 0), new(100, 0, 0), new(0, 100, 0)], [new(0, 1, 2)])
        {
            Material = material,
            Name = name,
            Layer = layer,
            IsHidden = hidden,
        };

    // The content of the rich document, at the top of a block of a document; exact for the formats of the toolkit,
    // otherwise only what every format keeps: names, visibility, layers, anchors, attachments, variants and animations.
    // The site is that of the document: an import leaves the one of the model it goes into.
    private static void AssertRich(Document document, Block top, bool exact, bool ownSite = true)
    {
        Entity Named(Block block, string name) =>
            Assert.Single(block.Entities, entity => entity.Name == name);

        Assert.Equal(ownSite
            ? new Site { Latitude = 41.9, NorthAngle = 30, TimeOfDay = 9.5, Date = new DateOnly(2026, 6, 21) }
            : Site.Default, document.Site);
        Layer furniture = Assert.Single(document.Layers, layer => layer.Name == "Furniture");
        Layer lights = Assert.Single(document.Layers, layer => layer.Name == "Lights");
        Assert.False(furniture.IsHidden);
        Assert.True(lights.IsHidden);

        var table = Assert.IsType<BlockReference>(Named(top, "Table"));
        var chair = Assert.IsType<BlockReference>(Named(top, "Chair"));
        Assert.Same(furniture, table.Layer);
        Assert.Same(furniture, chair.Layer);
        Assert.Same(lights, Named(top, "Lamp").Layer);
        Assert.True(Named(top, "Spare").IsHidden);
        Assert.False(Named(top, "Lamp").IsHidden);
        Assert.Equal("Steel", table.Variants["Finish"]);
        VariantSet finish = Assert.Single(table.Block.VariantSets);
        Assert.Equal(["Oak", "Steel"], finish.Options.Select(option => option.Name));

        var end = Assert.IsType<AnchorEntity>(Named(table.Block, "End"));
        Assert.Equal(AnchorKind.Attach, end.Kind);
        Assert.Equal(AnchorKind.PointOfView, Assert.IsType<AnchorEntity>(Named(chair.Block, "Eyes")).Kind);
        Attachment attachment = Assert.Single(document.Attachments);
        Assert.Same(chair, attachment.Follower);
        Assert.Same(table, Assert.Single(attachment.Chain));
        Assert.Same(end, attachment.Anchor);
        Assert.True(attachment.IsActive);

        Animation open = Assert.Single(document.Animations);
        Assert.Equal("Open", open.Name);
        Assert.Same(Named(table.Block, "Drawer"), Assert.Single(open.Targets));

        if (exact)
        {
            var shape = Assert.IsType<BrepEntity>(Named(table.Block, "Top"));
            Assert.Equal("Oak", shape.MaterialOf(0)?.Name);
            Assert.IsType<GuideEntity>(Named(top, "Edge"));
        }
    }
}
