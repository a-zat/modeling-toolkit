using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Kernel;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Editing.Tools;

/// <summary>
/// Selects what is clicked in the block being edited: a component, whose block a double click opens in a tab; a face,
/// edge or vertex of a shape; a mesh. Shift, or Command (Control elsewhere), adds what is clicked to the selection, or
/// takes it out. A click on nothing, or Escape, clears the selection.
/// <para>
/// An entity selected alone shows the handles of the face of its box under the pointer, the box turned with it: a
/// corner moves it anywhere, snapping as the move tool does; the middle of an edge, or the square at the middle of a
/// face, along one axis; the arrows at the middle of a face turn it around the normal of the face. A drag on the entity
/// itself moves it from the point pressed to where it is let go. Several selected are framed by one box, without
/// handles. <see cref="Place"/> makes the selection follow the pointer until a click, as a model imported or pasted.
/// </para>
/// </summary>
public sealed class SelectTool(IGeometryKernel? kernel = null) : Tool
{
    // Moves the selection by the corners and the edges of its box; without a kernel, as for viewing, only faces turn it.
    private readonly MoveTool? _mover = kernel is null ? null : new MoveTool(kernel);
    private Grab? _grab;

    // A handle taken: by a corner or an edge, the mover moves the selection; by a face, it turns around its normal.
    private sealed record Grab(SelectionHandles Handles, SelectionHandle Handle)
    {
        public Vector3d? From; // where the turn starts
        public HandleDrag? Turn;
        public bool Moved;
    }

    public override string Name => "Select";

    /// <summary>
    /// The handle of a press on the selection itself, away from its handles: a drag moves it from the point pressed,
    /// snapped as the move tool snaps, to where it is let go, snapped to what is there.
    /// </summary>
    public const int SelectionBody = -1;

    /// <summary>The handles of the entity selected, when it is in the block being edited; null for none.</summary>
    public SelectionHandles? Handles
    {
        get
        {
            if (!IsActive || Host.Entities.Primary is not { } path || Host.Context.Reach(path) is not { } entity)
            {
                return null;
            }
            int revision = Host.Session.Revision;
            if (_handles is not { } handles || !ReferenceEquals(handles.Entity, entity) || _handlesFor != revision)
            {
                _handles = new SelectionHandles(entity, Transform.Identity);
                _handlesFor = revision;
            }
            return _handles.IsEmpty ? null : _handles;
        }
    }

    private SelectionHandles? _handles;
    private int? _handlesFor; // the revision of the document they were made at

    /// <summary>Whether a handle is being dragged, or the selection placed.</summary>
    public bool IsDraggingHandle => _grab is not null || _placing is not null;

    // The selection being placed, as a model imported, and what to do if it is not.
    private Action? _placing;

    /// <summary>Whether the selection follows the pointer, until a click places it.</summary>
    public bool IsPlacing => _placing is not null;

    /// <summary>
    /// Makes the selection follow the pointer from a point of it, snapping as the move tool does, until a click places
    /// it there, as one command; Escape leaves it where it is and calls back. Whether it follows.
    /// </summary>
    public bool Place(Point3d from, Action? cancelled = null)
    {
        if (_mover is null || _grab is not null)
        {
            return false;
        }
        StopPlacing();
        _mover.Activate(Host);
        if (!_mover.Grab(new Inference(InferenceKind.Endpoint, from)))
        {
            _mover.Deactivate();
            return false;
        }
        _placing = cancelled ?? (() => { });
        Hint = "Click where it goes · Esc stops";
        return true;
    }

    private void StopPlacing()
    {
        if (_placing is null)
        {
            return;
        }
        _placing = null;
        if (_mover is { IsActive: true })
        {
            _mover.Deactivate();
        }
        Measurement = null;
        Host.ShowPreview(ToolPreview.Empty);
        Hint = HintFor(ToolPick.Nothing);
    }

    public override void Press(ToolInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        _grab = null;
        if (_placing is not null)
        {
            return;
        }
        if (input.Handle == SelectionBody && Handles is { } held && _mover is not null)
        {
            // Taken by the point pressed, as the move tool takes it by a click.
            _mover.Activate(Host);
            _mover.Click(input);
            if (_mover.TakenAt is not { } taken)
            {
                _mover.Deactivate();
                return;
            }
            _grab = new Grab(held, new SelectionHandle(HandleKind.Move, taken, new Inference(InferenceKind.Endpoint, taken)));
            Hint = "Drag where it goes · Esc stops";
            return;
        }
        if (input.Handle is not { } index || Handles is not { } handles || index < 0 || index >= handles.Handles.Count)
        {
            return;
        }
        SelectionHandle handle = handles.Handles[index];
        if (handle.Kind != HandleKind.Rotate)
        {
            if (_mover is null)
            {
                return;
            }
            _mover.Activate(Host);
            if (!_mover.Grab(handle.Grip, constrained: true))
            {
                _mover.Deactivate();
                return;
            }
        }
        _grab = new Grab(handles, handle);
        Hint = handle.Kind == HandleKind.Rotate ? "Drag around to turn it · Esc stops" : "Drag where it goes · Esc stops";
    }

    public override void Drag(ToolInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (_grab is not { } grab)
        {
            return;
        }
        if (grab.Handle.Kind != HandleKind.Rotate)
        {
            grab.Moved = true;
            _mover!.Hover(input);
            MeasurementName = _mover.MeasurementName;
            Measurement = _mover.Measurement;
            return;
        }
        Vector3d? from = grab.From;
        if (input.Pick.Ray is not { } ray || SelectionHandles.Turn(grab.Handle, ray, ref from,
                grab.Handle.Grip.Direction is { } axis ? RotateTool.Heading(grab.Handles.Entity, grab.Handles.Placement, axis) : null)
            is not { } turn)
        {
            return;
        }
        grab.From = from;
        grab.Turn = turn;
        Measurement = Measurements.FormatAngle(turn.Measure);
        MeasurementName = "Angle";
        if (grab.Handles.Entity is BlockReference reference)
        {
            Transform placement = grab.Handles.Placement;
            Host.PreviewPlacements(new Dictionary<BlockReference, Transform>
            {
                [reference] = placement.Inverse() * turn.Transform * placement * reference.Transform,
            });
        }
        Host.ShowPreview(new ToolPreview([.. turn.Lines, .. grab.Handles.Box(turn.Transform)], null));
    }

    public override void Release(ToolInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (_grab is not { } grab)
        {
            return;
        }
        if (grab.Handle.Kind != HandleKind.Rotate)
        {
            IReadOnlyList<Entity>? selected = Host.Entities.Primary;
            Entity entity = grab.Handles.Entity;
            Block? owner = entity.Owner;
            int index = owner?.Entities.IndexOf(entity) ?? -1;
            if (grab.Moved)
            {
                _mover!.Click(input); // where it is let go
            }
            StopDrag();
            Reselect(selected, entity, owner, index);
            return;
        }
        StopDrag();
        if (grab.Turn is not { } turn || Math.Abs(turn.Measure) < 1e-9)
        {
            return;
        }
        Transform placement = grab.Handles.Placement;
        IReadOnlyList<Entity>? path = Host.Entities.Primary;
        Entity turned = grab.Handles.Entity;
        Block? block = turned.Owner;
        int at = block?.Entities.IndexOf(turned) ?? -1;
        try
        {
            Host.Session.Execute(TransformCommands.Of("Rotate", turned, placement.Inverse() * turn.Transform * placement));
            Reselect(path, turned, block, at);
        }
        catch (Exception exception) when (exception is Kernel.GeometryKernelException or ArgumentException or EditRefusedException)
        {
            Host.Report($"The object could not be changed: {exception.Message}");
        }
    }

    // A mesh or a shape is replaced by the one transformed, which stays selected.
    private void Reselect(IReadOnlyList<Entity>? selected, Entity entity, Block? owner, int index)
    {
        if (selected is { Count: > 0 } && owner is not null && entity.Owner is null &&
            index >= 0 && index < owner.Entities.Count)
        {
            Host.Entities.Select([.. selected.Take(selected.Count - 1), owner.Entities[index]]);
        }
    }

    private void StopDrag()
    {
        if (_mover is { IsActive: true })
        {
            _mover.Deactivate();
        }
        if (_grab is { Handles.Entity: BlockReference reference })
        {
            Host.PreviewPlacements(new Dictionary<BlockReference, Transform>());
        }
        _grab = null;
        Measurement = null;
        Host.ShowPreview(ToolPreview.Empty);
        Hint = HintFor(ToolPick.Nothing);
    }

    protected override void OnDeactivated()
    {
        Face = null;
        if (_grab is not null)
        {
            StopDrag();
        }
        StopPlacing();
    }

    protected override void OnActivated() => Hint = HintFor(ToolPick.Nothing);

    public override void Hover(ToolInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (_placing is not null)
        {
            _mover!.Hover(input);
            MeasurementName = _mover.MeasurementName;
            Measurement = _mover.Measurement;
            return;
        }
        Hint = HintFor(input.Pick);
        PointFace(input);
    }

    /// <summary>
    /// The face of the box of the selection under the pointer, whose handles show; it stays while the pointer is on one
    /// of them, as on a corner, which is half off the face, or within <see cref="FaceMargin"/> of its sides. Null when
    /// the pointer is off the box.
    /// </summary>
    public int? Face { get; private set; }

    /// <summary>How far beyond the sides of the face pointed at, in units of the screen, its handles stay shown.</summary>
    public const double FaceMargin = 24;

    private void PointFace(ToolInput input)
    {
        int? face = null;
        if (_grab is null && Handles is { IsFlat: false } handles && input.Pick.Ray is { } ray)
        {
            face = handles.FaceUnder(ray, Face, FaceMargin);
            if (face is null && Face is { } current && input.Handle is { } handle && handles.OnFace(current).Contains(handle))
            {
                face = current;
            }
        }
        Face = face;
    }

    public override void Click(ToolInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (_placing is not null)
        {
            IReadOnlyList<Entity>? selected = Host.Entities.Primary;
            _mover!.Click(input);
            StopPlacing();
            if (selected is not null)
            {
                Host.Entities.Select(selected); // still selected, to take it by its handles
            }
            return;
        }
        IToolHost host = Host;
        if (input.Pick.Path is not { Count: > 0 } path)
        {
            host.Entities.Select(null);
            host.Elements.Clear();
            return;
        }

        if (path[0] is BlockReference component)
        {
            if (input.ClickCount == 2)
            {
                host.Open(component); // the first click selected it
            }
            else if (Adds(input.Modifiers))
            {
                host.Entities.Toggle([component]); // with the others selected
            }
            else
            {
                host.Elements.Clear();
                host.Entities.Select([component]);
            }
        }
        else if (input.ClickCount > 1)
        {
            // The first click selected it.
        }
        else if (input.Pick.Element is { } element)
        {
            if (Adds(input.Modifiers))
            {
                host.Elements.Toggle(element); // with the others selected, components too
            }
            else
            {
                host.Entities.Select(null);
                host.Elements.Select(element);
            }
        }
        else if (Adds(input.Modifiers))
        {
            host.Entities.Toggle(path); // a mesh, with the others selected
        }
        else
        {
            host.Elements.Clear();
            host.Entities.Select(path);
        }
        Hint = HintFor(input.Pick);
    }

    public override bool Key(ToolKey key, ToolModifiers modifiers)
    {
        IToolHost host = Host;
        if (key != ToolKey.Escape)
        {
            return false;
        }
        if (_grab is not null)
        {
            StopDrag();
            return true;
        }
        if (_placing is { } cancelled)
        {
            StopPlacing();
            cancelled();
            return true;
        }
        if (host.Elements.Count > 0 || host.Entities.Count > 0)
        {
            host.Elements.Clear();
            host.Entities.Select(null);
            return true;
        }
        return false;
    }

    private static string HintFor(ToolPick pick)
    {
        if (pick.Path is not { Count: > 0 } path)
        {
            return "Click an object to select it";
        }
        if (path[0] is BlockReference reference)
        {
            return $"Click to select {reference.Name ?? reference.Block.Name}, Shift-click to add or remove it, double-click to open its block";
        }
        if (pick.Element is { } element)
        {
            string kind = element.Kind.ToString().ToLowerInvariant();
            return $"Click to select the {kind}, Shift-click to add or remove it";
        }
        return "Click to select the mesh, Shift-click to add or remove it";
    }

    // Shift, or Command (Control elsewhere), adds what is clicked to the selection, or takes it out.
    private static bool Adds(ToolModifiers modifiers) =>
        (modifiers & (ToolModifiers.Shift | ToolModifiers.Meta | ToolModifiers.Control)) != 0;
}
