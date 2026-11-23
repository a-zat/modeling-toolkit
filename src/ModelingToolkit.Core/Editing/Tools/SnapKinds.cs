namespace ModelingToolkit.Core.Editing.Tools;

/// <summary>The kinds of points and directions the pointer snaps to; those left out are passed over.</summary>
[Flags]
public enum SnapKinds
{
    None = 0,

    /// <summary>The ends of edges, the vertices of shapes and meshes, the corners of boxes.</summary>
    Endpoints = 1,

    /// <summary>The middles of edges, those of the edges of boxes too.</summary>
    Midpoints = 2,

    /// <summary>Any point of an edge.</summary>
    Edges = 4,

    /// <summary>Any point of a face, on its plane.</summary>
    Faces = 8,

    /// <summary>The centres of circles and arcs, and of the faces of boxes.</summary>
    Centres = 16,

    /// <summary>Where guides cross.</summary>
    Intersections = 32,

    /// <summary>The origin of the block being edited.</summary>
    Origin = 64,

    /// <summary>The red, green and blue axes, from the point drawn from.</summary>
    Axes = 128,

    /// <summary>Parallel and perpendicular to the edge last pointed at.</summary>
    ParallelAndPerpendicular = 256,

    /// <summary>The guides of the tape measure.</summary>
    Guides = 512,

    /// <summary>The corners, the middles of the edges and the centres of the faces of the box of the component pointed at.</summary>
    ComponentBoxes = 1024,

    All = Endpoints | Midpoints | Edges | Faces | Centres | Intersections | Origin | Axes | ParallelAndPerpendicular |
        Guides | ComponentBoxes,
}
