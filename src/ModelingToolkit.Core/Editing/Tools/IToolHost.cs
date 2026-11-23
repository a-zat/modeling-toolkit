using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Editing.Tools;

/// <summary>What the tools work on: the edits of the open document, where they happen, and the selection.</summary>
public interface IToolHost
{
    /// <summary>Runs the changes of the tools, as commands that can be undone.</summary>
    EditSession Session { get; }

    /// <summary>The block being edited, where the paths of entities start.</summary>
    EditContext Context { get; }

    /// <summary>The faces, edges and vertices selected.</summary>
    ElementSelection Elements { get; }

    /// <summary>The path of the entity selected, from the block being edited; null for none. Elements are selected without it.</summary>
    IReadOnlyList<Entity>? SelectedEntity { get; }

    /// <summary>Selects an entity by its path, from the block being edited, or none.</summary>
    void SelectEntity(IReadOnlyList<Entity>? path);

    /// <summary>The kinds of points and directions the pointer snaps to.</summary>
    SnapKinds Snaps => SnapKinds.All;

    /// <summary>Adds an entity to those selected, or takes it out when it is one of them, by its path.</summary>
    void ToggleEntity(IReadOnlyList<Entity> path) => SelectEntity(path);

    /// <summary>Opens the block of a component to edit it on its own, as a double click on it asks.</summary>
    void Open(BlockReference reference)
    {
    }

    /// <summary>Shows what the tool is doing over the 3D view, in place of what it showed; empty for nothing.</summary>
    void ShowPreview(ToolPreview preview);

    /// <summary>
    /// Shows a reference placed otherwise than it is, by a transform in the coordinates of its block, as a tool would
    /// place it; null shows it as it is again.
    /// </summary>
    void PreviewPlacement(BlockReference reference, Geometry.Transform? transform)
    {
    }

    /// <summary>Tells the user that an edit was refused, and why.</summary>
    void Report(string message);
}
