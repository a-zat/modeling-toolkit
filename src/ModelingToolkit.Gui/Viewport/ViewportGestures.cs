using Avalonia.Input;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Gui.Viewport;

/// <summary>What a press in the 3D view begins, which decides where the drag that may follow goes.</summary>
internal enum PressKind
{
    /// <summary>Walking: a look around, or a click if the pointer does not move.</summary>
    Look,

    /// <summary>A selection in a window, with its modifier held.</summary>
    Window,

    /// <summary>A drag of the active tool, which takes the drags.</summary>
    ToolDrag,

    /// <summary>A drag of a handle of the selection.</summary>
    Handle,

    /// <summary>A drag of the selection itself, or a click if the pointer does not move.</summary>
    Body,

    /// <summary>With the middle button turning the view: a selection in a window, or a click.</summary>
    LeftPress,

    /// <summary>Anything else, which the viewer takes: a turn, a pan or a zoom, with the press passed to the tool.</summary>
    Viewer,
}

/// <summary>The decisions of the pointer in the 3D view, apart from the control, so that they can be tested.</summary>
internal static class ViewportGestures
{
    /// <summary>What a press begins, given what is under the pointer and how the view is set; in order of priority.</summary>
    /// <param name="handle">The handle of the selection under the pointer; null for none.</param>
    /// <param name="grabbable">The selection that a drag on it moves; null for none.</param>
    /// <param name="under">The path of what is under the pointer; null for nothing.</param>
    public static PressKind Classify(
        bool walking, bool left, KeyModifiers modifiers, bool windowSelection, KeyModifiers windowModifier,
        bool takesDrags, int? handle, IReadOnlyList<Entity>? grabbable, IReadOnlyList<Entity>? under, bool middleOrbits)
    {
        if (walking)
        {
            return PressKind.Look;
        }
        if (windowSelection && modifiers.HasFlag(windowModifier) && left)
        {
            return PressKind.Window;
        }
        if (takesDrags && left)
        {
            return PressKind.ToolDrag;
        }
        if (left && handle is not null)
        {
            return PressKind.Handle;
        }
        if (left && modifiers == KeyModifiers.None && grabbable is { Count: > 0 } && under is not null &&
            EntityPaths.StartsWith(under, grabbable))
        {
            return PressKind.Body;
        }
        return left && middleOrbits ? PressKind.LeftPress : PressKind.Viewer;
    }

    /// <summary>The point nearest to the pointer within a reach, all in units of the view; null for none.</summary>
    public static int? Nearest(IReadOnlyList<(double X, double Y)> points, double x, double y, double reach)
    {
        int? best = null;
        double bestDistance = reach;
        for (int i = 0; i < points.Count; i++)
        {
            double distance = Math.Sqrt(Math.Pow(points[i].X - x, 2) + Math.Pow(points[i].Y - y, 2));
            if (distance < bestDistance)
            {
                best = i;
                bestDistance = distance;
            }
        }
        return best;
    }
}
