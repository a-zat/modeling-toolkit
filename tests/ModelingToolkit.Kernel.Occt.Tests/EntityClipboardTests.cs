using ModelingToolkit.Core.Editing;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Kernel.Occt.Tests;

public sealed class EntityClipboardTests
{
    private readonly OcctKernel _kernel = new();

    [Fact]
    public void An_entity_copied_inside_a_block_is_pasted_at_the_same_place_of_the_model()
    {
        var document = new Document();
        var part = new Block("Part");
        var box = new BrepEntity(_kernel, _kernel.MakeBox(10, 10, 10)) { Name = "Box" };
        part.Entities.Add(box);
        document.Blocks.Add(part);
        var reference = new BlockReference(part, Transform.Translation(100, 0, 0));
        document.Root.Entities.Add(reference);
        var clipboard = new EntityClipboard();
        var context = new EditContext(document);
        Assert.False(clipboard.CanPaste(document));

        clipboard.Copy(document, [reference, box]);
        (IEditCommand command, IReadOnlyList<Entity> pastedAll) = clipboard.Paste(document, context)!.Value;
        new EditSession(document).Execute(command);
        Entity pasted = Assert.Single(pastedAll);

        Assert.Same(document.Root, pasted.Owner);
        Assert.Equal(100, pasted.GetBoundingBox().Min.X, precision: 6);
        Assert.False(clipboard.CanPaste(new Document()));
    }

    [Fact]
    public void Several_entities_copied_are_pasted_together_in_one_step_each_at_its_place()
    {
        var document = new Document();
        var part = new Block("Part");
        var box = new BrepEntity(_kernel, _kernel.MakeBox(10, 10, 10)) { Name = "Box" };
        part.Entities.Add(box);
        document.Blocks.Add(part);
        var reference = new BlockReference(part, Transform.Translation(100, 0, 0));
        var other = new BlockReference(part, Transform.Translation(0, 300, 0)) { Name = "Other" };
        document.Root.Entities.Add(reference);
        document.Root.Entities.Add(other);
        var clipboard = new EntityClipboard();
        var context = new EditContext(document);
        var session = new EditSession(document);

        clipboard.Copy(document, [[reference, box], [other]]);
        (IEditCommand command, IReadOnlyList<Entity> pasted) = clipboard.Paste(document, context)!.Value;
        session.Execute(command);

        Assert.Equal(2, pasted.Count);
        Assert.Equal(4, document.Root.Entities.Count);
        Assert.Equal(100, pasted[0].GetBoundingBox().Min.X, precision: 6);
        Assert.Equal(300, pasted[1].GetBoundingBox().Min.Y, precision: 6);
        Assert.Equal("Other", pasted[1].Name);
        Assert.Equal("Paste", session.UndoName);
        session.Undo();
        Assert.Equal(2, document.Root.Entities.Count);
    }

    [Fact]
    public void A_reference_is_not_pasted_into_its_own_block()
    {
        var document = new Document();
        var part = new Block("Part");
        document.Blocks.Add(part);
        var reference = new BlockReference(part, Transform.Identity);
        document.Root.Entities.Add(reference);
        var clipboard = new EntityClipboard();
        using var context = new EditContext(document, part);
        clipboard.Copy(document, [reference]);

        Assert.Null(clipboard.Paste(document, context));
    }
}
