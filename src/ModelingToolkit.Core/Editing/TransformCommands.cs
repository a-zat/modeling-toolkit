using System.Numerics;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Kernel;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Editing;

/// <summary>The commands that move, rotate and copy entities.</summary>
public static class TransformCommands
{
    /// <summary>
    /// Transforms an entity in the coordinates of its block, or adds a copy of it so transformed: a reference takes the
    /// transform before its own; a B-rep shape is placed again, its faces keeping their materials; a mesh has its
    /// vertices and normals transformed. Moved rather than copied, an entity stays the same entity, but for a guide. A reference and a mesh can be stretched, scaled more along some directions
    /// than others; a shape is only turned, moved and scaled the same in every direction.
    /// </summary>
    /// <exception cref="ArgumentException">The entity is in no block, or is a shape the transform stretches.</exception>
    public static IEditCommand Of(string name, Entity entity, Transform transform, bool copy = false)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(transform);
        Block block = entity.Owner ?? throw new ArgumentException("The entity is in no block.", nameof(entity));
        if (entity is BrepEntity && !IsSimilarity(transform))
        {
            throw new ArgumentException("A shape can only be scaled the same in every direction.", nameof(transform));
        }
        if (!copy && entity is BlockReference moved)
        {
            return new SetTransformCommand(name, moved, transform * moved.Transform);
        }
        if (!copy && entity is AnchorEntity anchor)
        {
            // The same anchor, moved, so that what follows it still does.
            return new SetAnchorCommand(name, anchor, transform * anchor.Placement);
        }
        if (!copy && entity is BrepEntity brep)
        {
            return new ReplaceShapeCommand(
                name, brep, Placed(brep, transform), new Dictionary<int, Material>(brep.FaceMaterials));
        }
        if (!copy && entity is MeshEntity mesh)
        {
            return new ReplaceMeshCommand(name, mesh, Transformed(mesh.Geometry, transform));
        }
        Entity made = Duplicate(entity, transform);
        return copy ? new AddEntityCommand(name, block, made) : new ReplaceEntityCommand(name, entity, made);
    }

    /// <summary>
    /// A new entity, in no block, like another but transformed, with its name, visibility, layer, materials and geometry.
    /// </summary>
    public static Entity Duplicate(Entity entity, Transform transform)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(transform);
        Entity made = Transformed(entity, transform);
        made.Name = entity.Name;
        made.IsHidden = entity.IsHidden;
        made.Layer = entity.Layer;
        return made;
    }

    private static Entity Transformed(Entity entity, Transform transform) => entity switch
    {
        BlockReference reference => new BlockReference(reference.Block, transform * reference.Transform)
        {
            Variants = reference.Variants,
        },
        BrepEntity brep => new BrepEntity(brep.Kernel, Placed(brep, transform), brep.FaceMaterials),
        MeshEntity mesh => new MeshEntity(Transformed(mesh.Geometry, transform)) { Material = mesh.Material },
        GuideEntity guide => new GuideEntity(transform.Apply(guide.Point), transform.ApplyVector(guide.Direction)),
        AnchorEntity anchor => new AnchorEntity(transform * anchor.Placement, anchor.Kind),
        _ => throw new ArgumentException($"An entity of type {entity.GetType().Name} cannot be transformed.", nameof(entity)),
    };

    // The vertices and the normals of a mesh transformed; the triangles and the texture coordinates are shared.
    private static MeshGeometry Transformed(MeshGeometry geometry, Transform transform) => new(
        [.. geometry.Vertices.Select(transform.Apply)],
        geometry.Triangles,
        geometry.Normals?.Select(normal => Turned(normal, transform)).ToArray(),
        geometry.TextureCoordinates);

    // The shape scaled from the origin, when the transform scales, then placed by the rest of the transform.
    private static IKernelShape Placed(BrepEntity brep, Transform transform)
    {
        double factor = transform.ApplyVector(Vector3d.UnitX).Length;
        if (Math.Abs(factor - 1) < 1e-12)
        {
            return brep.Kernel.Place(brep.Shape, transform);
        }
        using IKernelShape scaled = brep.Kernel.Scale(brep.Shape, Point3d.Origin, factor);
        return brep.Kernel.Place(scaled, transform * Transform.Scaling(Point3d.Origin, 1 / factor));
    }

    // A normal stays square to its surface: turned by the inverse of the transform, transposed, which for a turn and
    // a scaling the same in every direction is the transform itself.
    private static Vector3 Turned(Vector3 normal, Transform transform)
    {
        Transform inverse = transform.Inverse();
        var turned = new Vector3d(
            inverse.M00 * normal.X + inverse.M10 * normal.Y + inverse.M20 * normal.Z,
            inverse.M01 * normal.X + inverse.M11 * normal.Y + inverse.M21 * normal.Z,
            inverse.M02 * normal.X + inverse.M12 * normal.Y + inverse.M22 * normal.Z);
        return Vector3.Normalize(new Vector3((float)turned.X, (float)turned.Y, (float)turned.Z));
    }

    // Whether a transform turns, moves and scales the same in every direction: its axes square and of one length.
    private static bool IsSimilarity(Transform transform)
    {
        Vector3d x = transform.ApplyVector(Vector3d.UnitX), y = transform.ApplyVector(Vector3d.UnitY);
        Vector3d z = transform.ApplyVector(Vector3d.UnitZ);
        double scale = x.Length, tolerance = 1e-9 * Math.Max(1, scale * scale);
        return Math.Abs(y.Length - scale) < 1e-9 * Math.Max(1, scale) && Math.Abs(z.Length - scale) < 1e-9 * Math.Max(1, scale) &&
            Math.Abs(x.Dot(y)) < tolerance && Math.Abs(y.Dot(z)) < tolerance && Math.Abs(z.Dot(x)) < tolerance;
    }
}

/// <summary>Sets the transform of a reference; undoing puts the old one back.</summary>
public sealed class SetTransformCommand(string name, BlockReference reference, Transform transform) : IEditCommand
{
    private readonly BlockReference _reference = reference ?? throw new ArgumentNullException(nameof(reference));
    private readonly Transform _before = reference.Transform;
    private readonly Transform _after = transform ?? throw new ArgumentNullException(nameof(transform));

    public string Name { get; } = name ?? throw new ArgumentNullException(nameof(name));

    public void Apply() => _reference.Transform = _after;

    public void Revert() => _reference.Transform = _before;
}

/// <summary>Places an anchor again; what follows it goes with it, and undoing puts both back.</summary>
public sealed class SetAnchorCommand(string name, AnchorEntity anchor, Transform placement) : IEditCommand
{
    private readonly AnchorEntity _anchor = anchor ?? throw new ArgumentNullException(nameof(anchor));
    private readonly Transform _before = anchor.Placement;
    private readonly Transform _after = placement ?? throw new ArgumentNullException(nameof(placement));

    public string Name { get; } = name ?? throw new ArgumentNullException(nameof(name));

    public void Apply() => _anchor.Placement = _after;

    public void Revert() => _anchor.Placement = _before;
}

/// <summary>Puts an entity in the place of another in its block; undoing puts the old one back.</summary>
public sealed class ReplaceEntityCommand : IEditCommand
{
    private readonly Entity _old;
    private readonly Entity _new;
    private readonly Block _block;

    /// <exception cref="ArgumentException">The old entity is in no block.</exception>
    public ReplaceEntityCommand(string name, Entity old, Entity replacement)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(old);
        ArgumentNullException.ThrowIfNull(replacement);
        Name = name;
        _old = old;
        _new = replacement;
        _block = old.Owner ?? throw new ArgumentException("The entity is in no block.", nameof(old));
    }

    public string Name { get; }

    public void Apply() => _block.Entities[_block.Entities.IndexOf(_old)] = _new;

    public void Revert() => _block.Entities[_block.Entities.IndexOf(_new)] = _old;
}
