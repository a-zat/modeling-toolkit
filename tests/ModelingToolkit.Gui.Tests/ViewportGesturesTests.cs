using Avalonia.Input;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;
using ModelingToolkit.Gui.Viewport;

namespace ModelingToolkit.Gui.Tests;

public sealed class ViewportGesturesTests
{
    private static readonly MeshEntity Seat = new([new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], [new(0, 1, 2)]);
    private static readonly BlockReference Chair = new(new Block("Chair") { Entities = { Seat } }, Transform.Identity);

    private static PressKind Press(bool walking = false, bool left = true, KeyModifiers modifiers = KeyModifiers.None,
        bool takesDrags = false, int? handle = null, IReadOnlyList<Entity>? grabbable = null,
        IReadOnlyList<Entity>? under = null, bool middleOrbits = false) =>
        ViewportGestures.Classify(walking, left, modifiers, windowSelection: true, KeyModifiers.Meta, takesDrags, handle,
            grabbable, under, middleOrbits);

    [Fact]
    public void A_press_begins_what_comes_first_among_what_it_can_be()
    {
        Assert.Equal(PressKind.Look, Press(walking: true, modifiers: KeyModifiers.Meta));
        Assert.Equal(PressKind.Window, Press(modifiers: KeyModifiers.Meta, takesDrags: true));
        Assert.Equal(PressKind.ToolDrag, Press(takesDrags: true, handle: 0));
        Assert.Equal(PressKind.Handle, Press(handle: 0, grabbable: [Chair], under: [Chair, Seat]));
        Assert.Equal(PressKind.Body, Press(grabbable: [Chair], under: [Chair, Seat], middleOrbits: true));
        Assert.Equal(PressKind.LeftPress, Press(grabbable: [Chair], under: [Seat], middleOrbits: true));
        Assert.Equal(PressKind.Viewer, Press(grabbable: [Chair], under: [Chair, Seat], modifiers: KeyModifiers.Shift));
        Assert.Equal(PressKind.Viewer, Press(left: false, takesDrags: true, middleOrbits: true));
    }

    [Fact]
    public void The_nearest_point_within_reach_is_taken()
    {
        (double X, double Y)[] points = [(0, 0), (10, 0), (100, 100)];

        Assert.Equal(1, ViewportGestures.Nearest(points, 8, 1, reach: 12));
        Assert.Null(ViewportGestures.Nearest(points, 50, 50, reach: 12));
    }
}
