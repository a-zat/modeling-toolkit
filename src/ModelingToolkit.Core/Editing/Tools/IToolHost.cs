using ModelingToolkit.Core.Geometry;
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

    /// <summary>The entities selected, by their paths from the block being edited; elements are selected without them.</summary>
    EntitySelection Entities { get; }

    /// <summary>The kinds of points and directions the pointer snaps to.</summary>
    SnapKinds Snaps { get; }

    /// <summary>Opens the block of a component to edit it on its own, as a double click on it asks.</summary>
    void Open(BlockReference reference);

    /// <summary>Shows what the tool is doing over the 3D view, in place of what it showed; empty for nothing.</summary>
    void ShowPreview(ToolPreview preview);

    /// <summary>
    /// Shows references placed otherwise than they are, each by a transform in the coordinates of its block, as a tool
    /// would place them, in place of those shown so before; none shows them all as they are again.
    /// </summary>
    void PreviewPlacements(IReadOnlyDictionary<BlockReference, Transform> placements);

    /// <summary>Tells the user that an edit was refused, and why.</summary>
    void Report(string message);
}
