using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Kernel;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Editing.Tools;

/// <summary>
/// A tool that transforms the entities of the block being edited, those selected or else the one clicked, or copies of
/// them with Option (Alt) held, showing their box where it goes.
/// </summary>
public abstract class TransformTool : PointingTool
{
    /// <summary>How far, in degrees, the pointer may be off an axis and still snap to it.</summary>
    public const double AxisAngle = 6;

    protected TransformTool(IGeometryKernel kernel)
        : base(kernel)
    {
        Inference.AxisAngle = AxisAngle;
        Inference.AnyDirection = true;
    }

    // The corners, the middles of the edges and of the faces of the box of the target, or else of the selection, and
    // what they were made for: the entity, the placement of its block, and the revision of the document.
    private IReadOnlyList<Inference> _grips = [];
    private (Entity[] Entities, int Revision)? _grippedFor;

    /// <summary>
    /// The points of the box of the selection to take it by, while nothing is taken: its corners, the middles of its
    /// edges and of its faces, these on the plane of the face, along its normal.
    /// </summary>
    public IReadOnlyList<Inference> GripPoints => IsActive && Target is null ? [.. Grips()] : [];

    // Once taken, what is moved has no points to snap to: they would be where it was.
    protected override IEnumerable<Inference> Grips() => Target is null ? GripsFor(Selected) : [];

    // The entities selected that are of the block being edited, less those inside another, the one selected last last.
    private IReadOnlyList<Entity> Selected =>
        [.. Host.Entities.Targets.Select(path => Host.Context.Reach(path)).OfType<Entity>()];

    private IReadOnlyList<Inference> GripsFor(IReadOnlyList<Entity> entities)
    {
        if (entities.Count == 0)
        {
            return [];
        }
        int revision = Host.Session.Revision;
        if (_grippedFor is not { } made || made.Revision != revision ||
            !made.Entities.SequenceEqual(entities, ReferenceEqualityComparer.Instance))
        {
            _grips = GripsOf(entities);
            _grippedFor = ([.. entities], revision);
        }
        return _grips;
    }

    /// <summary>Whether a point is one of the middles of the edges of the box, which move along the axes only.</summary>
    protected bool IsEdgeGrip(Inference point)
    {
        ArgumentNullException.ThrowIfNull(point);
        return point.Kind == InferenceKind.Midpoint && GripsFor(Target is null ? Selected : Targets).Any(grip =>
            grip.Kind == InferenceKind.Midpoint && grip.Point.DistanceTo(point.Point) < 1e-9);
    }

    /// <summary>The point the selection was taken by: to move from, or to turn around; null before.</summary>
    public virtual Point3d? TakenAt => null;

    /// <summary>
    /// Takes the selection by a point, as a click there would; whether there is a selection to take.
    /// </summary>
    public virtual bool Grab(Inference grip) => false;

    /// <summary>
    /// What is under the pointer, but nothing where the target is, which moves with the pointer: the pointer would
    /// otherwise take points on it as it goes.
    /// </summary>
    protected ToolPick Clear(ToolPick pick)
    {
        ArgumentNullException.ThrowIfNull(pick);
        return pick.Path is { } path && Targets.Any(path.Contains)
            ? pick with { Path = null, Element = null, Point = default, Normal = default }
            : pick;
    }

    /// <summary>
    /// Shows the components taken transformed, by a transform of the block being edited, as they would be; null as they
    /// are.
    /// </summary>
    protected void ShowTransformed(Transform? transform)
    {
        var placements = new Dictionary<BlockReference, Transform>(ReferenceEqualityComparer.Instance);
        if (transform is not null)
        {
            foreach (BlockReference reference in Targets.OfType<BlockReference>())
            {
                placements[reference] = transform * reference.Transform;
            }
        }
        Host.PreviewPlacements(placements);
    }

    /// <summary>The entity taken, one of the block being edited, which the others taken go with; null before.</summary>
    protected Entity? Target { get; private set; }

    /// <summary>
    /// The entities taken: those selected, when the target is one of them, less those inside another; else the target
    /// alone. Empty before.
    /// </summary>
    protected IReadOnlyList<Entity> Targets { get; private set; } = [];

    /// <summary>The edges of the box of the entities taken, in the model space.</summary>
    protected IReadOnlyList<PreviewLine> Box { get; private set; } = [];

    /// <summary>Whether a copy is made, as Option was held at the last input.</summary>
    protected bool Copy { get; private set; }

    /// <summary>Notes whether Option is held.</summary>
    protected void Follow(ToolInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        Copy = input.Modifiers.HasFlag(ToolModifiers.Alt);
    }

    /// <summary>Takes the entity selected, or else the one under the pointer; reports when there is none.</summary>
    protected bool TakeTarget(ToolPick pick)
    {
        ArgumentNullException.ThrowIfNull(pick);
        // What is clicked is taken as a click selects it: the entity of the block being edited that holds it.
        IReadOnlyList<Entity>? path = Host.Entities.Primary ?? (pick.Path is [{ } picked, ..] ? [picked] : null);
        Target = path is null ? null : Host.Context.Reach(path);
        if (Target is null)
        {
            Host.Report($"Select an object, or click on one, to {Name.ToLowerInvariant()} it.");
            return false;
        }
        IReadOnlyList<Entity> selected = Selected;
        Targets = selected.Count > 1 && selected.Contains(Target) ? selected : [Target];
        Box = BoxOf(Targets);
        // A component turned, taken alone, is moved along its own axes too, as along those of the block being edited.
        ObjectAxes = Targets.Count == 1 && Target is BlockReference reference && AxesOf(reference.Transform) is var own &&
            own.Any(axis => !IsContextAxis(axis))
            ? own
            : null;
        Inference.ObjectAxes = ObjectAxes;
        return true;
    }

    /// <summary>The axes of the component taken, X, Y and Z in the model space, of unit length; null for none.</summary>
    protected IReadOnlyList<Vector3d>? ObjectAxes { get; private set; }

    /// <summary>Whether a direction is along one of the axes of the block being edited.</summary>
    protected static bool IsContextAxis(Vector3d direction)
    {
        Vector3d unit = direction.Normalized();
        return AxesOf(Transform.Identity).Any(axis => Math.Abs(Math.Abs(axis.Dot(unit)) - 1) < 1e-9);
    }

    private static Vector3d[] AxesOf(Transform frame) =>
    [
        frame.ApplyVector(Vector3d.UnitX).Normalized(), frame.ApplyVector(Vector3d.UnitY).Normalized(),
        frame.ApplyVector(Vector3d.UnitZ).Normalized(),
    ];

    protected void ReleaseTarget()
    {
        if (IsActive)
        {
            ShowTransformed(null);
        }
        Target = null;
        Targets = [];
        Box = [];
        ObjectAxes = null;
        Inference.ObjectAxes = null;
    }

    protected override void OnDeactivated()
    {
        ShowTransformed(null);
        base.OnDeactivated();
    }

    /// <summary>
    /// The corners of the box of entities of the block being edited, turned with one alone, the middles of its edges and
    /// of its faces.
    /// </summary>
    protected static List<Inference> GripsOf(IReadOnlyList<Entity> entities) =>
        [.. SelectionHandles.Of(entities, Transform.Identity).Grips];

    /// <summary>
    /// Transforms the entities taken, or copies of them, by a transform of the block being edited, as one command;
    /// reports why when it cannot. Whether it was done.
    /// </summary>
    protected bool Apply(Transform transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        if (Targets.Count == 0)
        {
            return false;
        }
        try
        {
            string name = Copy ? "Copy" : Name;
            IEditCommand[] commands = [.. Targets.Select(target => TransformCommands.Of(name, target, transform, Copy))];
            Host.Session.Execute(commands.Length == 1 ? commands[0] : new CompositeCommand(name, commands));
            return true;
        }
        catch (Exception exception) when (exception is GeometryKernelException or ArgumentException or EditRefusedException)
        {
            Host.Report($"The object could not be changed: {exception.Message}");
            return false;
        }
    }

    /// <summary>Lines transformed in the model space.</summary>
    protected static IEnumerable<PreviewLine> Transformed(IEnumerable<PreviewLine> lines, Transform transform) =>
        lines.Select(line => line with { Start = transform.Apply(line.Start), End = transform.Apply(line.End) });

    private static List<PreviewLine> BoxOf(IReadOnlyList<Entity> entities)
    {
        BoundingBox box = entities.Aggregate(BoundingBox.Empty, (all, entity) => all.Union(entity.GetBoundingBox()));
        if (box.IsEmpty)
        {
            return [];
        }
        Point3d Corner(int i) => new(
            (i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z);
        var lines = new List<PreviewLine>();
        for (int i = 0; i < 8; i++)
        {
            foreach (int bit in new[] { 1, 2, 4 })
            {
                if ((i & bit) == 0)
                {
                    lines.Add(new PreviewLine(Corner(i), Corner(i | bit)));
                }
            }
        }
        return lines;
    }
}
