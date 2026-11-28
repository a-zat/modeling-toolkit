namespace ModelingToolkit.Core.Model;

/// <summary>
/// A choice that a block offers to the references that place it, such as the covering of an armchair: options, of which
/// each reference shows one (<see cref="BlockReference.Variants"/>), the first when it chose none.
/// </summary>
/// <param name="Name">Unique among the sets of the block: the references choose by it.</param>
public sealed record VariantSet(string Name, IReadOnlyList<VariantOption> Options)
{
    /// <summary>The option of the name; the first one for a name that none has, or none; null for a set without options.</summary>
    public VariantOption? Option(string? name) =>
        Options.FirstOrDefault(option => option.Name == name) ?? (Options.Count > 0 ? Options[0] : null);
}

/// <summary>
/// An option of a <see cref="VariantSet"/>: the materials of the block, and of the blocks it places, that it shows
/// replaced by others, and the parts of the block that it does not show, such as the doors of a wardrobe that another
/// option replaces with sliding ones.
/// </summary>
/// <param name="Name">Unique among the options of the set: the references choose by it.</param>
/// <param name="Materials">Each material replaced, with the one shown in its place.</param>
public sealed record VariantOption(string Name, IReadOnlyDictionary<Material, Material> Materials)
{
    /// <summary>
    /// The parts of the block that the option does not show, each by its path from the block: an entity of the block,
    /// then one of the block it places, and so on.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<Entity>> Hidden { get; init; } = [];

    /// <summary>
    /// Whether the option hides the part a path ends with, the path starting at an index of it: a part hidden, or one of
    /// what a part hidden holds.
    /// </summary>
    public bool Hides(IReadOnlyList<Entity> path, int start)
    {
        ArgumentNullException.ThrowIfNull(path);
        foreach (IReadOnlyList<Entity> part in Hidden)
        {
            if (part.Count > 0 && part.Count <= path.Count - start &&
                Enumerable.Range(0, part.Count).All(k => ReferenceEquals(part[k], path[start + k])))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>An option that replaces nothing, which shows the block as it is.</summary>
    public static VariantOption AsItIs(string name) => new(name, new Dictionary<Material, Material>());

    /// <summary>The material shown in place of one: its replacement, or itself.</summary>
    public Material? Replace(Material? material) =>
        material is not null && Materials.TryGetValue(material, out Material? replacement) ? replacement : material;
}
