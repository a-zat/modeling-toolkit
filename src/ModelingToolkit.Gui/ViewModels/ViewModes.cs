using ModelingToolkit.Core.Model;
using ModelingToolkit.Gui.Viewport;

namespace ModelingToolkit.Gui.ViewModels;

/// <summary>
/// What the clicks in the 3D view of a workspace do for a while, in place of its tool, until the mode has done its work
/// or Escape ends it: one mode at a time.
/// </summary>
internal abstract class ViewMode
{
    /// <summary>What the status bar says while the mode lasts.</summary>
    public abstract string Hint { get; }

    /// <summary>A click in the 3D view; whether the mode has done its work, which ends it.</summary>
    public abstract bool Click(ViewportPick input);
}

/// <summary>Places an anchor or a point of view on a component, where it is clicked.</summary>
/// <param name="Target">The path of the component, which the click must be on.</param>
/// <param name="Add">Adds it, given what is clicked.</param>
internal sealed class PlaceAnchorMode(
    AnchorKind kind, IReadOnlyList<Entity> target, Action<WorkspaceViewModel.AnchorRequest> add) : ViewMode
{
    public AnchorKind Kind => kind;

    public override string Hint
    {
        get
        {
            string name = target[^1] is BlockReference component ? component.Name ?? component.Block.Name : "the component";
            return kind == AnchorKind.PointOfView
                ? $"Click on {name} where to look from: the eyes are above the point clicked. Escape cancels."
                : $"Click on {name} where to put the anchor. Escape cancels.";
        }
    }

    // On the component it is for, where it was clicked.
    public override bool Click(ViewportPick input)
    {
        if (input.Path is not { } path || path.Count <= target.Count || !EntityPaths.StartsWith(path, target))
        {
            return false;
        }
        add(new WorkspaceViewModel.AnchorRequest(target, input.Point, kind));
        return true;
    }
}

/// <summary>Chooses where to stand, to walk from there: a click on what is shown.</summary>
/// <param name="Start">Begins the walk from what is clicked.</param>
internal sealed class PlaceWalkMode(Action<ViewportPick> start) : ViewMode
{
    public override string Hint => "Click where to stand; Escape cancels.";

    public override bool Click(ViewportPick input)
    {
        if (input.Path is null)
        {
            return false;
        }
        start(input);
        return true;
    }
}
