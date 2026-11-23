using ModelingToolkit.Core.Kernel;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Editing.Tools;

/// <summary>
/// Erases what the pointer passes over with the button held, as one command when it is let go, or what is clicked: an
/// edge of a shape of the block being edited, with the faces it bounds; a face; a component or a mesh, whole.
/// </summary>
public sealed class EraserTool : Tool
{
    private const string StartHint = "Click what to erase, or drag over it: edges, faces, components, meshes";
    private const string ErasingHint = "Let go to erase what is marked · Esc keeps it";

    private readonly List<ElementReference> _elements = [];
    private readonly List<Entity> _entities = [];
    private bool _pressed;

    public override string Name => "Eraser";

    public override bool TakesDrags => true;

    protected override void OnActivated() => Restart();

    protected override void OnDeactivated() => _pressed = false;

    public override void Press(ToolInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        Restart();
        _pressed = true;
        Hint = ErasingHint;
        Mark(input.Pick);
    }

    public override void Drag(ToolInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (_pressed)
        {
            Mark(input.Pick);
        }
    }

    public override void Release(ToolInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (_pressed)
        {
            Mark(input.Pick);
            Erase();
        }
    }

    /// <summary>A click without a drag, as the 3D view gives when it turns the view on drags.</summary>
    public override void Click(ToolInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        Restart();
        Mark(input.Pick);
        Erase();
    }

    public override bool Key(ToolKey key, ToolModifiers modifiers)
    {
        if (key == ToolKey.Escape && _pressed)
        {
            Restart();
            return true;
        }
        return false;
    }

    // What is under the pointer, marked once: an edge or a face of a shape of the block, else what holds it there.
    private void Mark(ToolPick pick)
    {
        if (pick.Path is not [var entity, ..] path)
        {
            return;
        }
        if (path.Count == 1 && pick.Element is { Kind: ElementKind.Edge or ElementKind.Face } element)
        {
            if (!_elements.Contains(element) && !_entities.Contains(entity))
            {
                _elements.Add(element);
                Show();
            }
            return;
        }
        if (!_entities.Contains(entity))
        {
            _entities.Add(entity);
            _elements.RemoveAll(marked => ReferenceEquals(marked.Entity, entity));
            Show();
        }
    }

    // The marks: the edges along them, the faces and the entities by their boxes.
    private void Show()
    {
        var lines = new List<PreviewLine>();
        foreach (ElementReference element in _elements)
        {
            IGeometryKernel kernel = element.Entity.Kernel;
            IEnumerable<int> edges = element.Kind == ElementKind.Edge
                ? [element.Index]
                : kernel.GetFaceEdges(element.Entity.Shape, element.Index);
            foreach (int index in edges)
            {
                EdgeInfo edge = kernel.GetEdgeInfo(element.Entity.Shape, index);
                lines.Add(new PreviewLine(edge.Start, edge.Middle));
                lines.Add(new PreviewLine(edge.Middle, edge.End));
            }
        }
        foreach (Entity entity in _entities)
        {
            lines.AddRange(BoxLines(entity.GetBoundingBox()));
        }
        Host.ShowPreview(new ToolPreview(lines, null));
    }

    private static IEnumerable<PreviewLine> BoxLines(Geometry.BoundingBox box)
    {
        if (box.IsEmpty)
        {
            yield break;
        }
        Geometry.Point3d Corner(int i) => new(
            (i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z);
        for (int i = 0; i < 8; i++)
        {
            foreach (int bit in new[] { 1, 2, 4 })
            {
                if ((i & bit) == 0)
                {
                    yield return new PreviewLine(Corner(i), Corner(i | bit));
                }
            }
        }
    }

    private void Erase()
    {
        var commands = new List<IEditCommand>();
        try
        {
            if (EraseCommand.Of(_elements) is { } erase)
            {
                commands.Add(erase);
            }
            commands.AddRange(_entities.Where(entity => entity.Owner is not null).Select(entity => new DeleteCommand(entity)));
            if (commands.Count > 0)
            {
                Host.Session.Execute(new CompositeCommand("Erase", commands));
            }
        }
        catch (Exception exception) when (exception is GeometryKernelException or ArgumentException or EditRefusedException)
        {
            Host.Report($"It could not be erased: {exception.Message}");
        }
        Restart();
    }

    private void Restart()
    {
        _pressed = false;
        _elements.Clear();
        _entities.Clear();
        Hint = StartHint;
        if (IsActive)
        {
            Host.ShowPreview(ToolPreview.Empty);
        }
    }
}
