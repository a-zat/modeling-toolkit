namespace ModelingToolkit.Core.Editing;

/// <summary>
/// A change of a document that can be undone. <see cref="Apply"/> and <see cref="Revert"/> alternate, starting with
/// <see cref="Apply"/>: redoing applies the command again.
/// </summary>
public interface IEditCommand
{
    /// <summary>What the command does, as the undo and redo commands show it: "Rename", "Delete"...</summary>
    string Name { get; }

    /// <exception cref="EditRefusedException">The change cannot be made; the document is left as it was.</exception>
    void Apply();

    void Revert();
}

/// <summary>
/// A command that the next one can join, as the changes of a value dragged along a slider, which then undo as one step.
/// </summary>
public interface IMergingCommand : IEditCommand
{
    /// <summary>
    /// Takes the change of a command applied right after this one, so that reverting this one reverts both; whether it
    /// could. The command given is then forgotten.
    /// </summary>
    bool Absorb(IEditCommand following);
}
