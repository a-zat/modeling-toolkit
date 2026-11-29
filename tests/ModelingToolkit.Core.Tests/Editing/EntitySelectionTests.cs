using ModelingToolkit.Core.Editing;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Tests.Editing;

public sealed class EntitySelectionTests : IDisposable
{
    private readonly Document _document = new();
    private readonly Block _table = new("Table");
    private readonly MeshEntity _top = Triangle();
    private readonly BlockReference _first;
    private readonly BlockReference _second;
    private readonly EntitySelection _selection;
    private int _changes;

    public EntitySelectionTests()
    {
        _table.Entities.Add(_top);
        _document.Blocks.Add(_table);
        _first = new BlockReference(_table, Transform.Identity);
        _second = new BlockReference(_table, Transform.Translation(1000, 0, 0));
        _document.Root.Entities.Add(_first);
        _document.Root.Entities.Add(_second);
        _selection = new EntitySelection(_document);
        _selection.Changed += (_, _) => _changes++;
    }

    public void Dispose() => _selection.Dispose();

    private static MeshEntity Triangle() => new([new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], [new(0, 1, 2)]);

    [Fact]
    public void The_path_selected_last_is_the_primary_one_and_selecting_it_again_moves_it_last()
    {
        _selection.Select([[_first], [_second]], add: false);
        Assert.Equal([_second], _selection.Primary);

        _selection.Select([[_first]], add: true);

        Assert.Equal([[_second], [_first]], _selection.Paths);
        Assert.Equal(2, _changes);
        _selection.Select([[_second], [_first]], add: false);
        Assert.Equal(2, _changes); // the same, in the same order
    }

    [Fact]
    public void Toggling_adds_or_takes_out_and_paths_that_do_not_hold_together_are_left_out()
    {
        _selection.Toggle([_first]);
        _selection.Toggle([_second, _top]);
        _selection.Toggle([_first]);
        _selection.Select([[_top]], add: true); // the top is not in the model itself

        Assert.Equal([[_second, _top]], _selection.Paths);
        _selection.Select(null);
        Assert.Equal(0, _selection.Count);
    }

    [Fact]
    public void The_targets_leave_out_what_is_inside_another_path_selected()
    {
        _selection.Select([[_first, _top], [_first], [_second, _top]], add: false);

        Assert.Equal([[_first], [_second, _top]], _selection.Targets);
    }

    [Fact]
    public void A_change_that_takes_a_path_apart_unselects_it()
    {
        _selection.Select([[_first], [_second, _top]], add: false);
        _changes = 0;

        _first.Name = "Moved"; // a property: nothing to unselect
        _table.Entities.Remove(_top);

        Assert.Equal([[_first]], _selection.Paths);
        Assert.Equal(1, _changes);
        _selection.Dispose();
        _document.Root.Entities.Remove(_first);
        Assert.Equal([[_first]], _selection.Paths); // no longer followed
    }
}
