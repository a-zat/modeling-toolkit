using ModelingToolkit.Core.Geometry;

namespace ModelingToolkit.Core.Model;

/// <summary>An occurrence of a <see cref="Model.Block"/> placed with a transformation, like an instance of a component.</summary>
public sealed class BlockReference : Entity
{
    public BlockReference(Block block, Transform transform)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(transform);

        Block = block;
        _transform = transform;
    }

    private Transform _transform;

    /// <summary>The referenced block; it cannot change, so that a reference never turns a block into a cycle.</summary>
    public Block Block { get; }

    /// <summary>From the coordinates of <see cref="Block"/> to those of the block containing this reference.</summary>
    public Transform Transform
    {
        get => _transform;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!ReferenceEquals(_transform, value))
            {
                _transform = value;
                Raise(new PropertyChanged(this, nameof(Transform)));
            }
        }
    }

    /// <summary>
    /// The option chosen for each set of variants of <see cref="Block"/>, by their names; a set not chosen, or chosen by
    /// a name it no longer has, shows its first option.
    /// </summary>
    public IReadOnlyDictionary<string, string> Variants
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!ReferenceEquals(field, value))
            {
                field = value;
                Raise(new PropertyChanged(this, nameof(Variants)));
            }
        }
    } = new Dictionary<string, string>();

    /// <summary>The option shown of each set of variants of the block.</summary>
    public IEnumerable<(VariantSet Set, VariantOption Option)> ChosenOptions() =>
        Block.VariantSets.Select(set => (set, set.Option(Variants.GetValueOrDefault(set.Name))))
            .Where(pair => pair.Item2 is not null)
            .Select(pair => (pair.set, pair.Item2!));

    /// <summary>The material shown in place of one of the block, or of the blocks it places, by the options chosen.</summary>
    public Material? Replace(Material? material)
    {
        foreach ((VariantSet _, VariantOption option) in ChosenOptions())
        {
            material = option.Replace(material);
        }
        return material;
    }

    /// <summary>
    /// The material shown in place of one of the entity a path ends with: replaced by the options chosen by the
    /// references of the path, those inside first.
    /// </summary>
    public static Material? Shown(Material? material, IReadOnlyList<Entity> path)
    {
        ArgumentNullException.ThrowIfNull(path);
        for (int i = path.Count - 1; i >= 0; i--)
        {
            if (path[i] is BlockReference reference && reference.Block.VariantSets.Count > 0)
            {
                material = reference.Replace(material);
            }
        }
        return material;
    }

    /// <summary>
    /// Whether the options chosen by the references of a path hide the part it ends with, that of a reference hiding
    /// what it places by its path from its block.
    /// </summary>
    public static bool IsHiddenByVariants(IReadOnlyList<Entity> path)
    {
        ArgumentNullException.ThrowIfNull(path);
        for (int i = path.Count - 2; i >= 0; i--)
        {
            if (path[i] is BlockReference reference && reference.Hides(path, i + 1))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Whether the options chosen hide the part a path from the block ends with, the path starting at an index of it.</summary>
    public bool Hides(IReadOnlyList<Entity> path, int start)
    {
        if (Block.VariantSets.Count == 0)
        {
            return false;
        }
        foreach ((VariantSet _, VariantOption option) in ChosenOptions())
        {
            if (option.Hidden.Count > 0 && option.Hides(path, start))
            {
                return true;
            }
        }
        return false;
    }

    // The box of what the reference shows: without the parts that the options chosen hide, with which it is not the box
    // of its block, kept for all the references to it.
    internal override BoundingBox ComputeBoundingBox(Dictionary<Block, BoundingBox> blockBoxes) =>
        (HidesParts ? ShownBox(Block, [this], blockBoxes) : Block.ComputeBoundingBox(blockBoxes)).Transform(Transform);

    private bool HidesParts => Block.VariantSets.Count > 0 && ChosenOptions().Any(pair => pair.Option.Hidden.Count > 0);

    // The box of the parts of a block that the references of the path placing it show, in the block.
    private static BoundingBox ShownBox(Block block, List<Entity> path, Dictionary<Block, BoundingBox> blockBoxes)
    {
        BoundingBox box = BoundingBox.Empty;
        foreach (Entity entity in block.Entities)
        {
            path.Add(entity);
            if (!IsHiddenByVariants(path))
            {
                box = box.Union(entity is BlockReference placed && HidesBelow(path)
                    ? ShownBox(placed.Block, path, blockBoxes).Transform(placed.Transform)
                    : entity.ComputeBoundingBox(blockBoxes));
            }
            path.RemoveAt(path.Count - 1);
        }
        return box;
    }

    // Whether a reference of a path hides a part inside the entity the path ends with.
    private static bool HidesBelow(List<Entity> path)
    {
        for (int i = 0; i < path.Count - 1; i++)
        {
            if (path[i] is not BlockReference { Block.VariantSets.Count: > 0 } reference)
            {
                continue;
            }
            int length = path.Count - 1 - i; // of the path from its block to the entity
            foreach ((VariantSet _, VariantOption option) in reference.ChosenOptions())
            {
                if (option.Hidden.Any(part => part.Count > length &&
                        Enumerable.Range(0, length).All(k => ReferenceEquals(part[k], path[i + 1 + k]))))
                {
                    return true;
                }
            }
        }
        return false;
    }
}
