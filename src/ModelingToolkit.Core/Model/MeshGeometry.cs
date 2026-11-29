using System.Numerics;
using ModelingToolkit.Core.Geometry;

namespace ModelingToolkit.Core.Model;

/// <summary>
/// The triangles of a mesh: its vertices, and their normals and texture coordinates when it has them. It is immutable
/// once made, as the shape of a B-rep entity is: an edit gives a mesh new geometry, so that the mesh stays the same
/// entity, and the geometry before and after can be kept to undo it.
/// </summary>
public sealed class MeshGeometry
{
    /// <summary>The geometry owns the arrays it is made with: they must not be changed afterwards.</summary>
    /// <exception cref="ArgumentException">
    /// There is not one normal or one texture coordinate per vertex, or a triangle refers to a vertex that does not exist.
    /// </exception>
    public MeshGeometry(
        Point3d[] vertices,
        Triangle[] triangles,
        Vector3[]? normals = null,
        Vector2[]? textureCoordinates = null)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        ArgumentNullException.ThrowIfNull(triangles);
        if (normals is not null && normals.Length != vertices.Length)
        {
            throw new ArgumentException("A mesh needs one normal per vertex.", nameof(normals));
        }
        if (textureCoordinates is not null && textureCoordinates.Length != vertices.Length)
        {
            throw new ArgumentException("A mesh needs one texture coordinate per vertex.", nameof(textureCoordinates));
        }
        foreach (Triangle triangle in triangles)
        {
            if ((uint)triangle.A >= (uint)vertices.Length ||
                (uint)triangle.B >= (uint)vertices.Length ||
                (uint)triangle.C >= (uint)vertices.Length)
            {
                throw new ArgumentException($"{triangle} refers to a vertex that does not exist.", nameof(triangles));
            }
        }

        Vertices = vertices;
        Triangles = triangles;
        Normals = normals;
        TextureCoordinates = textureCoordinates;
    }

    /// <summary>Vertex positions, in the coordinates of the containing block.</summary>
    public Point3d[] Vertices { get; }

    public Triangle[] Triangles { get; }

    /// <summary>Unit normals, one per vertex; null when the mesh has none.</summary>
    public Vector3[]? Normals { get; }

    /// <summary>
    /// Texture coordinates, one per vertex; (0, 0) is the bottom-left corner of the image and (1, 1) the top-right one.
    /// Null when the mesh has none.
    /// </summary>
    public Vector2[]? TextureCoordinates { get; }
}
