using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Editing;

/// <summary>
/// Where the edits of a document happen: a block, the model or another block of the document. The tools work on its
/// entities, in its coordinates, and the paths of entities start from it. A change of the document that takes the
/// block away raises <see cref="Removed"/>.
/// </summary>
public sealed class EditContext : IDisposable
{
    private readonly Document _document;

    /// <summary>The context of the model of a document, which follows its changes until disposed.</summary>
    public EditContext(Document document)
        : this(document, (document ?? throw new ArgumentNullException(nameof(document))).Root)
    {
    }

    /// <summary>The context of a block of a document, or of its model, which follows its changes until disposed.</summary>
    /// <exception cref="ArgumentException">The block is not the model or one of the blocks of the document.</exception>
    public EditContext(Document document, Block block)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(block);
        if (block.Document != document)
        {
            throw new ArgumentException("The block is not one of the document.", nameof(block));
        }

        _document = document;
        Block = block;
        document.Changed += OnDocumentChanged;
    }

    /// <summary>The block whose entities are edited, where the paths of entities start.</summary>
    public Block Block { get; }

    /// <summary>Whether the block is no longer one of the document; see <see cref="Removed"/>.</summary>
    public bool IsRemoved => Block.Document != _document;

    /// <summary>Raised after a change of the document takes the block away, such as the undo of the import that added it.</summary>
    public event EventHandler? Removed;

    /// <summary>
    /// The entity a path ends with, when it is an entity of the block; null for one inside a component of it, which is
    /// edited in the block of that component.
    /// </summary>
    public Entity? Reach(IReadOnlyList<Entity> path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path is [{ } entity] && ReferenceEquals(entity.Owner, Block) ? entity : null;
    }

    /// <summary>Stops following the changes of the document.</summary>
    public void Dispose() => _document.Changed -= OnDocumentChanged;

    private void OnDocumentChanged(object? sender, DocumentChange change)
    {
        if (change is BlockRemoved { Block: var removed } && ReferenceEquals(removed, Block))
        {
            Removed?.Invoke(this, EventArgs.Empty);
        }
    }
}
