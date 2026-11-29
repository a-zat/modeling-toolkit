using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Gui.ViewModels;

/// <summary>A point of view of a block, with the references from the block to the one holding it.</summary>
internal readonly record struct PointOfView(AnchorEntity Anchor, BlockReference[] Chain);

/// <summary>
/// The points of view of a block, once for every place they are in, found when first needed: those a walk can sit at,
/// as a click on a chair asks.
/// </summary>
internal sealed class PointsOfView(Block root)
{
    /// <summary>How far from the click a point of view of what was clicked may be, in millimetres.</summary>
    public const double Reach = 1500;

    private List<PointOfView>? _all;

    /// <summary>All of them, found again after <see cref="Forget"/>.</summary>
    public IReadOnlyList<PointOfView> All => _all ??= Find(root);

    /// <summary>Forgets them, as the document has changed.</summary>
    public void Forget() => _all = null;

    /// <summary>
    /// The point of view of what was clicked: among those inside the components of its path, the innermost, then the
    /// nearest across the floor to the point clicked, within <see cref="Reach"/>; null for none.
    /// </summary>
    /// <param name="placementOf">The placement in the model of the block a chain of references ends with, as shown.</param>
    /// <param name="owning">How deep in a chain the component lies that a click must be inside, to take a point of view in it.</param>
    public PointOfView? At(IReadOnlyList<Entity>? path, Point3d point, Func<IEnumerable<Entity>, Transform> placementOf,
        Func<BlockReference[], int> owning)
    {
        if (path is null || All.Count == 0)
        {
            return null;
        }
        BlockReference[] references = [.. path.OfType<BlockReference>()];
        PointOfView? best = null;
        int bestDepth = 0;
        double bestDistance = double.MaxValue;
        foreach (PointOfView view in All)
        {
            int depth = 0;
            while (depth < references.Length && depth < view.Chain.Length && references[depth] == view.Chain[depth])
            {
                depth++;
            }
            if (depth < owning(view.Chain) || depth < bestDepth)
            {
                continue;
            }
            Point3d eye = placementOf(view.Chain).Apply(view.Anchor.Point);
            // Across the floor: the eyes are above what is clicked.
            double distance = Math.Sqrt((eye.X - point.X) * (eye.X - point.X) + (eye.Y - point.Y) * (eye.Y - point.Y));
            if (distance <= Reach && (depth > bestDepth || distance < bestDistance))
            {
                best = view;
                bestDepth = depth;
                bestDistance = distance;
            }
        }
        return best;
    }

    private static List<PointOfView> Find(Block root)
    {
        var found = new List<PointOfView>();
        var chain = new List<BlockReference>();
        void Walk(Block block)
        {
            foreach (Entity entity in block.Entities)
            {
                if (entity is AnchorEntity { Kind: AnchorKind.PointOfView } anchor)
                {
                    found.Add(new PointOfView(anchor, [.. chain]));
                }
                else if (entity is BlockReference reference && chain.Count < 64)
                {
                    chain.Add(reference);
                    Walk(reference.Block);
                    chain.RemoveAt(chain.Count - 1);
                }
            }
        }
        Walk(root);
        return found;
    }
}
