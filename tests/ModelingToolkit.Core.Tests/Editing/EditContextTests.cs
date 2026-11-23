using ModelingToolkit.Core.Editing;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Tests.Editing;

public sealed class EditContextTests : IDisposable
{
    private readonly Document _document = new();
    private readonly Block _car = new("Car");
    private readonly Block _wheel = new("Wheel");
    private readonly BlockReference _carReference;
    private readonly BlockReference _frontWheel;
    private readonly BrepEntity _tyre = new(new NoKernel(), new NoShape());
    private readonly EditContext _context;
    private int _changes;

    public EditContextTests()
    {
        _wheel.Entities.Add(_tyre);
        _frontWheel = new BlockReference(_wheel, Transform.Translation(0, 10, 0));
        _car.Entities.Add(_frontWheel);
        _carReference = new BlockReference(_car, Transform.Translation(100, 0, 0));
        _document.Blocks.Add(_wheel);
        _document.Blocks.Add(_car);
        _document.Root.Entities.Add(_carReference);
        _context = new EditContext(_document);
        _context.Changed += (_, _) => _changes++;
    }

    public void Dispose() => _context.Dispose();

    [Fact]
    public void The_model_is_the_first_context()
    {
        Assert.True(_context.IsAtRoot);
        Assert.Same(_document.Root, _context.Root);
        Assert.Same(_document.Root, _context.Block);
        Assert.Equal(Transform.Identity, _context.Placement);
    }

    [Fact]
    public void A_context_rooted_in_a_block_sees_paths_and_places_from_that_block()
    {
        using var context = new EditContext(_document, _car);

        Assert.True(context.IsAtRoot);
        Assert.Same(_car, context.Block);
        Assert.Equal(Transform.Identity, context.Placement); // in the coordinates of the car, not where it is placed
        Assert.Equal((_frontWheel, Transform.Identity), context.Reach([_frontWheel]));
        Assert.Throws<ArgumentException>(() => context.Enter(_carReference)); // in the model, not in the car

        context.Enter(_frontWheel);

        Assert.Same(_wheel, context.Block);
        Assert.Equal(Transform.Translation(0, 10, 0), context.Placement);
        Assert.Equal([_tyre], context.Within([_frontWheel, _tyre]));
        Assert.Null(context.Within([_carReference, _frontWheel, _tyre])); // a path from the model
    }

    [Fact]
    public void Only_the_model_or_a_block_of_the_document_can_be_the_root()
    {
        Assert.Throws<ArgumentException>(() => new EditContext(_document, new Block("Loose")));
        Assert.Throws<ArgumentException>(() => new EditContext(new Document(), _car));
    }

    [Fact]
    public void Removing_the_root_from_the_document_is_told_and_leaves_the_references_entered()
    {
        using var context = new EditContext(_document, _car);
        int removed = 0, changes = 0;
        context.RootRemoved += (_, _) => removed++;
        context.Changed += (_, _) => changes++;
        context.Enter(_frontWheel);

        _document.Root.Entities.Remove(_carReference);
        _document.Blocks.Remove(_wheel); // another block
        Assert.Equal(0, removed);
        Assert.False(context.IsRootRemoved);

        _document.Blocks.Remove(_car);

        Assert.Equal(1, removed);
        Assert.True(context.IsRootRemoved);
        Assert.True(context.IsAtRoot);
        Assert.Equal(1, changes); // the enter; the removal is told by RootRemoved alone
    }

    [Fact]
    public void A_context_disposed_follows_the_document_no_more()
    {
        var context = new EditContext(_document, _car);
        int removed = 0;
        context.RootRemoved += (_, _) => removed++;
        context.Enter(_frontWheel);

        context.Dispose();
        _car.Entities.Remove(_frontWheel);
        _document.Blocks.Remove(_car);

        Assert.Equal([_frontWheel], context.Path);
        Assert.Equal(0, removed);
    }

    [Fact]
    public void Entering_references_edits_their_blocks_where_they_place_them()
    {
        _context.Enter(_carReference);
        _context.Enter(_frontWheel);

        Assert.Equal([_carReference, _frontWheel], _context.Path);
        Assert.Same(_wheel, _context.Block);
        Assert.Equal(Transform.Translation(100, 10, 0), _context.Placement);

        _context.Leave();
        Assert.Same(_car, _context.Block);
        _context.Enter(_frontWheel);
        _context.LeaveAll();
        _context.LeaveAll();
        _context.Leave();
        Assert.True(_context.IsAtRoot);
        Assert.Equal(5, _changes);
    }

    [Fact]
    public void Only_a_reference_of_the_block_being_edited_can_be_entered()
    {
        Assert.Throws<ArgumentException>(() => _context.Enter(_frontWheel)); // in the car, not in the model
        Assert.Throws<ArgumentException>(() => _context.Enter(new BlockReference(_car, Transform.Identity)));
        Assert.Equal(0, _changes);
    }

    [Fact]
    public void A_path_is_seen_from_the_block_being_edited()
    {
        Assert.Equal([_carReference, _frontWheel, _tyre], _context.Within([_carReference, _frontWheel, _tyre]));

        _context.Enter(_carReference);

        Assert.Equal([_frontWheel, _tyre], _context.Within([_carReference, _frontWheel, _tyre]));
        Assert.Null(_context.Within([_carReference])); // the reference entered is not in its block
        Assert.Null(_context.Within([new BlockReference(_car, Transform.Identity), _frontWheel]));
    }

    [Fact]
    public void Removing_a_reference_entered_leaves_its_block()
    {
        _context.Enter(_carReference);
        _context.Enter(_frontWheel);
        _carReference.Transform = Transform.Identity;
        Assert.Equal(2, _context.Path.Count);

        _car.Entities.Remove(_frontWheel);

        Assert.Equal([_carReference], _context.Path);
        _document.Root.Entities.Clear();
        Assert.True(_context.IsAtRoot);
        Assert.Equal(4, _changes);
    }
    [Fact]
    public void An_entity_of_the_block_being_edited_is_reached_with_the_placement_of_the_block()
    {
        Assert.Equal((_carReference, Transform.Identity), _context.Reach([_carReference]));
        Assert.Null(_context.Reach([_carReference, _frontWheel])); // inside the car

        _context.Enter(_carReference);

        Assert.Equal((_frontWheel, Transform.Translation(100, 0, 0)), _context.Reach([_carReference, _frontWheel]));
    }

}
