using ModelingToolkit.Core.Editing;
using ModelingToolkit.Core.Editing.Tools;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Tests.Editing;

public sealed class SelectToolTests
{
    private readonly Document _document = new();
    private readonly BrepEntity _shape = new(new NoKernel(), new NoShape());
    private readonly BlockReference _left, _right;
    private readonly BrepEntity _loose = new(new NoKernel(), new NoShape());
    private readonly Host _host;
    private readonly SelectTool _tool = new(new NoKernel());

    public SelectToolTests()
    {
        var part = new Block("Part") { Entities = { _shape } };
        _document.Blocks.Add(part);
        _left = new BlockReference(part, Transform.Identity) { Name = "Left" };
        _right = new BlockReference(part, Transform.Translation(50, 0, 0));
        _document.Root.Entities.Add(_left);
        _document.Root.Entities.Add(_right);
        _document.Root.Entities.Add(_loose);
        _host = new Host(_document);
        _tool.Activate(_host);
    }

    private static ToolInput On(ElementReference element, ToolModifiers modifiers = ToolModifiers.None, int clicks = 1) =>
        new(new ToolPick(element.Path, element, default, default), modifiers, clicks);

    private ElementReference Face(BlockReference reference) => new([reference, _shape], ElementKind.Face, 0);

    [Fact]
    public void A_click_on_a_shape_of_the_block_selects_its_element_and_shift_adds_or_removes()
    {
        ElementReference first = new([_loose], ElementKind.Edge, 0), second = new([_loose], ElementKind.Edge, 1);
        _host.SelectEntity([_left]);

        _tool.Click(On(first));
        _tool.Click(On(second, ToolModifiers.Shift));
        _tool.Click(On(first, ToolModifiers.Shift));

        Assert.Equal([second], _host.Elements.Elements);
        Assert.Null(_host.SelectedEntity);
    }

    [Fact]
    public void A_shift_click_selects_the_innermost_component_under_the_pointer()
    {
        // A room with a table with a chair, the chair placing the part.
        var table = new Block("Table");
        var chair = new BlockReference(_left.Block, Transform.Identity) { Name = "Chair" };
        table.Entities.Add(chair);
        var room = new Block("Room");
        var tableReference = new BlockReference(table, Transform.Identity);
        room.Entities.Add(tableReference);
        _document.Blocks.Add(table);
        _document.Blocks.Add(room);
        var roomReference = new BlockReference(room, Transform.Identity);
        _document.Root.Entities.Add(roomReference);
        ElementReference face = new([roomReference, tableReference, chair, _shape], ElementKind.Face, 0);

        _tool.Click(On(face, ToolModifiers.Shift));

        Assert.Equal([roomReference, tableReference, chair], _host.SelectedEntity);
        Assert.Empty(_host.Opened);
    }

    [Fact]
    public void A_click_selects_a_component_and_a_double_click_opens_its_block()
    {
        _tool.Click(On(Face(_left)));
        Assert.Equal([_left], _host.SelectedEntity);

        _tool.Click(On(Face(_left), clicks: 2));

        Assert.Equal([_left], _host.Opened);
        Assert.Equal([_left], _host.SelectedEntity); // still selected where it was opened from
        Assert.Empty(_host.Elements.Elements);
    }

    [Fact]
    public void A_click_on_nothing_clears_the_selection_even_twice()
    {
        _tool.Click(On(Face(_left)));

        _tool.Click(new ToolInput(ToolPick.Nothing, ClickCount: 2));

        Assert.Null(_host.SelectedEntity);
        Assert.Empty(_host.Opened);
    }

    [Fact]
    public void Escape_clears_the_selection_and_is_not_taken_without_one()
    {
        _tool.Click(On(new ElementReference([_loose], ElementKind.Vertex, 0)));

        Assert.True(_tool.Key(ToolKey.Escape, ToolModifiers.None));
        Assert.Empty(_host.Elements.Elements);
        Assert.False(_tool.Key(ToolKey.Escape, ToolModifiers.None));
        Assert.False(_tool.Key(ToolKey.Enter, ToolModifiers.None));
    }

    [Fact]
    public void The_hint_tells_what_a_click_would_do_on_what_is_under_the_pointer()
    {
        Assert.Equal("Click an object to select it", _tool.Hint);
        var hints = new List<string>();
        _tool.HintChanged += (_, _) => hints.Add(_tool.Hint);

        _tool.Hover(On(Face(_left)));
        _tool.Hover(On(Face(_left)));
        _tool.Hover(On(new ElementReference([_loose], ElementKind.Vertex, 0)));
        _tool.Hover(new ToolInput(ToolPick.Nothing));

        Assert.Equal(
        [
            "Click to select Left, double-click to open its block",
            "Click to select the vertex, Shift-click to add or remove it",
            "Click an object to select it",
        ], hints);
    }

    [Fact]
    public void An_inactive_tool_has_no_host()
    {
        _tool.Deactivate();

        Assert.False(_tool.IsActive);
        Assert.Throws<InvalidOperationException>(() => _tool.Click(On(Face(_left))));
    }

    internal sealed class Host(Document document) : IToolHost
    {
        public EditSession Session { get; } = new(document);

        public EditContext Context { get; } = new(document);

        public ElementSelection Elements { get; } = new(document);

        public IReadOnlyList<Entity>? SelectedEntity { get; private set; }

        public void SelectEntity(IReadOnlyList<Entity>? path) => SelectedEntity = path;

        public List<BlockReference> Opened { get; } = [];

        public void Open(BlockReference reference) => Opened.Add(reference);

        public void ShowPreview(ToolPreview preview)
        {
        }

        public List<string> Reports { get; } = [];

        public void Report(string message) => Reports.Add(message);
    }
}
