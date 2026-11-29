using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Kernel;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Editing.Tools;

/// <summary>
/// A tool that takes points under the pointer, inferred as drawing does: snapped to the vertices, edges and faces near
/// it, to the axes and to the guides, one direction possibly locked by an arrow key. Points are in the coordinates of the
/// block being edited, as the 3D view shows it. The tools that draw, move or measure derive from it.
/// </summary>
public abstract class PointingTool(IGeometryKernel kernel) : Tool
{
    private readonly Dictionary<IKernelShape, Point3d[]> _vertices = []; // of each shape, in its coordinates

    protected IGeometryKernel Kernel { get; } = kernel ?? throw new ArgumentNullException(nameof(kernel));

    protected InferenceEngine Inference { get; } = new();

    /// <summary>The point under the pointer, as last inferred; null before the pointer moves.</summary>
    protected Inference? Last { get; set; }

    /// <summary>The direction locked by an arrow key, of unit length; null for none.</summary>
    protected Vector3d? Locked { get; private set; }

    private InferenceKind _lockedKind = InferenceKind.None;

    /// <summary>
    /// Locks the direction on the axis of an arrow key (right X, left Y, up Z) or, for the down arrow, parallel to the
    /// edge last pointed at; the same key again unlocks it.
    /// </summary>
    protected void Lock(ToolKey key)
    {
        (InferenceKind kind, Vector3d? direction) = key switch
        {
            ToolKey.Right => (InferenceKind.AxisX, Vector3d.UnitX),
            ToolKey.Left => (InferenceKind.AxisY, Vector3d.UnitY),
            ToolKey.Up => (InferenceKind.AxisZ, Vector3d.UnitZ),
            _ => (InferenceKind.Parallel, Inference.Reference),
        };
        bool unlock = _lockedKind == kind || direction is null;
        Locked = unlock ? null : direction!.Value.Normalized();
        _lockedKind = unlock ? InferenceKind.None : kind;
    }

    /// <summary>Locks the direction on one of unit length, as across the face a point was taken on.</summary>
    protected void LockTo(Vector3d direction)
    {
        Locked = direction.Normalized();
        _lockedKind = InferenceKind.Centre;
    }

    protected void Unlock()
    {
        Locked = null;
        _lockedKind = InferenceKind.None;
    }

    /// <summary>Drops what is being drawn, and shows the hint to start again.</summary>
    protected abstract void Restart();

    /// <summary>Shows what is being drawn, from <see cref="Last"/>.</summary>
    protected abstract void Show();

    protected override void OnActivated()
    {
        Inference.Reset();
        Restart();
    }

    protected override void OnDeactivated()
    {
        Host.ShowPreview(ToolPreview.Empty);
        Last = null;
        Measurement = null;
    }

    public override void Hover(ToolInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        Last = Infer(input.Pick);
        Show();
    }

    /// <summary>The point inferred under the pointer.</summary>
    protected Inference Infer(ToolPick pick, Point3d? from = null, Vector3d? locked = null)
    {
        Inference.Guides = [.. Host.Context.Block.Entities.OfType<GuideEntity>()
            .Select(guide => new GuideLine(guide.Point, guide.Direction.Normalized()))];
        Inference.Snaps = Host.Snaps;
        Inference found = Inference.Infer(pick, Transform.Identity, from, locked, SnapVertices(pick),
            [.. Grips(), .. BoxPoints(pick)]);
        if (locked is null && found.Kind is not (InferenceKind.Endpoint or InferenceKind.Midpoint or
                InferenceKind.Intersection or InferenceKind.Origin or InferenceKind.Centre) &&
            _meshEdges.Snap(pick, Inference.SnapDistance) is { } onEdge && Inference.Allows(onEdge.Kind))
        {
            found = onEdge;
        }
        // On an edge, drawing from a point: where an axis from the point crosses it, square to the axes.
        if (locked is null && from is { } start && pick.Ray is { } ray && Inference.AcrossEdge(ray, start, found) is { } across)
        {
            return across;
        }
        return found;
    }

    // The corners, the middles of the edges and the centres of the faces of the box of the component under the pointer,
    // turned with it, to snap to as to the points of what is moved.
    private Inference[] BoxPoints(ToolPick pick)
    {
        if (!Host.Snaps.HasFlag(SnapKinds.ComponentBoxes) || pick.Path is not [BlockReference component, ..])
        {
            return [];
        }
        if (_box is not { } known || !ReferenceEquals(known.Component, component) || known.Revision != Host.Session.Revision)
        {
            Inference[] points = [.. new SelectionHandles(component, Transform.Identity).Grips
                .DistinctBy(point => (point.Kind, point.Point))];
            _box = (component, Host.Session.Revision, points);
        }
        return _box.Value.Points;
    }

    private (BlockReference Component, int Revision, Inference[] Points)? _box;

    private readonly MeshEdgeSnapping _meshEdges = new();

    /// <summary>Points to snap to besides the vertices of the geometry, as inferred, in the model space.</summary>
    protected virtual IEnumerable<Inference> Grips() => [];

    /// <summary>The plane to draw on from a point: that of the face it is on, otherwise the ground through it.</summary>
    protected static Plane PlaneAt(Inference point)
    {
        ArgumentNullException.ThrowIfNull(point);
        if (point.Plane is { } plane)
        {
            return plane;
        }
        return new Plane(Vector3d.UnitZ, Vector3d.UnitZ.Dot(point.Point - Point3d.Origin));
    }

    /// <summary>
    /// Two directions of unit length along a plane, at right angles: the X axis of the edit context laid on it (or
    /// its Y axis, for a plane across X), and the one after it, counterclockwise around the normal.
    /// </summary>
    protected static (Vector3d U, Vector3d V) AxesOf(Plane plane)
    {
        Vector3d u = default;
        foreach (Vector3d axis in new[] { Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ })
        {
            u = axis - plane.Normal * axis.Dot(plane.Normal);
            if (u.Length > 1e-6)
            {
                break;
            }
        }
        u = u.Normalized();
        return (u, plane.Normal.Cross(u).Normalized());
    }

    /// <summary>The point of a plane under the pointer: the one inferred, brought onto the plane, or where the ray meets it.</summary>
    protected static Point3d OnPlane(Plane plane, Inference inferred, ToolPick? pick = null)
    {
        ArgumentNullException.ThrowIfNull(inferred);
        if (!inferred.IsSnapped && pick?.Ray is { } ray && InferenceEngine.Intersect(ray, plane) is { } hit)
        {
            return hit;
        }
        Point3d point = inferred.Point;
        return point - plane.Normal * (plane.Normal.Dot(point - Point3d.Origin) - plane.Offset);
    }

    /// <summary>Segments along a circle, from an angle, turning counterclockwise around the normal by a sweep.</summary>
    protected static IEnumerable<PreviewLine> Around(
        Point3d centre, Vector3d start, Vector3d normal, double sweep, int segments = 48)
    {
        Vector3d side = normal.Normalized().Cross(start);
        Point3d previous = centre + start;
        for (int i = 1; i <= segments; i++)
        {
            double angle = sweep * i / segments;
            Point3d next = centre + start * Math.Cos(angle) + side * Math.Sin(angle);
            yield return new PreviewLine(previous, next);
            previous = next;
        }
    }

    // The vertices the pointer snaps to near them: those of the geometry being edited, and of the shape it is on.
    private List<Point3d> SnapVertices(ToolPick pick)
    {
        var points = new List<Point3d>();
        List<BrepEntity> edited = [.. Host.Context.Block.Entities.OfType<BrepEntity>()];
        foreach (BrepEntity entity in edited)
        {
            points.AddRange(VerticesOf(entity));
        }
        if (pick.Element is { } element && !edited.Contains(element.Entity))
        {
            Transform shown = EntityPaths.Placement(element.Path);
            points.AddRange(VerticesOf(element.Entity).Select(shown.Apply));
        }
        return points;
    }

    private Point3d[] VerticesOf(BrepEntity entity)
    {
        if (!_vertices.TryGetValue(entity.Shape, out Point3d[]? vertices))
        {
            if (_vertices.Count > 64)
            {
                _vertices.Clear(); // of shapes replaced since
            }
            int count = entity.Kernel.CountElements(entity.Shape).Vertices;
            vertices = [.. Enumerable.Range(0, count).Select(vertex => entity.Kernel.GetVertexPoint(entity.Shape, vertex))];
            _vertices[entity.Shape] = vertices;
        }
        return vertices;
    }
}
