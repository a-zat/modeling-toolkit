using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Editing;

/// <summary>
/// The entities selected in a block of a document, its model or another, each by its path from that block, in the order
/// they were selected, each once: the last one is the one the tools take and the properties show. A path stays selected
/// while it holds together in the block (<see cref="EntityPaths.IsIn"/>): the changes of the document that take it apart,
/// such as deleting or replacing one of its entities, unselect it.
/// </summary>
public sealed class EntitySelection : IDisposable
{
    private readonly Document _document;
    private readonly Block _root;
    private readonly List<IReadOnlyList<Entity>> _selected = [];

    /// <summary>An empty selection in a block of a document, which follows the changes of the document until disposed.</summary>
    /// <exception cref="ArgumentException">The block is not the model or one of the blocks of the document.</exception>
    public EntitySelection(Document document, Block root)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(root);
        if (root.Document != document)
        {
            throw new ArgumentException("The root is not a block of the document.", nameof(root));
        }
        _document = document;
        _root = root;
        document.Changed += OnDocumentChanged;
    }

    /// <summary>An empty selection in the model of a document.</summary>
    public EntitySelection(Document document)
        : this(document, (document ?? throw new ArgumentNullException(nameof(document))).Root)
    {
    }

    /// <summary>The block the paths start from.</summary>
    public Block Root => _root;

    /// <summary>The paths selected, in the order they were selected.</summary>
    public IReadOnlyList<IReadOnlyList<Entity>> Paths => [.. _selected];

    /// <summary>The path selected last, which the tools take and the properties show; null for none.</summary>
    public IReadOnlyList<Entity>? Primary => _selected.Count > 0 ? _selected[^1] : null;

    public int Count => _selected.Count;

    /// <summary>
    /// The paths the edits of the selection act on: those selected, less those inside another one selected, in the
    /// order they were selected.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<Entity>> Targets
    {
        get
        {
            var entities = new HashSet<Entity>(_selected.Select(path => path[^1]), ReferenceEqualityComparer.Instance);
            return [.. _selected.Where(path => !path.Take(path.Count - 1).Any(entities.Contains))];
        }
    }

    /// <summary>Raised after the paths selected change.</summary>
    public event EventHandler? Changed;

    /// <summary>Stops following the changes of the document.</summary>
    public void Dispose() => _document.Changed -= OnDocumentChanged;

    public bool Contains(IReadOnlyList<Entity> path) => _selected.Exists(selected => EntityPaths.Same(selected, path));

    /// <summary>Selects only a path, or none with null or a path that does not hold together in the root.</summary>
    public void Select(IReadOnlyList<Entity>? path) => Select(path is null ? [] : [path], add: false);

    /// <summary>
    /// Selects paths, in place of those selected or, with <paramref name="add"/>, after them: the last becomes the one
    /// selected last. Those that do not hold together in the root are left out.
    /// </summary>
    public void Select(IEnumerable<IReadOnlyList<Entity>> paths, bool add)
    {
        ArgumentNullException.ThrowIfNull(paths);
        List<IReadOnlyList<Entity>> chosen = [.. paths.Where(path => path.Count > 0 && IsIn(path))];
        List<IReadOnlyList<Entity>> before = [.. _selected];
        if (!add)
        {
            _selected.Clear();
        }
        foreach (IReadOnlyList<Entity> path in chosen)
        {
            _selected.RemoveAll(selected => EntityPaths.Same(selected, path)); // moved to the end, as selected last
            _selected.Add([.. path]);
        }
        RaiseIfChanged(before);
    }

    /// <summary>Adds a path to the selection, as selected last, or takes it out when it is selected.</summary>
    public void Toggle(IReadOnlyList<Entity> path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (_selected.RemoveAll(selected => EntityPaths.Same(selected, path)) > 0)
        {
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }
        Select([path], add: true);
    }

    public void Clear()
    {
        if (_selected.Count == 0)
        {
            return;
        }
        _selected.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private bool IsIn(IReadOnlyList<Entity> path) => EntityPaths.IsIn(path, _root, _document);

    private void RaiseIfChanged(List<IReadOnlyList<Entity>> before)
    {
        if (before.Count != _selected.Count || before.Zip(_selected).Any(pair => !EntityPaths.Same(pair.First, pair.Second)))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnDocumentChanged(object? sender, DocumentChange change)
    {
        if (_selected.Count == 0 || change is PropertyChanged or ShapeReplaced or MeshReplaced or LayersChanged or AttachmentsChanged)
        {
            return;
        }
        if (_selected.RemoveAll(path => !IsIn(path)) > 0)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
