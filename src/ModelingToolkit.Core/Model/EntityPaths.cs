using System.Runtime.CompilerServices;
using ModelingToolkit.Core.Geometry;

namespace ModelingToolkit.Core.Model;

/// <summary>
/// Paths of entities: the entities from a block, the model or another, down to one of them, each in the block of the
/// reference before it. The same entity reached by two paths is placed twice, so a path, not an entity, names what is
/// seen, selected or picked. Paths are compared by the entities they hold, not by their lists.
/// </summary>
public static class EntityPaths
{
    /// <summary>Compares paths by their entities, in order, each by reference.</summary>
    public static IEqualityComparer<IReadOnlyList<Entity>> Comparer { get; } = new PathComparer();

    /// <summary>
    /// The transformation that the references among some entities compose, the outermost first: for the references of a
    /// path, from the block the last of them places to the block the path starts from.
    /// </summary>
    /// <param name="transformOf">
    /// The transformation of each reference, as shown or posed by an animation; that of the document without it.
    /// </param>
    public static Transform Placement(IEnumerable<Entity> entities, Func<BlockReference, Transform>? transformOf = null)
    {
        ArgumentNullException.ThrowIfNull(entities);
        Transform placement = Transform.Identity;
        foreach (Entity entity in entities)
        {
            if (entity is BlockReference reference)
            {
                placement *= transformOf?.Invoke(reference) ?? reference.Transform;
            }
        }
        return placement;
    }

    /// <summary>
    /// From the coordinates of the block that holds the entity a path ends with to those of the block the path starts
    /// from: the references before that entity, composed.
    /// </summary>
    public static Transform PlacementOfLast(IReadOnlyList<Entity> path, Func<BlockReference, Transform>? transformOf = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Placement(path.Take(path.Count - 1), transformOf);
    }

    /// <summary>Whether a path begins with the entities of another, at an index of it.</summary>
    public static bool StartsWith(IReadOnlyList<Entity> path, IReadOnlyList<Entity> prefix, int at = 0)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(prefix);
        if (at < 0 || prefix.Count > path.Count - at)
        {
            return false;
        }
        for (int index = 0; index < prefix.Count; index++)
        {
            if (!ReferenceEquals(path[at + index], prefix[index]))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Whether two paths hold the same entities, in the same order.</summary>
    public static bool Same(IReadOnlyList<Entity>? a, IReadOnlyList<Entity>? b) => Comparer.Equals(a, b);

    /// <summary>
    /// Whether a path holds together in a block of a document: the first entity in the block, each of the others in the
    /// block of the reference before it, the block in the document.
    /// </summary>
    public static bool IsIn(IReadOnlyList<Entity> path, Block root, Document document)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(root);
        Block block = root;
        for (int index = 0; index < path.Count; index++)
        {
            if (!ReferenceEquals(path[index].Owner, block) || block.Document != document)
            {
                return false;
            }
            if (index < path.Count - 1)
            {
                if (path[index] is not BlockReference reference)
                {
                    return false;
                }
                block = reference.Block;
            }
        }
        return true;
    }

    private sealed class PathComparer : IEqualityComparer<IReadOnlyList<Entity>>
    {
        public bool Equals(IReadOnlyList<Entity>? x, IReadOnlyList<Entity>? y) =>
            ReferenceEquals(x, y) || (x is not null && y is not null && x.Count == y.Count && StartsWith(x, y));

        public int GetHashCode(IReadOnlyList<Entity> path)
        {
            var hash = new HashCode();
            foreach (Entity entity in path)
            {
                hash.Add(RuntimeHelpers.GetHashCode(entity));
            }
            return hash.ToHashCode();
        }
    }
}
