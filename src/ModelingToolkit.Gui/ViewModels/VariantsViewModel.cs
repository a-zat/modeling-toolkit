using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModelingToolkit.Core.Editing;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Gui.ViewModels;

/// <summary>An item of a menu of choices: its label, what choosing it does, and whether it is the one chosen.</summary>
public sealed record MenuChoice(string Label, object? Value)
{
    public ICommand? Choose { get; init; }

    public bool IsChosen { get; init; }

    /// <summary>The swatch of a material to choose; null for a choice that is not one.</summary>
    public Avalonia.Media.IBrush? Brush { get; init; }

    public bool HasBrush => Brush is not null;

    public override string ToString() => Label;
}

/// <summary>
/// The variants in the properties: for a component, the option it shows of each set of its block; for the block of a
/// tab, its sets of variants to edit, with the option of each that the view of the tab shows.
/// </summary>
public sealed partial class VariantsViewModel : ObservableObject
{
    private Func<IEditCommand, bool>? _edit;
    private Document? _document;
    private Block? _block;

    /// <summary>The option chosen of each set of a component, as a menu.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<VariantChoiceRow> Choices { get; private set; } = [];

    /// <summary>Whether a component shows its choices.</summary>
    [ObservableProperty]
    public partial bool HasChoices { get; private set; }

    /// <summary>The sets of variants of the block of the tab, to edit; none elsewhere.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<VariantSetRow> Sets { get; private set; } = [];

    /// <summary>Whether the block of a tab shows its sets of variants to edit.</summary>
    [ObservableProperty]
    public partial bool IsEditing { get; private set; }

    /// <summary>The option of each set of the block of the tab that its view shows, by their names.</summary>
    [ObservableProperty]
    public partial IReadOnlyDictionary<string, string> Preview { get; private set; } = new Dictionary<string, string>();

    /// <summary>
    /// The options that show the parts selected in the tab of a block, for each set of the block: unticked, an option
    /// hides them.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<VariantPartsRow> Parts { get; private set; } = [];

    /// <summary>Whether the parts selected in the tab of a block show the options that show them.</summary>
    [ObservableProperty]
    public partial bool HasParts { get; private set; }

    /// <summary>
    /// The options of the sets of variants of the block of a tab that show parts of it, selected there, each by its
    /// path from the block.
    /// </summary>
    public void ShowParts(Document document, Block block, IReadOnlyList<IReadOnlyList<Entity>> paths,
        Func<IEditCommand, bool> edit)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(paths);
        _document = document;
        _block = block;
        _edit = edit;
        Parts = [.. block.VariantSets.Select((set, s) => new VariantPartsRow(set.Name, [.. set.Options.Select((option, o) =>
        {
            int hiding = paths.Count(path => option.Hides(path, 0));
            return new PartShownChoice(option.Name, hiding == 0 ? true : hiding == paths.Count ? false : null,
                new RelayCommand(() => SetShown(s, o, paths, shown: hiding > 0)));
        })]))];
        HasParts = Parts.Count > 0 && paths.Count > 0;
    }

    /// <summary>Shows no parts.</summary>
    public void ClearParts()
    {
        Parts = [];
        HasParts = false;
    }

    // Shows parts in an option, or hides them there.
    internal void SetShown(int set, int option, IReadOnlyList<IReadOnlyList<Entity>> paths, bool shown)
    {
        VariantSet old = _block!.VariantSets[set];
        VariantOption before = old.Options[option];
        IReadOnlyList<IReadOnlyList<Entity>> hidden = shown
            ? [.. before.Hidden.Where(part => !paths.Any(path => part.Count <= path.Count && part.SequenceEqual(path.Take(part.Count))))]
            : [.. before.Hidden, .. paths.Where(path => !before.Hides(path, 0))];
        if (Change(shown ? "Show in variant" : "Hide in variant", Replaced(set, old with
            {
                Options = [.. old.Options.Select((each, index) => index == option ? each with { Hidden = hidden } : each)],
            })))
        {
            PreviewOption(set, before.Name);
        }
    }

    /// <summary>Shows nothing.</summary>
    public void Clear()
    {
        Choices = [];
        HasChoices = false;
        Sets = [];
        IsEditing = false;
    }

    /// <summary>The choices of components, the one shown and the others selected with it that place the same block.</summary>
    public void ShowChoices(BlockReference shown, IReadOnlyList<BlockReference> references, Func<IEditCommand, bool> edit)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(references);
        _edit = edit;
        Sets = [];
        IsEditing = false;
        List<BlockReference> targets = [.. references.Where(reference => reference.Block == shown.Block)];
        if (!targets.Contains(shown))
        {
            targets = [shown];
        }
        Choices =
        [
            .. shown.Block.VariantSets.Where(set => set.Options.Count > 0).Select(set =>
            {
                string[] chosen = [.. targets.Select(target => set.Option(target.Variants.GetValueOrDefault(set.Name))!.Name)
                    .Distinct()];
                return new VariantChoiceRow(set.Name, chosen is [var one] ? one : "Mixed",
                [
                    .. set.Options.Select(option => new MenuChoice(option.Name, option.Name)
                    {
                        Choose = new RelayCommand(() => Edit(() => new ChooseVariantCommand(targets, set.Name, option.Name))),
                        IsChosen = chosen is [var only] && only == option.Name,
                    }),
                ]);
            }),
        ];
        HasChoices = Choices.Count > 0;
    }

    /// <summary>The sets of variants of a block to edit, as the block of a tab.</summary>
    public void ShowSets(Document document, Block block, Func<IEditCommand, bool> edit)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(block);
        _document = document;
        _block = block;
        _edit = edit;
        Choices = [];
        HasChoices = false;
        IsEditing = true;
        // The preview keeps the options still there.
        Preview = Preview.Where(pair => block.VariantSets.Any(set => set.Name == pair.Key &&
            set.Options.Any(option => option.Name == pair.Value))).ToDictionary();
        Material[] used = [.. MaterialsOf(block)];
        Sets = [.. block.VariantSets.Select((set, index) => new VariantSetRow(this, index, set, used, document.Materials))];
    }

    [RelayCommand]
    private void AddSet()
    {
        if (_block is not { } block)
        {
            return;
        }
        string name = Unique("Variants", block.VariantSets.Select(set => set.Name));
        Change("Add variants", [.. block.VariantSets, new VariantSet(name, [VariantOption.AsItIs("As it is")])]);
    }

    internal void RemoveSet(int set) =>
        Change("Remove variants", [.. _block!.VariantSets.Where((_, index) => index != set)]);

    internal void RenameSet(int set, string name)
    {
        VariantSet old = _block!.VariantSets[set];
        name = name.Trim();
        if (name == old.Name)
        {
            return;
        }
        // The preview follows the name first: the rows made again by the change keep only what the block has.
        if (Preview.TryGetValue(old.Name, out string? shown))
        {
            Preview = new Dictionary<string, string>(Preview.Where(pair => pair.Key != old.Name)) { [name] = shown };
        }
        Change("Rename variants", Replaced(set, old with { Name = name }), new Dictionary<string, string> { [old.Name] = name });
    }

    internal void AddOption(int set)
    {
        VariantSet old = _block!.VariantSets[set];
        string name = Unique("Option", old.Options.Select(option => option.Name));
        if (Change("Add option", Replaced(set, old with { Options = [.. old.Options, VariantOption.AsItIs(name)] })))
        {
            PreviewOption(set, name);
        }
    }

    internal void RemoveOption(int set, int option)
    {
        VariantSet old = _block!.VariantSets[set];
        if (old.Options.Count == 1)
        {
            RemoveSet(set); // a set without options offers nothing
            return;
        }
        Change("Remove option", Replaced(set, old with { Options = [.. old.Options.Where((_, index) => index != option)] }));
    }

    internal void RenameOption(int set, int option, string name)
    {
        VariantSet old = _block!.VariantSets[set];
        VariantOption before = old.Options[option];
        name = name.Trim();
        if (name == before.Name)
        {
            return;
        }
        if (Preview.GetValueOrDefault(old.Name) == before.Name)
        {
            Preview = new Dictionary<string, string>(Preview) { [old.Name] = name };
        }
        Change("Rename option", Replaced(set, old with
        {
            Options = [.. old.Options.Select((each, index) => index == option ? each with { Name = name } : each)],
        }), renamedOptions: new Dictionary<(string, string), string> { [(old.Name, before.Name)] = name });
    }

    // Replaces a material of the block by another in an option; the same material takes it back out.
    internal void Replace(int set, int option, Material replaced, Material? replacement)
    {
        VariantSet old = _block!.VariantSets[set];
        VariantOption before = old.Options[option];
        var materials = new Dictionary<Material, Material>(before.Materials);
        if (replacement is null || ReferenceEquals(replacement, replaced))
        {
            materials.Remove(replaced);
        }
        else
        {
            materials[replaced] = replacement;
        }
        Change(replacement is null ? "Keep material" : "Replace material", Replaced(set, old with
        {
            Options = [.. old.Options.Select((each, index) => index == option ? each with { Materials = materials } : each)],
        }));
        PreviewOption(set, before.Name);
    }

    /// <summary>Shows an option in the view of the tab.</summary>
    internal void PreviewOption(int set, string option)
    {
        if (_block?.VariantSets is not { } sets || set >= sets.Count)
        {
            return;
        }
        Preview = new Dictionary<string, string>(Preview) { [sets[set].Name] = option };
        foreach (VariantSetRow row in Sets)
        {
            row.ShowPreview(Preview);
        }
    }

    private List<VariantSet> Replaced(int set, VariantSet with) =>
        [.. _block!.VariantSets.Select((each, index) => index == set ? with : each)];

    private bool Change(string name, IReadOnlyList<VariantSet> sets, IReadOnlyDictionary<string, string>? renamed = null,
        IReadOnlyDictionary<(string Set, string Option), string>? renamedOptions = null) =>
        Edit(() => new SetVariantSetsCommand(name, _block!, sets, _document, renamed, renamedOptions));

    private bool Edit(Func<IEditCommand> command)
    {
        try
        {
            return _edit?.Invoke(command()) == true;
        }
        catch (EditRefusedException exception)
        {
            Refused?.Invoke(exception.Message);
            return false;
        }
    }

    /// <summary>Tells why a change was refused.</summary>
    public Action<string>? Refused { get; set; }

    private static string Unique(string name, IEnumerable<string> taken)
    {
        HashSet<string> names = [.. taken];
        string unique = name;
        for (int n = 2; names.Contains(unique); n++)
        {
            unique = $"{name} {n}";
        }
        return unique;
    }

    // The materials the meshes and the faces of a block show, itself or through the blocks it places, once each.
    private static IEnumerable<Material> MaterialsOf(Block block)
    {
        var seen = new HashSet<Block>();
        var found = new HashSet<Material>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<Block>([block]);
        while (pending.TryPop(out Block? each))
        {
            if (!seen.Add(each))
            {
                continue;
            }
            foreach (Entity entity in each.Entities)
            {
                if (entity is BlockReference placed)
                {
                    pending.Push(placed.Block);
                }
                IEnumerable<Material> materials = entity switch
                {
                    MeshEntity { Material: { } material } => [material],
                    BrepEntity shape => shape.FaceMaterials.Values,
                    _ => [],
                };
                foreach (Material material in materials)
                {
                    if (found.Add(material))
                    {
                        yield return material;
                    }
                }
            }
        }
    }
}

/// <summary>A part that an option hides, by its path from the block, with the command that shows it again.</summary>
public sealed record HiddenPartRow(string Path, ICommand Show);

/// <summary>The options of a set of variants that show the parts selected.</summary>
public sealed record VariantPartsRow(string Set, IReadOnlyList<PartShownChoice> Options);

/// <summary>An option, whether it shows the parts selected, null for some of them, and the command that turns it.</summary>
public sealed record PartShownChoice(string Option, bool? IsShown, ICommand Toggle);

/// <summary>The option a component shows of a set of variants, with the others to choose from.</summary>
public sealed record VariantChoiceRow(string Set, string Chosen, IReadOnlyList<MenuChoice> Options);

/// <summary>A set of variants of the block of a tab: its name and its options.</summary>
public sealed partial class VariantSetRow : ObservableObject
{
    private readonly VariantsViewModel _owner;
    private readonly int _index;

    internal VariantSetRow(VariantsViewModel owner, int index, VariantSet set, IReadOnlyList<Material> used,
        IReadOnlyList<Material> materials)
    {
        _owner = owner;
        _index = index;
        _name = set.Name;
        Options = [.. set.Options.Select((option, i) => new VariantOptionRow(owner, index, i, option, used, materials))];
        ShowPreview(owner.Preview);
    }

    private readonly string _name;

    /// <summary>The name; set, it renames the set.</summary>
    public string Name
    {
        get => _name;
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && value != _name)
            {
                _owner.RenameSet(_index, value);
            }
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<VariantOptionRow> Options { get; }

    internal void ShowPreview(IReadOnlyDictionary<string, string> preview)
    {
        string shown = preview.GetValueOrDefault(Name) ?? (Options.Count > 0 ? Options[0].Name : string.Empty);
        foreach (VariantOptionRow option in Options)
        {
            option.IsPreviewed = option.Name == shown;
        }
    }

    [RelayCommand]
    private void AddOption() => _owner.AddOption(_index);

    [RelayCommand]
    private void Remove() => _owner.RemoveSet(_index);
}

/// <summary>An option of a set of variants: its name, the materials it replaces, and whether the view shows it.</summary>
public sealed partial class VariantOptionRow : ObservableObject
{
    private readonly VariantsViewModel _owner;
    private readonly int _set;
    private readonly int _index;

    internal VariantOptionRow(VariantsViewModel owner, int set, int index, VariantOption option,
        IReadOnlyList<Material> used, IReadOnlyList<Material> materials)
    {
        _owner = owner;
        _set = set;
        _index = index;
        _name = option.Name;
        Replacements =
        [
            .. option.Materials.Select(pair => new ReplacementRow(pair.Key, pair.Value,
            [
                .. materials.Select(material => new MenuChoice(material.Name, material)
                {
                    Choose = new RelayCommand(() => owner.Replace(set, index, pair.Key, material)),
                    IsChosen = ReferenceEquals(material, pair.Value),
                    Brush = MaterialSwatch.BrushOf(material),
                }),
            ], new RelayCommand(() => owner.Replace(set, index, pair.Key, null)))),
        ];
        HiddenParts =
        [
            .. option.Hidden.Select(path => new HiddenPartRow(
                string.Join(" › ", path.Select(entity => entity.Name ?? (entity as BlockReference)?.Block.Name ?? "Part")),
                new RelayCommand(() => owner.SetShown(set, index, [path], shown: true)))),
        ];
        ToReplace =
        [
            .. used.Where(material => !option.Materials.ContainsKey(material)).Select(material =>
                new MenuChoice(material.Name, material)
                {
                    Brush = MaterialSwatch.BrushOf(material),
                    // Replaced by itself until another is chosen: kept, so that the row stays to choose it.
                    Choose = new RelayCommand(() => owner.Replace(set, index, material,
                        materials.FirstOrDefault(other => !ReferenceEquals(other, material)) ?? material)),
                }),
        ];
    }

    private readonly string _name;

    /// <summary>The name; set, it renames the option.</summary>
    public string Name
    {
        get => _name;
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && value != _name)
            {
                _owner.RenameOption(_set, _index, value);
            }
            OnPropertyChanged();
        }
    }

    /// <summary>Whether the view of the tab shows this option.</summary>
    [ObservableProperty]
    public partial bool IsPreviewed { get; set; }

    public IReadOnlyList<ReplacementRow> Replacements { get; }

    /// <summary>The parts of the block this option hides.</summary>
    public IReadOnlyList<HiddenPartRow> HiddenParts { get; }

    /// <summary>The materials of the block this option does not replace yet, to replace one.</summary>
    public IReadOnlyList<MenuChoice> ToReplace { get; }

    public bool CanReplace => ToReplace.Count > 0;

    [RelayCommand]
    private void ShowInView() => _owner.PreviewOption(_set, Name);

    [RelayCommand]
    private void Remove() => _owner.RemoveOption(_set, _index);
}

/// <summary>A material that an option replaces, with the one shown in its place, to choose from the materials.</summary>
public sealed record ReplacementRow(Material Replaced, Material Replacement, IReadOnlyList<MenuChoice> Choices,
    ICommand Remove)
{
    public Avalonia.Media.IBrush ReplacedBrush => MaterialSwatch.BrushOf(Replaced);

    public Avalonia.Media.IBrush ReplacementBrush => MaterialSwatch.BrushOf(Replacement);
}
