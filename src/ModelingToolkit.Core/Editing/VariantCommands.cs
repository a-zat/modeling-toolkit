using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Editing;

/// <summary>
/// Gives a block other sets of variants: a set or an option added, renamed, taken away, or a material it replaces
/// changed, or a part it hides. The references that chose a set or an option by a name renamed follow it.
/// </summary>
public sealed class SetVariantSetsCommand : IEditCommand
{
    private readonly Block _block;
    private readonly IReadOnlyList<VariantSet> _sets;
    private readonly IReadOnlyList<VariantSet> _before;
    private readonly List<(BlockReference Reference, IReadOnlyDictionary<string, string> Before,
        IReadOnlyDictionary<string, string> After)> _choices = [];

    /// <param name="renamed">
    /// The sets renamed, from the old name to the new one, and the options renamed, from (set, old name) to the new
    /// name, the set by its new name.
    /// </param>
    /// <exception cref="EditRefusedException">Two sets, or two options of a set, have the same name, or one has none.</exception>
    public SetVariantSetsCommand(
        string name, Block block, IReadOnlyList<VariantSet> sets, Document? document = null,
        IReadOnlyDictionary<string, string>? renamed = null,
        IReadOnlyDictionary<(string Set, string Option), string>? renamedOptions = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(sets);
        if (sets.Any(set => string.IsNullOrWhiteSpace(set.Name) || set.Options.Any(o => string.IsNullOrWhiteSpace(o.Name))))
        {
            throw new EditRefusedException("A set of variants, and each of its options, needs a name.");
        }
        if (sets.Select(set => set.Name).Distinct().Count() != sets.Count)
        {
            throw new EditRefusedException("Two sets of variants of a block cannot have the same name.");
        }
        if (sets.Any(set => set.Options.Select(option => option.Name).Distinct().Count() != set.Options.Count))
        {
            throw new EditRefusedException("Two options of a set of variants cannot have the same name.");
        }
        Name = name;
        _block = block;
        _sets = sets;
        _before = block.VariantSets;
        if (document is null || renamed is null && renamedOptions is null)
        {
            return;
        }
        foreach (BlockReference reference in document.Blocks.Prepend(document.Root).SelectMany(b => b.Entities)
                     .OfType<BlockReference>().Where(reference => reference.Block == block && reference.Variants.Count > 0))
        {
            var after = new Dictionary<string, string>();
            foreach ((string set, string option) in reference.Variants)
            {
                string newSet = renamed?.GetValueOrDefault(set) ?? set;
                after[newSet] = renamedOptions?.GetValueOrDefault((newSet, option)) ?? option;
            }
            if (!after.OrderBy(pair => pair.Key).SequenceEqual(reference.Variants.OrderBy(pair => pair.Key)))
            {
                _choices.Add((reference, reference.Variants, after));
            }
        }
    }

    public string Name { get; }

    public void Apply()
    {
        _block.VariantSets = _sets;
        foreach ((BlockReference reference, _, IReadOnlyDictionary<string, string> after) in _choices)
        {
            reference.Variants = after;
        }
    }

    public void Revert()
    {
        _block.VariantSets = _before;
        foreach ((BlockReference reference, IReadOnlyDictionary<string, string> before, _) in _choices)
        {
            reference.Variants = before;
        }
    }
}

/// <summary>Makes references show an option of a set of variants of their block.</summary>
public sealed class ChooseVariantCommand : IEditCommand
{
    private readonly List<(BlockReference Reference, IReadOnlyDictionary<string, string> Before,
        IReadOnlyDictionary<string, string> After)> _choices = [];

    /// <exception cref="EditRefusedException">A block of the references has no such set, or the set no such option.</exception>
    public ChooseVariantCommand(IEnumerable<BlockReference> references, string set, string option)
    {
        ArgumentNullException.ThrowIfNull(references);
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(option);
        foreach (BlockReference reference in references)
        {
            if (reference.Block.VariantSets.FirstOrDefault(s => s.Name == set) is not { } variants ||
                variants.Options.All(o => o.Name != option))
            {
                throw new EditRefusedException($"{reference.Name ?? reference.Block.Name} has no variant {set}: {option}.");
            }
            var after = new Dictionary<string, string>(reference.Variants) { [set] = option };
            _choices.Add((reference, reference.Variants, after));
        }
        Name = $"Choose {option}";
    }

    public string Name { get; }

    public void Apply()
    {
        foreach ((BlockReference reference, _, IReadOnlyDictionary<string, string> after) in _choices)
        {
            reference.Variants = after;
        }
    }

    public void Revert()
    {
        foreach ((BlockReference reference, IReadOnlyDictionary<string, string> before, _) in _choices)
        {
            reference.Variants = before;
        }
    }
}
