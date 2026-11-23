using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Editing;

/// <summary>
/// Where the edits of a document happen: a root block, the model or a block of the document, or the block of a
/// reference entered from it, possibly through other references. The tools work on the entities of that block, in its
/// coordinates, and the paths of entities start from the root. A change of the document that takes a reference of the
/// path away leaves the context back to the references that remain; one that takes the root away raises
/// <see cref="RootRemoved"/>.
/// </summary>
public sealed class EditContext : IDisposable
{
    private readonly Document _document;
    private readonly List<BlockReference> _path = [];

    /// <summary>The context of the model of a document, which follows its changes until disposed.</summary>
    public EditContext(Document document)
        : this(document, (document ?? throw new ArgumentNullException(nameof(document))).Root)
    {
    }

    /// <summary>The context of a block of a document, or of its model, which follows its changes until disposed.</summary>
    /// <exception cref="ArgumentException">The block is not the model or one of the blocks of the document.</exception>
    public EditContext(Document document, Block root)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(root);
        if (root.Document != document)
        {
            throw new ArgumentException("The root is not a block of the document.", nameof(root));
        }

        _document = document;
        Root = root;
        document.Changed += OnDocumentChanged;
    }

    /// <summary>The block the context starts from, where the paths of entities start.</summary>
    public Block Root { get; }

    /// <summary>The references entered, from the root; empty at the root.</summary>
    public IReadOnlyList<BlockReference> Path => [.. _path];

    public bool IsAtRoot => _path.Count == 0;

    /// <summary>Whether the root is no longer a block of the document; see <see cref="RootRemoved"/>.</summary>
    public bool IsRootRemoved => Root.Document != _document;

    /// <summary>The block whose entities are edited: <see cref="Root"/> when no reference is entered.</summary>
    public Block Block => _path.Count == 0 ? Root : _path[^1].Block;

    /// <summary>The placement of the block in the root: the transforms of the references entered, composed.</summary>
    public Transform Placement => _path.Aggregate(Transform.Identity, (placement, reference) => placement * reference.Transform);

    /// <summary>Raised after the context changes.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Raised after a change of the document takes the root away, such as the undo of the import that added it; the
    /// context is then back at the root, and stays there.
    /// </summary>
    public event EventHandler? RootRemoved;

    /// <summary>Enters the block of a reference of the current block.</summary>
    /// <exception cref="ArgumentException">The reference is not an entity of <see cref="Block"/>.</exception>
    public void Enter(BlockReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!ReferenceEquals(reference.Owner, Block))
        {
            throw new ArgumentException("Only a reference of the block being edited can be entered.", nameof(reference));
        }

        _path.Add(reference);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Goes back to the block the current one was entered from; nothing at the root.</summary>
    public void Leave()
    {
        if (_path.Count > 0)
        {
            _path.RemoveAt(_path.Count - 1);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Goes back to the root.</summary>
    public void LeaveAll()
    {
        if (_path.Count > 0)
        {
            _path.Clear();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// What a path of entities from the root is in this context: <see langword="null"/> for a path outside it,
    /// otherwise the entities of the path from the block being edited, the first one an entity of that block.
    /// </summary>
    public IReadOnlyList<Entity>? Within(IReadOnlyList<Entity> path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Count <= _path.Count)
        {
            return null;
        }
        for (int i = 0; i < _path.Count; i++)
        {
            if (!ReferenceEquals(path[i], _path[i]))
            {
                return null;
            }
        }
        return path.Skip(_path.Count).ToArray();
    }

    /// <summary>
    /// The entity a path from the root ends with, when it is an entity of the block being edited, with the placement
    /// of that block in the root; null otherwise.
    /// </summary>
    public (Entity Entity, Transform Placement)? Reach(IReadOnlyList<Entity> path) =>
        Within(path) is [{ } entity] ? (entity, Placement) : null;

    /// <summary>Stops following the changes of the document.</summary>
    public void Dispose() => _document.Changed -= OnDocumentChanged;

    // The references that remain, each in the block of the one before it, the first in the root.
    private void OnDocumentChanged(object? sender, DocumentChange change)
    {
        if (change is PropertyChanged)
        {
            return;
        }
        if (change is BlockRemoved { Block: var removed } && ReferenceEquals(removed, Root))
        {
            _path.Clear();
            RootRemoved?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (_path.Count == 0)
        {
            return;
        }

        Block block = Root;
        int kept = 0;
        while (kept < _path.Count && ReferenceEquals(_path[kept].Owner, block) && block.Document == _document)
        {
            block = _path[kept].Block;
            kept++;
        }
        if (kept < _path.Count)
        {
            _path.RemoveRange(kept, _path.Count - kept);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
