using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Kernel;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Editing.Tools;

/// <summary>
/// Draws arcs by their ends and their bulge: a click sets the start, a second click the end (or a typed length of the
/// chord, towards the pointer), and a third how far the arc bulges from the chord (or a typed distance), on the face the
/// start is on, else on the ground, or else on the upright plane through the chord. The bulge snaps: the arc goes
/// through a point snapped to, such as a vertex, and near them it becomes half a circle or tangent to an edge that
/// ends at its start or its end.
/// </summary>
public sealed class ArcTool(IGeometryKernel kernel) : DrawingTool(kernel)
{
    private const string StartHint = "Click to start the arc.";
    private const string EndHint = "Click the end of the arc or type the length of the chord · Esc stops";
    private const string BulgeHint = "Click how far the arc bulges or type the distance · Esc stops";

    private Point3d? _start;
    private Point3d? _end;
    private Plane _plane;
    private double _bulge;
    private InferenceKind _snap; // what the bulge snaps to: half a circle, a tangent, or nothing
    private IReadOnlyList<Vector3d> _startTangents = []; // the directions of the edges ending at each end, away from it
    private IReadOnlyList<Vector3d> _endTangents = [];

    public override string Name => "Arc";

    public override void Hover(ToolInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        Last = Infer(input.Pick, _end is null ? _start : null);
        if (_end is not null)
        {
            (_bulge, _snap) = BulgeFor(Last, input.Pick);
        }
        Show();
    }

    public override void Click(ToolInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        Inference point = Infer(input.Pick, _end is null ? _start : null);
        Last = point;
        if (point.Kind == InferenceKind.None)
        {
            return;
        }
        if (_start is not { } start)
        {
            _start = point.Point;
            _startTangents = AwayFrom(point);
            _plane = PlaneAt(point);
            MeasurementName = "Length";
            Hint = EndHint;
        }
        else if (_end is null)
        {
            SetEnd(start, point.Point, AwayFrom(point));
        }
        else
        {
            DrawWith(BulgeFor(point, input.Pick).Bulge);
            return;
        }
        Show();
    }

    public override bool Key(ToolKey key, ToolModifiers modifiers)
    {
        if (key == ToolKey.Escape && _start is not null)
        {
            Restart();
            return true;
        }
        return false;
    }

    public override bool TypeMeasurement(string text)
    {
        if (_start is not { } start || !Measurements.TryParseLength(text, out double length))
        {
            return false;
        }
        if (_end is null)
        {
            Vector3d direction = ((Last?.Point ?? start) - start).Normalized();
            if (direction.Length == 0)
            {
                return false;
            }
            SetEnd(start, start + direction * length, []);
            Show();
            return true;
        }
        DrawWith(_bulge < 0 ? -length : length);
        return true;
    }

    private void SetEnd(Point3d start, Point3d end, IReadOnlyList<Vector3d> tangents)
    {
        if (start.DistanceTo(end) < 1e-6)
        {
            return;
        }
        // The plane of the start, if the chord lies on it, otherwise the upright plane through the chord.
        Vector3d chord = (end - start).Normalized();
        if (Math.Abs(_plane.Normal.Dot(chord)) > 1e-9)
        {
            Vector3d normal = chord.Cross(Vector3d.UnitZ).Normalized();
            if (normal.Length == 0)
            {
                normal = Perpendicular(chord);
            }
            _plane = new Plane(normal, normal.Dot(start - Point3d.Origin));
        }
        _end = end;
        _endTangents = tangents;
        _bulge = 0;
        _snap = InferenceKind.None;
        MeasurementName = "Bulge";
        Hint = BulgeHint;
    }

    // Across the chord, in the plane, towards the left of the chord seen from the normal.
    private Vector3d Across => _plane.Normal.Cross((_end!.Value - _start!.Value).Normalized()).Normalized();

    private Point3d Middle => _start!.Value + (_end!.Value - _start!.Value) * 0.5;

    private double BulgeTo(Point3d point) => (point - Middle).Dot(Across);

    // The bulge for a point: of the arc through it when it is snapped to something, such as a vertex; else of half a
    // circle, or of an arc tangent to an edge at an end, when its top is near, within the distance that snaps.
    private (double Bulge, InferenceKind Snap) BulgeFor(Inference point, ToolPick pick)
    {
        Point3d at = OnPlane(_plane, point, pick);
        if (point.IsSnapped && point.Kind is not (InferenceKind.AxisX or InferenceKind.AxisY or InferenceKind.AxisZ or
                InferenceKind.Parallel or InferenceKind.Perpendicular) && Through(at) is { } through)
        {
            return (through, InferenceKind.None);
        }
        double bulge = BulgeTo(at);
        double reach = pick.Ray is { } ray ? Inference.SnapDistance * ray.UnitSizeAt(at) : 0;
        Vector3d chord = (_end!.Value - _start!.Value).Normalized();
        double half = _start.Value.DistanceTo(_end.Value) / 2;
        // Tangent at the start: the arc leaves it as the edge would go on; at the end, it goes on along the edge.
        IEnumerable<double> tangents = _startTangents.Select(away => Turn(chord, -away))
            .Concat(_endTangents.Select(away => -Turn(chord, away)))
            .Where(turn => Math.Abs(turn) < Math.PI * 35 / 36)
            .Select(turn => half * Math.Tan(turn / 2));
        (double Bulge, InferenceKind Kind)[] candidates =
            [(Math.Sign(bulge) * half, InferenceKind.HalfCircle), .. tangents.Select(b => (b, InferenceKind.Tangent))];
        (double Bulge, InferenceKind Kind) nearest = candidates.MinBy(candidate => Math.Abs(candidate.Bulge - bulge));
        return Math.Abs(nearest.Bulge - bulge) < reach && Math.Abs(nearest.Bulge) > 1e-6
            ? nearest
            : (bulge, InferenceKind.None);
    }

    // The bulge of the arc from the start to the end through a point of the plane; null for a point on the line of the
    // chord, which no arc goes through.
    private double? Through(Point3d point)
    {
        Vector3d chord = (_end!.Value - _start!.Value).Normalized();
        double half = _start.Value.DistanceTo(_end.Value) / 2;
        double along = (point - Middle).Dot(chord), across = (point - Middle).Dot(Across);
        if (Math.Abs(across) < 1e-6)
        {
            return null;
        }
        // The centre is on the line across the middle of the chord, as far from the ends as from the point.
        double centre = (along * along + across * across - half * half) / (2 * across);
        double radius = Math.Sqrt(half * half + centre * centre);
        return across > 0 ? centre + radius : centre - radius;
    }

    // The angle from the chord to a direction, turning towards the side across it.
    private double Turn(Vector3d chord, Vector3d direction) =>
        Math.Atan2(direction.Dot(Across), direction.Dot(chord));

    // The directions away from a point snapped to along the edges that end at it: those of the geometry being edited,
    // from their exact curves, and those of a mesh, from their polylines.
    private List<Vector3d> AwayFrom(Inference point)
    {
        List<Vector3d> directions = [];
        if (point.Kind != InferenceKind.Endpoint)
        {
            return directions;
        }
        Point3d at = point.Point;
        foreach (BrepEntity entity in Host.Context.Block.Entities.OfType<BrepEntity>())
        {
            for (int index = 0; index < entity.Kernel.CountElements(entity.Shape).Edges; index++)
            {
                EdgeInfo edge = entity.Kernel.GetEdgeInfo(entity.Shape, index);
                if (edge.IsClosed)
                {
                    continue;
                }
                if (edge.Start.DistanceTo(at) < 1e-6)
                {
                    directions.Add(edge.StartTangent.Normalized());
                }
                if (edge.End.DistanceTo(at) < 1e-6)
                {
                    directions.Add(-edge.EndTangent.Normalized());
                }
            }
        }
        foreach (IReadOnlyList<Point3d> edge in point.Edges ?? [])
        {
            if (edge.Count >= 2 && edge[0].DistanceTo(at) < 1e-6)
            {
                directions.Add((edge[1] - edge[0]).Normalized());
            }
            else if (edge.Count >= 2 && edge[^1].DistanceTo(at) < 1e-6)
            {
                directions.Add((edge[^2] - edge[^1]).Normalized());
            }
        }
        return directions;
    }

    private void DrawWith(double bulge)
    {
        if (Math.Abs(bulge) < 1e-6)
        {
            Host.Report("An arc needs to bulge from the line between its ends.");
            return;
        }
        if (Draw("Arc", [new ArcCurve(_start!.Value, Middle + Across * bulge, _end!.Value)]).Drawn)
        {
            Restart();
        }
    }

    protected override void Restart()
    {
        _start = null;
        _end = null;
        _snap = InferenceKind.None;
        MeasurementName = "Length";
        Hint = StartHint;
        Measurement = null;
        Show();
    }

    protected override void Show()
    {
        if (!IsActive)
        {
            return;
        }
        if (_start is { } start && _end is { } end)
        {
            Measurement = Measurements.Format(Math.Abs(_bulge));
            List<PreviewLine> lines = [new PreviewLine(start, end)];
            double half = start.DistanceTo(end) / 2;
            if (Math.Abs(_bulge) > 1e-6)
            {
                // The circle through the ends and the top of the bulge, and the sweep from the start to the end.
                double radius = (half * half + _bulge * _bulge) / (2 * Math.Abs(_bulge));
                Point3d centre = Middle + Across * (_bulge - Math.Sign(_bulge) * radius);
                double sweep = 4 * Math.Atan(_bulge / half);
                lines.AddRange(Around(centre, start - centre, _plane.Normal, -sweep).Select(line => line with { Along = _snap }));
            }
            // Snapped, the top of the arc is the point shown, of the kind it snaps to.
            Host.ShowPreview(new ToolPreview(lines, _snap == InferenceKind.None ? Last
                : new Inference(_snap, Middle + Across * _bulge)));
            return;
        }
        if (_start is { } from && Last is { Kind: not InferenceKind.None } last)
        {
            Measurement = Measurements.Format(from.DistanceTo(last.Point));
            Host.ShowPreview(new ToolPreview([new PreviewLine(from, last.Point, last.Direction is null ? InferenceKind.None : last.Kind)], last));
            return;
        }
        Measurement = _start is null ? null : Measurements.Format(0);
        Host.ShowPreview(Last is { Kind: not InferenceKind.None } point ? new ToolPreview([], point) : ToolPreview.Empty);
    }
}
