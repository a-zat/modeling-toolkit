using ModelingToolkit.Core.Editing;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Tests.Editing;

public sealed class BlockDraftTests : IDisposable
{
    // A wardrobe with a door, an anchor on it and a shelf; the door a block of its own, with a panel.
    private readonly Document _document = new();
    private readonly EditSession _session;
    private readonly Block _wardrobe = new("Wardrobe");
    private readonly Block _door = new("Door");
    private readonly MeshEntity _panel = Mesh();
    private readonly BlockReference _doorReference;
    private readonly AnchorEntity _anchor = new(Transform.Translation(0, 0, 1000)) { Name = "Top" };
    private readonly MeshEntity _shelf = Mesh();
    private readonly BlockReference _placed;
    private readonly BlockDraft _draft;

    public BlockDraftTests()
    {
        _door.Entities.Add(_panel);
        _doorReference = new BlockReference(_door, Transform.Identity) { Name = "Left door" };
        _wardrobe.Entities.Add(_doorReference);
        _wardrobe.Entities.Add(_anchor);
        _wardrobe.Entities.Add(_shelf);
        _document.Blocks.Add(_door);
        _document.Blocks.Add(_wardrobe);
        _placed = new BlockReference(_wardrobe, Transform.Translation(2000, 0, 0));
        _document.Root.Entities.Add(_placed);
        _session = new EditSession(_document);
        _draft = new BlockDraft(_document, _wardrobe);
    }

    public void Dispose() => _draft.Dispose();

    private static MeshEntity Mesh() => new([new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], [new Triangle(0, 1, 2)]);

    private Block CopyOfWardrobe => _draft.Copy.Root;

    private BlockReference CopyOfDoor => (BlockReference)CopyOfWardrobe.Entities[0];

    [Fact]
    public void The_copy_is_a_document_of_its_own_with_the_block_as_its_model()
    {
        Assert.Equal("Wardrobe", CopyOfWardrobe.Name);
        Assert.Equal(3, CopyOfWardrobe.Entities.Count);
        Assert.NotSame(_doorReference, CopyOfDoor);
        Assert.Equal("Left door", CopyOfDoor.Name);
        Assert.NotSame(_door, CopyOfDoor.Block);
        Assert.Same(CopyOfDoor.Block, Assert.Single(_draft.Copy.Blocks));
        Assert.Same(_draft.Copy, CopyOfDoor.Block.Document);
        Assert.False(_draft.IsModified);

        _draft.Session.Execute(new SetTransformCommand("Move", CopyOfDoor, Transform.Translation(10, 0, 0)));

        Assert.True(_draft.IsModified);
        Assert.Equal(Transform.Identity, _doorReference.Transform); // the document is as it was
        Assert.False(_session.CanUndo);
    }

    [Fact]
    public void Saving_keeps_the_entities_copied_changed_as_their_copies_in_one_step()
    {
        _draft.Session.Execute(new SetTransformCommand("Move", CopyOfDoor, Transform.Translation(10, 0, 0)));
        _draft.Session.Execute(new RenameCommand(CopyOfDoor, "Right door"));
        _draft.Session.Execute(new DeleteCommand(CopyOfWardrobe.Entities[2]));
        var drawer = Mesh();
        _draft.Session.Execute(new AddEntityCommand("Add", CopyOfWardrobe, drawer));

        _draft.Save(_session);

        Assert.Same(_doorReference, _wardrobe.Entities[0]); // the same reference, which animations may move
        Assert.Equal(Transform.Translation(10, 0, 0), _doorReference.Transform);
        Assert.Equal("Right door", _doorReference.Name);
        Assert.Same(_anchor, _wardrobe.Entities[1]);
        Assert.Equal(3, _wardrobe.Entities.Count);
        Assert.Null(_shelf.Owner);
        Assert.NotSame(drawer, _wardrobe.Entities[2]); // a new entity of the document, like the one drawn
        Assert.Same(drawer.Vertices, ((MeshEntity)_wardrobe.Entities[2]).Vertices);
        Assert.False(_draft.IsModified);
        Assert.Equal("Save Wardrobe", _session.UndoName);

        _session.Undo();

        Assert.Equal([_doorReference, _anchor, _shelf], _wardrobe.Entities);
        Assert.Equal(Transform.Identity, _doorReference.Transform);
        Assert.Equal("Left door", _doorReference.Name);
    }

    [Fact]
    public void The_blocks_held_are_saved_too_and_those_made_in_the_copy_are_added()
    {
        _draft.Session.Execute(new DeleteCommand(CopyOfDoor.Block.Entities[0]));
        _draft.Session.Execute(new NewBlockCommand(_draft.Copy, CopyOfWardrobe, "Handle"));

        _draft.Save(_session);

        Assert.Empty(_door.Entities);
        Block handle = Assert.Single(_document.Blocks, block => block.Name == "Handle");
        Assert.Same(handle, ((BlockReference)_wardrobe.Entities[^1]).Block);
    }

    [Fact]
    public void Saving_again_goes_on_from_what_was_saved()
    {
        var drawer = Mesh();
        _draft.Session.Execute(new AddEntityCommand("Add", CopyOfWardrobe, drawer));
        _draft.Save(_session);
        Entity saved = _wardrobe.Entities[^1];

        _draft.Session.Execute(new RenameCommand(drawer, "Drawer"));
        _draft.Save(_session);

        Assert.Same(saved, _wardrobe.Entities[^1]);
        Assert.Equal("Drawer", saved.Name);
    }

    [Fact]
    public void What_saving_would_break_is_told_before()
    {
        var open = new Animation("Open", [new AnimationChannel(
            _doorReference, AnimatedProperty.Translation, AnimationInterpolation.Linear, [0, 1], [0, 0, 0, 500, 0, 0])]);
        _document.Animations.Add(open);
        var chair = new BlockReference(_door, Transform.Identity) { Name = "Chair" };
        _document.Root.Entities.Add(chair);
        _document.Attach(new Attachment(chair, [_placed], _anchor, Attachment.OffsetOf(chair, [_placed], _anchor)));
        Assert.Empty(_draft.Breaks());

        _draft.Session.Execute(new DeleteCommand(CopyOfDoor));
        _draft.Session.Execute(new DeleteCommand(CopyOfWardrobe.Entities[0])); // the anchor, now first

        Assert.Equal(
        [
            "The animation Open moves Left door, which is taken away.",
            "Chair follows an anchor that is taken away.",
            "The anchor Top is taken away.",
        ], _draft.Breaks());
    }

    [Fact]
    public void A_change_of_the_block_in_the_document_meanwhile_is_told_and_its_removal_too()
    {
        int removed = 0;
        _draft.OriginalRemoved += (_, _) => removed++;
        _document.Root.Entities.Add(Mesh()); // elsewhere
        Assert.False(_draft.IsOriginalChanged);

        _session.Execute(new RenameCommand(_shelf, "Shelf"));

        Assert.True(_draft.IsOriginalChanged);
        Assert.StartsWith("Wardrobe was changed in the model", _draft.Breaks()[0], StringComparison.Ordinal);
        _draft.Save(_session);
        Assert.False(_draft.IsOriginalChanged);
        Assert.Null(_shelf.Name); // as in the copy

        _document.Root.Entities.Remove(_placed);
        _document.Blocks.Remove(_wardrobe);
        Assert.Equal(1, removed);
    }

    [Fact]
    public void A_new_block_is_added_by_saving_with_a_reference_to_it_at_the_origin()
    {
        using BlockDraft draft = BlockDraft.ForNew(_document, _document.Root, "Shelf");
        Assert.True(draft.IsModified);
        Assert.Null(draft.Original);
        draft.Session.Execute(new AddEntityCommand("Add", draft.Copy.Root, Mesh()));

        draft.Save(_session);

        Block shelf = Assert.IsType<Block>(draft.Original);
        Assert.Contains(shelf, _document.Blocks);
        Assert.Single(shelf.Entities);
        var reference = (BlockReference)_document.Root.Entities[^1];
        Assert.Same(shelf, reference.Block);
        Assert.Equal(Transform.Identity, reference.Transform);
        Assert.False(draft.IsModified);

        _session.Undo();

        Assert.DoesNotContain(shelf, _document.Blocks);
        Assert.Same(_placed, Assert.Single(_document.Root.Entities));
    }

    [Fact]
    public void A_block_made_in_the_copy_takes_a_name_of_its_own_in_the_document_and_the_copy_follows_it()
    {
        _document.Blocks.Add(new Block("Lamp")); // which the wardrobe does not place, so its copy does not have it
        var made = new NewBlockCommand(_draft.Copy, CopyOfWardrobe, "Lamp");
        _draft.Session.Execute(made);
        Assert.Equal("Lamp", made.Reference.Block.Name);

        _draft.Save(_session);

        Block lamp = ((BlockReference)_wardrobe.Entities[^1]).Block;
        Assert.Equal("Lamp 2", lamp.Name);
        Assert.Equal("Lamp 2", made.Reference.Block.Name);
        _draft.Session.Execute(new AddEntityCommand("Add", made.Reference.Block, Mesh()));
        _draft.Save(_session); // saved again, the block keeps its name
        Assert.Equal(["Door", "Wardrobe", "Lamp", "Lamp 2"], _document.Blocks.Select(block => block.Name));
        Assert.Single(lamp.Entities);
    }

    [Fact]
    public void The_animations_brought_into_the_copy_move_what_is_saved_of_it()
    {
        var lid = new BlockReference(CopyOfDoor.Block, Transform.Identity) { Name = "Lid" };
        _draft.Session.Execute(new AddEntityCommand("Add", CopyOfWardrobe, lid));
        _draft.Copy.Animations.Add(new Animation("Lift", [new AnimationChannel(
            lid, AnimatedProperty.Translation, AnimationInterpolation.Linear, [0, 1], [0, 0, 0, 0, 0, 300])]));

        _draft.Save(_session);

        Animation lift = Assert.Single(_document.Animations);
        Assert.Same(_wardrobe.Entities[^1], Assert.Single(lift.Targets));
        _draft.Save(_session);
        Assert.Single(_document.Animations); // once
    }

    [Fact]
    public void Only_a_block_of_the_document_has_a_draft()
    {
        Assert.Throws<ArgumentException>(() => new BlockDraft(_document, _document.Root));
        Assert.Throws<ArgumentException>(() => new BlockDraft(new Document(), _wardrobe));
    }
}
