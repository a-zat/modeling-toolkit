using System.Numerics;
using ModelingToolkit.Core.Geometry;

namespace ModelingToolkit.Core.Model;

/// <summary>Triangle mesh: an entity whose geometry (<see cref="MeshGeometry"/>) can be replaced, as an edit does.</summary>
public sealed class MeshEntity : Entity
{
    /// <summary>
    /// The material of all the triangles of the mesh, which is one surface: a mesh has no faces of its own. Null for
    /// the default material.
    /// </summary>
    public Material? Material
    {
        get;
        set
        {
            if (!ReferenceEquals(field, value))
            {
                field = value;
                Raise(new PropertyChanged(this, nameof(Material)));
            }
        }
    }

    /// <summary>A mesh of new geometry, which owns the arrays it is made with.</summary>
    /// <exception cref="ArgumentException">The arrays do not make a mesh: see <see cref="MeshGeometry"/>.</exception>
    public MeshEntity(
        Point3d[] vertices,
        Triangle[] triangles,
        Vector3[]? normals = null,
        Vector2[]? textureCoordinates = null)
        : this(new MeshGeometry(vertices, triangles, normals, textureCoordinates))
    {
    }

    public MeshEntity(MeshGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        Geometry = geometry;
    }

    /// <summary>The triangles of the mesh; <see cref="Replace"/> gives it others.</summary>
    public MeshGeometry Geometry { get; private set; }

    /// <summary>Gives the mesh other geometry: it stays the same entity, with its name, material and layer.</summary>
    public void Replace(MeshGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        if (ReferenceEquals(geometry, Geometry))
        {
            return;
        }
        MeshGeometry old = Geometry;
        Geometry = geometry;
        Raise(new MeshReplaced(this, old, geometry));
    }

    /// <summary>Vertex positions, in the coordinates of the containing block.</summary>
    public Point3d[] Vertices => Geometry.Vertices;

    public Triangle[] Triangles => Geometry.Triangles;

    /// <summary>Unit normals, one per vertex; null when the mesh has none.</summary>
    public Vector3[]? Normals => Geometry.Normals;

    /// <summary>
    /// Texture coordinates, one per vertex; (0, 0) is the bottom-left corner of the image and (1, 1) the top-right one.
    /// Null when the mesh has none.
    /// </summary>
    public Vector2[]? TextureCoordinates => Geometry.TextureCoordinates;

    internal override BoundingBox ComputeBoundingBox(Dictionary<Block, BoundingBox> blockBoxes)
    {
        BoundingBox box = BoundingBox.Empty;
        foreach (Point3d vertex in Vertices)
        {
            box = box.Include(vertex);
        }
        return box;
    }
}
