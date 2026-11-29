using System.Globalization;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Kernel;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Editing.Tools;

/// <summary>
/// Scales an entity of the block being edited, the one selected or else the one clicked, by a point of its box, turned
/// with it: a corner scales it the same in every direction, the middle of a face along the axis across the face, the
/// middle of an edge along the two axes across the edge; the point opposite stays. A click takes the point, a second one
/// puts it where it goes. A factor can be typed ("2", "0.5"), or a length with its unit ("500mm") for the new size of
/// the box along the axis scaled, or between the point taken and the one that stays. With Option (Alt) held, a copy is
/// scaled. A B-rep shape is scaled the same in every direction only.
/// </summary>
public sealed class ScaleTool(IGeometryKernel kernel) : TransformTool(kernel)
{
    private const string GripHint = "Click a corner of the box to scale it all, the middle of a face or an edge to stretch it";
    private const string FactorHint = "Click where the point goes, or type the factor or a size · ⌥ copies";

    // The point taken, in the coordinates of the box: the axes it scales and the point that stays.
    private (Point3d Grip, Point3d Stays, bool[] Scaled)? _taken;
    private Transform _frame = Transform.Identity; // of the box, in the block being edited
    private BoundingBox _box = BoundingBox.Empty;
    private Vector3d _factors = new(1, 1, 1);

    public override string Name => "Scale";

    public override void Hover(ToolInput input)
    {
        Follow(input);
        Track(input.Pick);
        Show();
    }

    public override void Click(ToolInput input)
    {
        Follow(input);
        Track(input.Pick);
        if (Last is not { Kind: not InferenceKind.None } point)
        {
            return;
        }
        if (_taken is null)
        {
            if (!TakeTarget(input.Pick))
            {
                return;
            }
            (_frame, _box) = Targets.Count == 1
                ? BoxOf(Target!)
                : (Transform.Identity, Targets.Aggregate(BoundingBox.Empty, (all, entity) => all.Union(entity.GetBoundingBox())));
            if (_box.IsEmpty || Taken(_frame.Inverse().Apply(point.Point)) is not { } taken)
            {
                Host.Report("Click a corner of the box of the selection, or the middle of one of its faces or edges.");
                Restart();
                return;
            }
            _taken = taken;
            _factors = new Vector3d(1, 1, 1);
            Hint = FactorHint;
            Show();
            return;
        }
        ScaleBy(_factors);
    }

    public override bool Key(ToolKey key, ToolModifiers modifiers)
    {
        if (key == ToolKey.Escape && _taken is not null)
        {
            Restart();
            return true;
        }
        return false;
    }

    /// <summary>A factor typed, or a length with its unit for the new size along the axis scaled.</summary>
    public override bool TypeMeasurement(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_taken is not { } taken)
        {
            return false;
        }
        string value = text.Trim().Replace(',', '.');
        double factor;
        if (value.Length > 0 && char.IsDigit(value[^1]))
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out factor))
            {
                return false;
            }
        }
        else if (Measurements.TryParseLength(value, out double length))
        {
            factor = length / taken.Grip.DistanceTo(taken.Stays);
        }
        else
        {
            return false;
        }
        if (!double.IsFinite(factor) || factor <= 0)
        {
            return false;
        }
        ScaleBy(Along(taken, factor));
        return true;
    }

    // The box of an entity, turned with it: that of the block of a reference, in the frame of the reference.
    private static (Transform Frame, BoundingBox Box) BoxOf(Entity entity) => entity is BlockReference reference
        ? (reference.Transform, reference.Block.GetBoundingBox())
        : (Transform.Identity, entity.GetBoundingBox());

    // What a point of the box takes: along each axis, an end of the box scales that axis, the other end staying; the
    // middle leaves it. Null for a point that is no corner and no middle of a face or an edge.
    private (Point3d Grip, Point3d Stays, bool[] Scaled)? Taken(Point3d local)
    {
        double[] at = [local.X, local.Y, local.Z];
        double[] min = [_box.Min.X, _box.Min.Y, _box.Min.Z];
        double[] max = [_box.Max.X, _box.Max.Y, _box.Max.Z];
        var stays = new double[3];
        var scaled = new bool[3];
        for (int axis = 0; axis < 3; axis++)
        {
            double tolerance = Math.Max(1e-6, 1e-6 * (max[axis] - min[axis]));
            if (max[axis] - min[axis] <= tolerance)
            {
                stays[axis] = at[axis]; // a flat box does not scale across
            }
            else if (Math.Abs(at[axis] - min[axis]) <= tolerance || Math.Abs(at[axis] - max[axis]) <= tolerance)
            {
                scaled[axis] = true;
                stays[axis] = Math.Abs(at[axis] - min[axis]) <= tolerance ? max[axis] : min[axis];
            }
            else if (Math.Abs(at[axis] - (min[axis] + max[axis]) / 2) <= tolerance)
            {
                stays[axis] = at[axis];
            }
            else
            {
                return null;
            }
        }
        return scaled.Any(axis => axis) ? (local, new Point3d(stays[0], stays[1], stays[2]), scaled) : null;
    }

    // The factors along the axes of the box for a point taken brought where the pointer is.
    private void Track(ToolPick pick)
    {
        Point3d? from = _taken is { } taken ? _frame.Apply(taken.Grip) : null;
        Last = Infer(pick, from);
        if (_taken is not { } current || Last.Kind == InferenceKind.None)
        {
            return;
        }
        Point3d to = _frame.Inverse().Apply(Last.Point);
        if (current.Scaled.All(axis => axis))
        {
            // A corner: the same in every direction, as far as the point goes along the diagonal.
            Vector3d diagonal = current.Grip - current.Stays;
            _factors = Along(current, (to - current.Stays).Dot(diagonal) / diagonal.Dot(diagonal));
            return;
        }
        double Factor(int axis, double grip, double stays, double point) =>
            current.Scaled[axis] ? (point - stays) / (grip - stays) : 1;
        _factors = new Vector3d(
            Factor(0, current.Grip.X, current.Stays.X, to.X),
            Factor(1, current.Grip.Y, current.Stays.Y, to.Y),
            Factor(2, current.Grip.Z, current.Stays.Z, to.Z));
    }

    // One factor along the axes the point taken scales.
    private static Vector3d Along((Point3d Grip, Point3d Stays, bool[] Scaled) taken, double factor) => new(
        taken.Scaled[0] ? factor : 1, taken.Scaled[1] ? factor : 1, taken.Scaled[2] ? factor : 1);

    // The scaling in the block being edited: along the axes of the box, from the point that stays.
    private Transform Scaling(Vector3d factors)
    {
        Point3d stays = _taken!.Value.Stays;
        var local = new Transform(
            factors.X, 0, 0, stays.X * (1 - factors.X),
            0, factors.Y, 0, stays.Y * (1 - factors.Y),
            0, 0, factors.Z, stays.Z * (1 - factors.Z));
        return _frame * local * _frame.Inverse();
    }

    private void ScaleBy(Vector3d factors)
    {
        if (_taken is null)
        {
            return;
        }
        if (factors.X <= 1e-9 || factors.Y <= 1e-9 || factors.Z <= 1e-9 ||
            !double.IsFinite(factors.X) || !double.IsFinite(factors.Y) || !double.IsFinite(factors.Z))
        {
            Host.Report("The factor of a scaling must be positive.");
            return;
        }
        bool unchanged = Math.Abs(factors.X - 1) < 1e-12 && Math.Abs(factors.Y - 1) < 1e-12 && Math.Abs(factors.Z - 1) < 1e-12;
        if (!unchanged)
        {
            Apply(Scaling(factors)); // a refusal is reported
        }
        Restart();
    }

    protected override void Restart()
    {
        _taken = null;
        _factors = new Vector3d(1, 1, 1);
        _frame = Transform.Identity;
        _box = BoundingBox.Empty;
        ReleaseTarget();
        MeasurementName = "Scale";
        Hint = GripHint;
        Measurement = null;
        Show();
    }

    protected override void Show()
    {
        if (!IsActive)
        {
            return;
        }
        Inference? point = Last is { Kind: not InferenceKind.None } last ? last : null;
        var lines = new List<PreviewLine>();
        if (_taken is { } taken)
        {
            double[] shown = [.. new[] { _factors.X, _factors.Y, _factors.Z }
                .Where((_, axis) => taken.Scaled[axis]).Distinct()];
            Measurement = string.Join("; ", shown.Select(factor =>
                Math.Round(factor, 3).ToString("0.###", CultureInfo.InvariantCulture)));
            Transform scaling = _factors.X > 1e-9 && _factors.Y > 1e-9 && _factors.Z > 1e-9
                ? Scaling(_factors)
                : Transform.Identity;
            lines.AddRange(Transformed(Edges(), scaling));
            if (point is not null)
            {
                lines.Add(new PreviewLine(_frame.Apply(taken.Grip), point.Point,
                    point.Direction is null ? InferenceKind.None : point.Kind));
            }
        }
        Host.ShowPreview(new ToolPreview(lines, point));
    }

    // The twelve edges of the box, turned with the entity.
    private List<PreviewLine> Edges()
    {
        Point3d Corner(int i) => _frame.Apply(new Point3d(
            (i & 1) == 0 ? _box.Min.X : _box.Max.X, (i & 2) == 0 ? _box.Min.Y : _box.Max.Y,
            (i & 4) == 0 ? _box.Min.Z : _box.Max.Z));
        var lines = new List<PreviewLine>();
        for (int i = 0; i < 8; i++)
        {
            foreach (int bit in new[] { 1, 2, 4 })
            {
                if ((i & bit) == 0)
                {
                    lines.Add(new PreviewLine(Corner(i), Corner(i | bit)));
                }
            }
        }
        return lines;
    }
}
