using ModelingToolkit.Core.Editing;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Tests.Editing;

public sealed class ImportCommandTests
{
    [Fact]
    public void A_model_imported_twice_gives_its_blocks_names_of_their_own()
    {
        var document = new Document();
        var session = new EditSession(document);
        Document Model()
        {
            var imported = new Document();
            var leg = new Block("Leg");
            leg.Entities.Add(new BrepEntity(new NoKernel(), new NoShape()));
            imported.Blocks.Add(leg);
            imported.Root.Entities.Add(new BlockReference(leg, Transform.Identity));
            return imported;
        }

        session.Execute(new ImportCommand(document, document.Root, Model(), "Chair"));
        session.Execute(new ImportCommand(document, document.Root, Model(), "Chair"));

        Assert.Equal(["Leg", "Chair", "Leg 2", "Chair 2"], document.Blocks.Select(block => block.Name));
    }

    [Fact]
    public void A_model_imported_becomes_a_block_placed_at_the_origin_with_its_blocks_materials_and_animations_until_undone()
    {
        var document = new Document();
        document.Blocks.Add(new Block("Chair"));
        var session = new EditSession(document);

        var imported = new Document();
        var leg = new Block("Leg");
        imported.Blocks.Add(leg);
        var oak = new Material("Oak");
        imported.Materials.Add(oak);
        var seat = new BrepEntity(new NoKernel(), new NoShape());
        imported.Root.Entities.Add(seat);
        var legReference = new BlockReference(leg, Transform.Translation(10, 0, 0));
        imported.Root.Entities.Add(legReference);
        var fold = new Animation("Fold", [
            new AnimationChannel(legReference, AnimatedProperty.Scale, AnimationInterpolation.Step, [0], [1, 1, 0.5]),
        ]);
        imported.Animations.Add(fold);

        var import = new ImportCommand(document, document.Root, imported, "Chair");
        session.Execute(import);

        BlockReference placed = Assert.IsType<BlockReference>(Assert.Single(document.Root.Entities));
        Assert.Same(import.Reference, placed);
        Assert.Equal("Chair 2", placed.Block.Name);
        Assert.Equal(Transform.Identity, placed.Transform);
        Assert.Same(seat, placed.Block.Entities[0]);
        Assert.Same(placed.Block, seat.Owner);
        Assert.Equal(["Chair", "Leg", "Chair 2"], document.Blocks.Select(block => block.Name));
        Assert.Equal([oak], document.Materials);
        Assert.Equal([fold], document.Animations);
        Assert.Empty(imported.Root.Entities);
        Assert.Equal("Import", session.UndoName);

        session.Undo();
        Assert.Empty(document.Root.Entities);
        Assert.Equal(["Chair"], document.Blocks.Select(block => block.Name));
        Assert.Empty(document.Materials);
        Assert.Empty(document.Animations);
        session.Redo();
        Assert.Same(placed, Assert.Single(document.Root.Entities));
        Assert.Equal([fold], document.Animations);
    }

    [Fact]
    public void The_layers_of_a_model_imported_join_those_of_the_same_name_or_are_added_until_undone()
    {
        var document = new Document();
        var walls = new Layer("Walls");
        document.AddLayer(walls);
        var session = new EditSession(document);

        var imported = new Document();
        var importedWalls = new Layer("Walls");
        var furniture = new Layer("Furniture") { IsHidden = true };
        imported.AddLayer(importedWalls);
        imported.AddLayer(furniture);
        var leg = new Block("Leg");
        var legMesh = new BrepEntity(new NoKernel(), new NoShape()) { Layer = furniture };
        leg.Entities.Add(legMesh);
        imported.Blocks.Add(leg);
        var wall = new BrepEntity(new NoKernel(), new NoShape()) { Layer = importedWalls };
        imported.Root.Entities.Add(wall);
        imported.Root.Entities.Add(new BlockReference(leg, Transform.Identity) { Layer = furniture });

        session.Execute(new ImportCommand(document, document.Root, imported, "Room"));

        Assert.Equal([walls, furniture], document.Layers);
        Assert.Same(walls, wall.Layer);
        Assert.Same(furniture, legMesh.Layer);
        Assert.True(furniture.IsHidden);
        session.Undo();
        Assert.Equal([walls], document.Layers);
        session.Redo();
        Assert.Equal([walls, furniture], document.Layers);
    }

    [Fact]
    public void The_attachments_of_a_model_imported_keep_working_until_undone()
    {
        var document = new Document();
        var session = new EditSession(document);

        var imported = new Document();
        var tableBlock = new Block("Table");
        var end = new AnchorEntity(Transform.Translation(1000, 0, 0));
        tableBlock.Entities.Add(end);
        imported.Blocks.Add(tableBlock);
        var chairBlock = new Block("Chair");
        imported.Blocks.Add(chairBlock);
        var table = new BlockReference(tableBlock, Transform.Identity);
        var chair = new BlockReference(chairBlock, Transform.Translation(1200, 0, 0));
        imported.Root.Entities.Add(table);
        imported.Root.Entities.Add(chair);
        imported.Attach(new Attachment(chair, [table], end, Attachment.OffsetOf(chair, [table], end)));

        session.Execute(new ImportCommand(document, document.Root, imported, "Dining"));

        Attachment attachment = Assert.Single(document.Attachments);
        Assert.True(attachment.IsActive);
        Assert.Empty(imported.Attachments);
        end.Placement = Transform.Translation(1500, 0, 0);
        Assert.Equal(Transform.Translation(1700, 0, 0), chair.Transform);
        session.Undo();
        Assert.Empty(document.Attachments);
        session.Redo();
        Assert.Same(attachment, Assert.Single(document.Attachments));
    }

    [Fact]
    public void An_empty_model_or_a_block_of_another_document_is_refused()
    {
        var document = new Document();
        Assert.Throws<ArgumentException>(() => new ImportCommand(document, document.Root, new Document(), "Empty"));
        var other = new Document();
        var full = new Document();
        full.Root.Entities.Add(new BrepEntity(new NoKernel(), new NoShape()));
        Assert.Throws<ArgumentException>(() => new ImportCommand(document, other.Root, full, "Part"));
    }
}
