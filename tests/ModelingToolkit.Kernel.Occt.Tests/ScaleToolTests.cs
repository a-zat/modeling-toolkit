using ModelingToolkit.Core.Editing.Tools;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Kernel.Occt.Tests;

public sealed class ScaleToolTests
{
    private readonly OcctKernel _kernel = new();
    private readonly Document _document = new();
    private readonly LineToolTests.Host _host;
    private readonly ScaleTool _tool;
    private readonly BrepEntity _box;

    public ScaleToolTests()
    {
        _host = new LineToolTests.Host(_document);
        _tool = new ScaleTool(_kernel);
        _tool.Activate(_host);
        _box = new BrepEntity(_kernel, _kernel.MakeBox(100, 100, 100));
        var red = new Material("Red");
        _box.Paint([0], red);
        _document.Root.Entities.Add(_box);
        _host.SelectedPath = [_box];
    }

    // Looking down from above a point of the ground.
    private static ToolInput Down(double x, double y, ToolModifiers modifiers = ToolModifiers.None) =>
        new(new ToolPick(null, null, default, default,
            new PointerRay(new Point3d(x, y, 1000), new Vector3d(0, 0, -1), 1, 0)), modifiers);

    // Looking along -X at a point, from far on the right.
    private static ToolInput FromRight(double y, double z) =>
        new(new ToolPick(null, null, default, default,
            new PointerRay(new Point3d(5000, y, z), new Vector3d(-1, 0, 0), 1, 0)));

    [Fact]
    public void A_corner_of_the_box_scales_it_all_from_the_corner_opposite()
    {
        Assert.Equal("Scale", _tool.MeasurementName);
        _tool.Click(Down(100, 100)); // the corner (100, 100, 100), the nearest to the eye: (0, 0, 0) stays

        Assert.True(_tool.TypeMeasurement("2"));

        BoundingBox box = _box.GetBoundingBox();
        Assert.Equal(0, box.Min.X, precision: 6);
        Assert.Equal(200, box.Max.X, precision: 6);
        Assert.Equal(200, box.Max.Z, precision: 6);
        Assert.Equal(8e6, _kernel.ComputeVolume(_box.Shape), precision: 3);
        Assert.NotNull(_box.MaterialOf(0));
        _host.Session.Undo();
        Assert.Equal(1e6, _kernel.ComputeVolume(_box.Shape), precision: 3);
    }

    [Fact]
    public void The_middle_of_a_face_stretches_a_component_along_one_axis_to_a_size_typed()
    {
        _document.Root.Entities.Remove(_box);
        var block = new Block("Shelf") { Entities = { _box } };
        _document.Blocks.Add(block);
        var shelf = new BlockReference(block, Transform.Translation(1000, 0, 0));
        _document.Root.Entities.Add(shelf);
        _host.SelectedPath = [shelf];

        _tool.Click(FromRight(50, 50)); // the middle of the face at x = 1100
        Assert.True(_tool.TypeMeasurement("300mm"));

        BoundingBox box = shelf.GetBoundingBox();
        Assert.Equal(1000, box.Min.X, precision: 6); // the face opposite stays
        Assert.Equal(1300, box.Max.X, precision: 6);
        Assert.Equal(100, box.Max.Y, precision: 6);
        Assert.Equal(100, box.Max.Z, precision: 6);
        Assert.Same(_box, block.Entities[0]); // the block as it was: the reference is stretched
    }

    [Fact]
    public void A_shape_is_not_stretched_and_a_point_inside_the_box_takes_nothing()
    {
        _tool.Click(FromRight(50, 50));
        Assert.True(_tool.TypeMeasurement("3"));
        Assert.Equal(1e6, _kernel.ComputeVolume(_box.Shape), precision: 3);
        Assert.Contains(_host.Reports, report => report.Contains("same in every direction", StringComparison.Ordinal));

        _tool.Click(Down(30, 70)); // no corner, no middle
        Assert.False(_tool.TypeMeasurement("2"));
    }

    [Fact]
    public void Option_scales_a_copy()
    {
        _tool.Hover(Down(100, 100, ToolModifiers.Alt));
        _tool.Click(Down(100, 100, ToolModifiers.Alt));
        Assert.True(_tool.TypeMeasurement("0.5"));

        Assert.Equal(2, _document.Root.Entities.Count);
        Assert.Equal(1e6, _kernel.ComputeVolume(_box.Shape), precision: 3);
        Assert.Equal(125000, _kernel.ComputeVolume(((BrepEntity)_document.Root.Entities[1]).Shape), precision: 3);
    }
}
