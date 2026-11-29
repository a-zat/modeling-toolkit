using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Kernel;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Editing.Tools;

/// <summary>
/// A tool that draws curves into the geometry of the block being edited, or changes its faces: the points it takes are
/// inferred under the pointer, and what it draws is added with <see cref="IGeometryKernel.AddEdges"/>, as one command.
/// </summary>
public abstract class DrawingTool(IGeometryKernel kernel) : PointingTool(kernel)
{
    /// <summary>
    /// Adds curves to the geometry of the block being edited, as one command; reports why when it cannot. Whether they
    /// were added, and whether they made a face.
    /// </summary>
    protected (bool Drawn, bool MadeFace) Draw(string name, IReadOnlyList<Curve> curves)
    {
        ArgumentNullException.ThrowIfNull(curves);
        Block block = Host.Context.Block;
        BrepEntity? geometry = block.Entities.OfType<BrepEntity>().FirstOrDefault();
        try
        {
            ShapeEdit edit = Kernel.AddEdges(geometry?.Shape, curves);
            IEditCommand command = geometry is null
                ? new AddEntityCommand(name, block, new BrepEntity(Kernel, edit.Shape))
                : new ReplaceShapeCommand(name, geometry, edit);
            Host.Session.Execute(command);
            return (true, edit.FaceOrigins.Contains(-1));
        }
        catch (Exception exception) when (exception is GeometryKernelException or ArgumentException or EditRefusedException)
        {
            Host.Report($"The {name.ToLowerInvariant()} could not be drawn: {exception.Message}");
            return (false, false);
        }
    }

    /// <summary>
    /// A flat face of the geometry being edited, in the model space: its plane, with the normal the kernel gives it, its
    /// outline, the circles and arcs as segments, and its corners, the ends of its edges.
    /// </summary>
    protected sealed record FlatFace(
        BrepEntity Entity, int Index, Plane Plane, IReadOnlyList<PreviewLine> Outline, IReadOnlyList<Point3d> Corners);

    /// <summary>The flat face of the geometry being edited under the pointer; null for none.</summary>
    protected FlatFace? FlatFaceUnder(ToolPick pick)
    {
        ArgumentNullException.ThrowIfNull(pick);
        if (pick.Element is not { Kind: ElementKind.Face } element ||
            !Host.Context.Block.Entities.Contains(element.Entity) ||
            Kernel.GetFaceInfo(element.Entity.Shape, element.Index).Plane is not { } plane)
        {
            return null;
        }
        Transform placement = EntityPaths.Placement(element.Path);
        Vector3d normal = placement.ApplyVector(plane.Normal).Normalized();
        Point3d onPlane = placement.Apply(Point3d.Origin + plane.Normal * plane.Offset);
        EdgeInfo[] edges = [.. Kernel.GetFaceEdges(element.Entity.Shape, element.Index)
            .Select(edge => Kernel.GetEdgeInfo(element.Entity.Shape, edge))];
        return new FlatFace(element.Entity, element.Index, new Plane(normal, normal.Dot(onPlane - Point3d.Origin)),
            [.. edges.SelectMany(edge => LinesOf(edge, placement))],
            [.. edges.Where(edge => !edge.IsClosed).Select(edge => placement.Apply(edge.Start)).Distinct()]);
    }

    private static IEnumerable<PreviewLine> LinesOf(EdgeInfo info, Transform placement)
    {
        if (info.Circle is not { } circle)
        {
            return [new PreviewLine(placement.Apply(info.Start), placement.Apply(info.End))];
        }
        Vector3d start = info.Start - circle.Centre;
        Vector3d end = info.End - circle.Centre;
        double sweep = 2 * Math.PI;
        if (!info.IsClosed)
        {
            sweep = Math.Atan2(start.Cross(end).Dot(circle.Normal.Normalized()), start.Dot(end));
            sweep = sweep <= 0 ? sweep + 2 * Math.PI : sweep;
        }
        return Around(circle.Centre, start, circle.Normal, sweep)
            .Select(line => new PreviewLine(placement.Apply(line.Start), placement.Apply(line.End)));
    }

    /// <summary>A direction of unit length at right angles to another.</summary>
    protected static Vector3d Perpendicular(Vector3d direction)
    {
        Vector3d other = Math.Abs(direction.Normalized().X) < 0.9 ? Vector3d.UnitX : Vector3d.UnitY;
        return direction.Cross(other).Normalized();
    }
}
