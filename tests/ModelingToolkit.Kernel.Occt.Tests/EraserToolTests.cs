using ModelingToolkit.Core.Editing.Tools;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Kernel;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Kernel.Occt.Tests;

public sealed class EraserToolTests
{
    private readonly OcctKernel _kernel = new();
    private readonly Document _document = new();
    private readonly LineToolTests.Host _host;
    private readonly EraserTool _tool = new();
    private readonly BrepEntity _box;
    private readonly BlockReference _component;

    public EraserToolTests()
    {
        _host = new LineToolTests.Host(_document);
        _box = new BrepEntity(_kernel, _kernel.MakeBox(100, 100, 100));
        _document.Root.Entities.Add(_box);
        var part = new Block("Part") { Entities = { new BrepEntity(_kernel, _kernel.MakeBox(10, 10, 10)) } };
        _document.Blocks.Add(part);
        _component = new BlockReference(part, Transform.Translation(500, 0, 0));
        _document.Root.Entities.Add(_component);
        _tool.Activate(_host);
    }

    private ToolInput OnEdge(int edge) =>
        new(new ToolPick([_box], new ElementReference([_box], ElementKind.Edge, edge), default, default));

    private ToolInput OnComponent() =>
        new(new ToolPick([_component, _component.Block.Entities[0]], null, default, default));

    [Fact]
    public void What_the_pointer_passes_over_with_the_button_held_is_erased_in_one_step_when_let_go()
    {
        Assert.True(_tool.TakesDrags);
        int faces = _kernel.CountElements(_box.Shape).Faces;

        _tool.Press(OnEdge(0));
        _tool.Drag(OnEdge(0)); // once
        _tool.Drag(OnComponent());
        Assert.NotEmpty(_host.Preview.Lines);
        Assert.Equal(faces, _kernel.CountElements(_box.Shape).Faces); // not yet
        _tool.Release(new ToolInput(ToolPick.Nothing));

        Assert.True(_kernel.CountElements(_box.Shape).Faces < faces); // the faces the edge bounded
        Assert.Null(_component.Owner);
        Assert.Empty(_host.Preview.Lines);
        _host.Session.Undo();
        Assert.Equal(faces, _kernel.CountElements(_box.Shape).Faces);
        Assert.Same(_document.Root, _component.Owner);
        Assert.False(_host.Session.CanUndo); // one step
    }

    [Fact]
    public void Escape_keeps_what_was_marked_and_a_click_erases_what_it_is_on()
    {
        _tool.Press(OnComponent());
        Assert.True(_tool.Key(ToolKey.Escape, ToolModifiers.None));
        _tool.Release(new ToolInput(ToolPick.Nothing));
        Assert.Same(_document.Root, _component.Owner);
        Assert.False(_tool.Key(ToolKey.Escape, ToolModifiers.None)); // nothing to drop

        _tool.Click(OnComponent());

        Assert.Null(_component.Owner);
    }
}
