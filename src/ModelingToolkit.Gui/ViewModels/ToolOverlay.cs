using Avalonia.Media;
using ModelingToolkit.Core.Editing.Tools;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Gui.Viewport;

namespace ModelingToolkit.Gui.ViewModels;

/// <summary>
/// What a tool shows, as the 3D view draws it: lines in the colour of what they follow (the red, green and blue axes,
/// magenta for parallels and perpendiculars), and the point inferred with a marker and the name of its kind.
/// </summary>
internal static class ToolOverlay
{
    private static readonly Color Red = Color.FromRgb(0xD8, 0x32, 0x2A);
    private static readonly Color Green = Color.FromRgb(0x2E, 0x9E, 0x44);
    private static readonly Color Blue = Color.FromRgb(0x2F, 0x6F, 0xDE);
    private static readonly Color Magenta = Color.FromRgb(0xC2, 0x38, 0xC2);
    private static readonly Color Cyan = Color.FromRgb(0x14, 0xA3, 0xB8);
    private static readonly Color Gold = Color.FromRgb(0xE0, 0xA8, 0x16);

    // The edges snapped to, in a colour of no axis, so as not to be taken for one.
    private static readonly Color Snapped = Color.FromRgb(0xF2, 0x7A, 0x1A);
    private const double GuideReach = 100_000;
    private const int GuidePieces = 100;

    /// <param name="dark">Whether the theme is dark.</param>
    /// <param name="cad">Whether the view draws in the CAD render style, on white.</param>
    /// <param name="guides">The guide lines to show, dashed and endless (100 m each way).</param>
    public static ViewOverlay Of(ToolPreview preview, bool dark, bool cad, IReadOnlyList<GuideLine>? guides = null)
    {
        ArgumentNullException.ThrowIfNull(preview);
        // A plain line looks as the edge it will be: as Mtk.Viewport.Edge, one pixel wide, or as the outlines of the
        // CAD style (Mtk.Viewport.Outline, 1.5 wide); lines along an axis or an edge stand out, wider, in its colour.
        (Color plain, double width) = cad ? (Color.FromRgb(0x16, 0x18, 0x1C), 1.5)
            : dark ? (Color.FromRgb(0x7D, 0x86, 0x93), 1.0) : (Color.FromRgb(0x4B, 0x55, 0x63), 1.0);
        List<OverlayLine> lines = [.. preview.Lines.Select(line => ColorOf(line.Along) is { } color
            ? new OverlayLine([line.Start, line.End], color, 2)
            : new OverlayLine([line.Start, line.End], plain, width))];
        Color guideColor = dark ? Color.FromRgb(0x9A, 0xA3, 0xB0) : Color.FromRgb(0x5B, 0x64, 0x72);
        foreach (GuideLine guide in guides ?? [])
        {
            // In pieces, so that none reaches behind the camera, where its dashes would be lost.
            Point3d[] points = [.. Enumerable.Range(-GuidePieces, 2 * GuidePieces + 1)
                .Select(i => guide.Point + guide.Direction * (GuideReach * i / GuidePieces))];
            lines.Add(new OverlayLine(points, guideColor, 1, 4));
        }
        List<OverlayMarker> markers = [];
        List<OverlayLabel> labels = [];
        if (preview.Inference is { } inference && MarkerOf(inference.Kind) is { } marker)
        {
            // The edges snapped to, all those that meet at a corner, or the circle whose centre it is, over the face under
            // them that the view may tint.
            foreach (IReadOnlyList<Point3d> edge in inference.Edges ?? [])
            {
                lines.Add(new OverlayLine(edge, Snapped, 3));
            }
            markers.Add(new OverlayMarker(inference.Point, marker.Color, marker.Shape));
            labels.Add(new OverlayLabel(inference.Point, $"  {NameOf(inference)}", Color.FromRgb(0x1C, 0x1F, 0x24),
                Color.FromRgb(0xFF, 0xFF, 0xFF)));
        }
        return new ViewOverlay(lines, markers, labels);
    }

    /// <summary>The name of a point inferred, as the 3D view shows it next to the point.</summary>
    public static string NameOf(Inference inference)
    {
        ArgumentNullException.ThrowIfNull(inference);
        string name = inference is { OfObject: true, Kind: InferenceKind.AxisX or InferenceKind.AxisY or InferenceKind.AxisZ }
            ? inference.Kind switch
            {
                InferenceKind.AxisX => "On local red axis",
                InferenceKind.AxisY => "On local green axis",
                _ => "On local blue axis",
            }
            : NameOf(inference.Kind);
        // Where an axis crosses an edge: on both.
        return inference is { Kind: InferenceKind.AxisX or InferenceKind.AxisY or InferenceKind.AxisZ, Edges: not null }
            ? $"{name}, on edge"
            : name;
    }

    /// <summary>The name of a kind of point, as the 3D view shows it next to the point.</summary>
    public static string NameOf(InferenceKind kind) => kind switch
    {
        InferenceKind.Endpoint => "Endpoint",
        InferenceKind.Midpoint => "Midpoint",
        InferenceKind.Centre => "Centre of face",
        InferenceKind.OnEdge => "On edge",
        InferenceKind.OnFace => "On face",
        InferenceKind.Origin => "Origin",
        InferenceKind.AxisX => "On red axis",
        InferenceKind.AxisY => "On green axis",
        InferenceKind.AxisZ => "On blue axis",
        InferenceKind.Parallel => "Parallel to edge",
        InferenceKind.Perpendicular => "Perpendicular to edge",
        InferenceKind.OnGuide => "On guide",
        InferenceKind.Intersection => "Intersection",
        InferenceKind.CircleCentre => "Centre",
        InferenceKind.HalfCircle => "Half circle",
        InferenceKind.Tangent => "Tangent",
        _ => string.Empty,
    };

    private static Color? ColorOf(InferenceKind along) => along switch
    {
        InferenceKind.AxisX => Red,
        InferenceKind.AxisY => Green,
        InferenceKind.AxisZ => Blue,
        InferenceKind.Parallel or InferenceKind.Perpendicular or InferenceKind.HalfCircle or InferenceKind.Tangent => Magenta,
        _ => null,
    };

    // Each kind of point has a shape and a colour of its own, so that it is told without its name: a dot for a point
    // (an end, where guides cross), a triangle for a middle, an X for a point along a line (an edge, a guide), a
    // target for a centre (of a circle, of a face of a box, the origin), a diamond on a face, a ring along a direction
    // in its colour, magenta for a direction or a curve that keeps to an edge (parallel, perpendicular, tangent, half a
    // circle). Red, green and blue are those of the axes only where the point is along one.
    private static (Color Color, MarkerShape Shape)? MarkerOf(InferenceKind kind) => kind switch
    {
        InferenceKind.Endpoint => (Green, MarkerShape.Dot),
        InferenceKind.Midpoint => (Cyan, MarkerShape.Triangle),
        InferenceKind.OnEdge => (Red, MarkerShape.Cross),
        InferenceKind.OnFace => (Blue, MarkerShape.Diamond),
        InferenceKind.CircleCentre => (Magenta, MarkerShape.Target),
        InferenceKind.Centre => (Blue, MarkerShape.Target),
        InferenceKind.Origin => (Gold, MarkerShape.Target),
        InferenceKind.OnGuide => (Gold, MarkerShape.Cross),
        InferenceKind.Intersection => (Gold, MarkerShape.Dot),
        InferenceKind.AxisX or InferenceKind.AxisY or InferenceKind.AxisZ or InferenceKind.Parallel
            or InferenceKind.Perpendicular or InferenceKind.HalfCircle or InferenceKind.Tangent
            => (ColorOf(kind)!.Value, MarkerShape.Circle),
        _ => null, // on the ground, nothing to point out
    };
}
