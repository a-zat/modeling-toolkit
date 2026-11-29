using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Editing;

/// <summary>
/// Runs the commands that change a document, and keeps them to undo and redo them.
/// </summary>
public sealed class EditSession
{
    private readonly Stack<IEditCommand> _undo = new();
    private readonly Stack<IEditCommand> _redo = new();
    private bool _running;

    public EditSession(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        Document = document;
    }

    public Document Document { get; }

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>The name of the command that <see cref="Undo"/> reverts; null when there is none.</summary>
    public string? UndoName => CanUndo ? _undo.Peek().Name : null;

    /// <summary>Whether a command is the one that <see cref="Undo"/> reverts: the last one done, and not undone since.</summary>
    public bool IsLastDone(IEditCommand command) => _undo.TryPeek(out IEditCommand? top) && ReferenceEquals(top, command);

    /// <summary>The name of the command that <see cref="Redo"/> applies again; null when there is none.</summary>
    public string? RedoName => CanRedo ? _redo.Peek().Name : null;

    /// <summary>Whether the document changed since it was opened or since <see cref="MarkSaved"/>.</summary>
    public bool IsModified => !ReferenceEquals(_undo.TryPeek(out IEditCommand? top) ? top : null, _saved);

    private IEditCommand? _saved;

    /// <summary>Raised when what can be undone or redone changes.</summary>
    public event EventHandler? Changed;

    /// <summary>A number that changes each time the document changes, done, undone or redone, to know a cache stale.</summary>
    public int Revision { get; private set; }

    /// <summary>
    /// Applies a command. It becomes the step to undo, and what could be redone is forgotten.
    /// </summary>
    /// <exception cref="EditRefusedException">The command refused its change; nothing was changed.</exception>
    /// <remarks>
    /// A command that follows one that can take it (<see cref="IMergingCommand"/>) joins it as one step, unless that one
    /// is the step saved, which must stay as it is to know whether the document changed.
    /// </remarks>
    public void Execute(IEditCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        Run(command.Apply);
        if (!(_undo.TryPeek(out IEditCommand? top) && !ReferenceEquals(top, _saved) && top is IMergingCommand merging &&
              merging.Absorb(command)))
        {
            _undo.Push(command);
        }
        _redo.Clear();
        Revision++;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Undo()
    {
        if (!CanUndo)
        {
            throw new InvalidOperationException("There is nothing to undo.");
        }

        IEditCommand command = _undo.Peek();
        Run(command.Revert);
        _redo.Push(_undo.Pop());
        Revision++;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <exception cref="EditRefusedException">The command refused its change this time; it can still be redone.</exception>
    public void Redo()
    {
        if (!CanRedo)
        {
            throw new InvalidOperationException("There is nothing to redo.");
        }

        IEditCommand command = _redo.Peek();
        Run(command.Apply);
        _undo.Push(_redo.Pop());
        Revision++;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Remembers the current step as the one saved: <see cref="IsModified"/> is false until the next change.</summary>
    public void MarkSaved()
    {
        _saved = _undo.TryPeek(out IEditCommand? top) ? top : null;
        Revision++;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // A command must not run another one through the session, from a handler of the changes of the document.
    private void Run(Action action)
    {
        if (_running)
        {
            throw new InvalidOperationException("A command is already running.");
        }

        _running = true;
        try
        {
            // The changes of a command are committed together, once it is done or has refused.
            using (Document.BeginChanges())
            {
                action();
            }
        }
        finally
        {
            _running = false;
        }
    }
}
