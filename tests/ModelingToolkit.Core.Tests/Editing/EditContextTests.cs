using ModelingToolkit.Core.Editing;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Tests.Editing;

public sealed class EditContextTests
{
    private readonly Document _document = new();
    private readonly Block _car = new("Car");
    private readonly Block _wheel = new("Wheel");
    private readonly BlockReference _carReference;
    private readonly BlockReference _frontWheel;
    private readonly BrepEntity _tyre = new(new NoKernel(), new NoShape());

    public EditContextTests()
    {
        _wheel.Entities.Add(_tyre);
        _frontWheel = new BlockReference(_wheel, Transform.Translation(0, 10, 0));
        _car.Entities.Add(_frontWheel);
        _carReference = new BlockReference(_car, Transform.Translation(100, 0, 0));
        _document.Blocks.Add(_wheel);
        _document.Blocks.Add(_car);
        _document.Root.Entities.Add(_carReference);
    }

    [Fact]
    public void The_context_of_a_document_is_its_model()
    {
        using var context = new EditContext(_document);

        Assert.Same(_document.Root, context.Block);
        Assert.False(context.IsRemoved);
    }

    [Fact]
    public void Only_the_entities_of_the_block_are_reached_not_those_inside_its_components()
    {
        using var context = new EditContext(_document, _car);

        Assert.Same(_frontWheel, context.Reach([_frontWheel]));
        Assert.Null(context.Reach([_frontWheel, _tyre])); // edited in the block of the wheel
        Assert.Null(context.Reach([_carReference])); // of the model, not of the car
        Assert.Null(context.Reach([]));
    }

    [Fact]
    public void Only_the_model_or_a_block_of_the_document_can_be_edited()
    {
        Assert.Throws<ArgumentException>(() => new EditContext(_document, new Block("Loose")));
        Assert.Throws<ArgumentException>(() => new EditContext(new Document(), _car));
    }

    [Fact]
    public void Removing_the_block_from_the_document_is_told()
    {
        using var context = new EditContext(_document, _car);
        int removed = 0;
        context.Removed += (_, _) => removed++;

        _document.Root.Entities.Remove(_carReference);
        _document.Blocks.Remove(_wheel); // another block
        Assert.Equal(0, removed);
        Assert.False(context.IsRemoved);

        _document.Blocks.Remove(_car);

        Assert.Equal(1, removed);
        Assert.True(context.IsRemoved);
    }

    [Fact]
    public void A_context_disposed_follows_the_document_no_more()
    {
        var context = new EditContext(_document, _car);
        int removed = 0;
        context.Removed += (_, _) => removed++;

        context.Dispose();
        _document.Blocks.Remove(_car);

        Assert.Equal(0, removed);
    }
}
