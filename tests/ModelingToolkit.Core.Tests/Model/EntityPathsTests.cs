using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Tests.Model;

public sealed class EntityPathsTests
{
    private readonly Document _document = new();
    private readonly Block _wheel = new("Wheel");
    private readonly Block _axle = new("Axle");
    private readonly MeshEntity _tyre = new([new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], [new(0, 1, 2)]);
    private readonly BlockReference _left;
    private readonly BlockReference _front;

    public EntityPathsTests()
    {
        _wheel.Entities.Add(_tyre);
        _left = new BlockReference(_wheel, Transform.Translation(-500, 0, 0));
        _axle.Entities.Add(_left);
        _front = new BlockReference(_axle, Transform.Translation(0, 1000, 0));
        _document.Blocks.AddRange([_wheel, _axle]);
        _document.Root.Entities.Add(_front);
    }

    [Fact]
    public void The_placement_of_a_path_composes_its_references_the_outermost_first()
    {
        Assert.Equal(Transform.Translation(-500, 1000, 0), EntityPaths.Placement([_front, _left, _tyre]));
        Assert.Equal(Transform.Translation(-500, 1000, 0), EntityPaths.PlacementOfLast([_front, _left, _tyre]));
        Assert.Equal(Transform.Translation(0, 1000, 0), EntityPaths.PlacementOfLast([_front, _left]));
        Assert.Equal(Transform.Translation(-500, 2000, 0), EntityPaths.Placement([_front, _left],
            reference => reference == _front ? Transform.Translation(0, 2000, 0) : reference.Transform));
    }

    [Fact]
    public void Paths_are_the_same_when_they_hold_the_same_entities()
    {
        IReadOnlyList<Entity> path = [_front, _left, _tyre];
        IReadOnlyList<Entity> again = new List<Entity> { _front, _left, _tyre };

        Assert.True(EntityPaths.Same(path, again));
        Assert.Equal(EntityPaths.Comparer.GetHashCode(path), EntityPaths.Comparer.GetHashCode(again));
        Assert.False(EntityPaths.Same(path, [_front, _left]));
        Assert.True(EntityPaths.StartsWith(path, [_front, _left]));
        Assert.True(EntityPaths.StartsWith(path, [_left], at: 1));
        Assert.False(EntityPaths.StartsWith(path, [_left]));
        Assert.False(EntityPaths.StartsWith([_front], path));
    }

    [Fact]
    public void A_path_holds_together_while_each_entity_is_in_the_block_of_the_reference_before_it()
    {
        Assert.True(EntityPaths.IsIn([_front, _left, _tyre], _document.Root, _document));
        Assert.True(EntityPaths.IsIn([_left, _tyre], _axle, _document));
        Assert.False(EntityPaths.IsIn([_left, _tyre], _document.Root, _document));
        Assert.False(EntityPaths.IsIn([_front, _left, _tyre], _document.Root, new Document()));

        _axle.Entities.Remove(_left);

        Assert.False(EntityPaths.IsIn([_front, _left, _tyre], _document.Root, _document));
    }
}
