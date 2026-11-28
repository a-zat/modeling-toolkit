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
/// replaced by others.
/// </summary>
/// <param name="Name">Unique among the options of the set: the references choose by it.</param>
/// <param name="Materials">Each material replaced, with the one shown in its place.</param>
public sealed record VariantOption(string Name, IReadOnlyDictionary<Material, Material> Materials)
{
    /// <summary>An option that replaces nothing, which shows the block as it is.</summary>
    public static VariantOption AsItIs(string name) => new(name, new Dictionary<Material, Material>());

    /// <summary>The material shown in place of one: its replacement, or itself.</summary>
    public Material? Replace(Material? material) =>
        material is not null && Materials.TryGetValue(material, out Material? replacement) ? replacement : material;
}
