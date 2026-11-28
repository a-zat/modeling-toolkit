using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Editing;

/// <summary>
/// The entities cut or copied, kept as they were then, each with where it was in the block it was copied from, to be
/// pasted into a block of the same document at the same places in that block.
/// </summary>
public sealed class EntityClipboard
{
    private List<(Entity Entity, Transform Placement)> _entities = [];
    private Document? _document;

    /// <summary>Whether there is something to paste into a document.</summary>
    public bool CanPaste(Document document) => _entities.Count > 0 && ReferenceEquals(document, _document);

    /// <summary>Keeps a copy of the last entity of a path from a block of a document.</summary>
    public void Copy(Document document, IReadOnlyList<Entity> path) => Copy(document, [path]);

    /// <summary>Keeps a copy of the last entity of each path from a block of a document, in their order.</summary>
    public void Copy(Document document, IReadOnlyList<IReadOnlyList<Entity>> paths)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0 || paths.Any(path => path.Count == 0))
        {
            throw new ArgumentException("There is nothing to copy: a path is empty, or there is none.", nameof(paths));
        }
        _entities = [.. paths.Select(path => (TransformCommands.Duplicate(path[^1], Transform.Identity),
            path.Take(path.Count - 1).OfType<BlockReference>()
                .Aggregate(Transform.Identity, (placement, reference) => placement * reference.Transform)))];
        _document = document;
    }

    /// <summary>
    /// The command that pastes new copies into the block being edited, each at the place it was copied from in its
    /// block, and the copies; null when there is nothing to paste, or a copy is a reference that would put a block in
    /// itself.
    /// </summary>
    public (IEditCommand Command, IReadOnlyList<Entity> Pasted)? Paste(Document document, EditContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!CanPaste(document) ||
            _entities.Any(each => each.Entity is BlockReference reference && reference.Block.Reaches(context.Block)))
        {
            return null;
        }
        Entity[] pasted = [.. _entities.Select(each => TransformCommands.Duplicate(each.Entity, each.Placement))];
        IEditCommand[] adds = [.. pasted.Select(entity => new AddEntityCommand("Paste", context.Block, entity))];
        return (adds.Length == 1 ? adds[0] : new CompositeCommand("Paste", adds), pasted);
    }
}
