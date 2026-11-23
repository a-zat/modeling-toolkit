using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModelingToolkit.Core.Editing;
using ModelingToolkit.Core.Editing.Tools;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.IO;
using ModelingToolkit.Core.Kernel;
using ModelingToolkit.Core.Meshes;
using ModelingToolkit.Core.Model;
using ModelingToolkit.Gui.Viewport;

namespace ModelingToolkit.Gui.ViewModels;

/// <summary>
/// Where the window works on a document: a root block, the model or another block of the document, shown in a 3D view
/// of its own, with what is selected there, the tools that edit it and what they show over the view, the outline and
/// the properties of what it holds, and the walk through it. The paths of the entities start from the root. The window keeps the document, its files and the settings, which it shares with its
/// workspaces, and the commands of its menus, which act on the active one.
/// </summary>
public sealed partial class WorkspaceViewModel : ObservableObject
{
    private readonly MainWindowViewModel _shell;

    /// <param name="kernel">The kernel the drawing tools work with; without one, only the selection tool is offered.</param>
    internal WorkspaceViewModel(MainWindowViewModel shell, IGeometryKernel? kernel)
    {
        _shell = shell;
        Properties.Edit = Edit;
        Properties.Animations = Animations;
        Properties.Refused = message => shell.StatusMessage = message;
        Properties.PlaceAnchor = PlaceAnchor;
        Properties.LookFrom = row => LookFrom(row.Anchor, row.Path);
        ModelTree.Edit = Edit;
        Layers.Edit = Edit;
        Layers.Select = path => ModelTree.SelectCommand.Execute(path);
        Properties.SelectedEntities = () =>
            [.. ModelTree.SelectedNodes.OfType<ModelNodeViewModel>().Select(node => node.Entity).OfType<Entity>()];
        ModelTree.SelectedNodes.CollectionChanged += (_, _) => ShowProperties(refresh: true);
        Pose = Animations.Pose;
        Animations.PropertyChanged += OnAnimationsChanged;
        Properties.Picker.ChooseImage = () => shell.FileDialogs?.OpenAsync(
            "Choose an image for the material", [new FileType("Images", [".png", ".jpg", ".jpeg", ".webp"])])
            ?? Task.FromResult<string?>(null);
        ModelTree.OpenCommand = OpenNodeCommand;
        ModelTree.NewBlock = node => shell.NewBlock(node.Block!, TrailTo(node.Path));
        _toolHost = new ToolHost(this);
        Tools = kernel is null
            ? [new ToolItemViewModel(new SelectTool(), "Icon.Select") { IsActive = true }, Interact()]
            :
            [
                new ToolItemViewModel(new SelectTool(kernel), "Icon.Select") { IsActive = true },
                Interact(),
                new ToolItemViewModel(new EraserTool(), "Icon.Eraser"),
                new ToolItemViewModel(new LineTool(kernel), "Icon.Line"),
                new ToolItemViewModel(new RectangleTool(kernel), "Icon.Rectangle"),
                new ToolItemViewModel(new CircleTool(kernel), "Icon.Circle"),
                new ToolItemViewModel(new ArcTool(kernel), "Icon.Arc"),
                new ToolItemViewModel(new PushPullTool(kernel), "Icon.PushPull"),
                new ToolItemViewModel(new OffsetTool(kernel), "Icon.Offset"),
                new ToolItemViewModel(new MoveTool(kernel), "Icon.Move"),
                new ToolItemViewModel(new RotateTool(kernel), "Icon.Rotate"),
                new ToolItemViewModel(new ScaleTool(kernel), "Icon.Scale"),
                new ToolItemViewModel(new PaintTool(), "Icon.Paint"),
                new ToolItemViewModel(new TapeTool(kernel), "Icon.Tape"),
                new ToolItemViewModel(new SimplifyTool(OpenSimplify), "Icon.Simplify"),
            ];
        ActiveTool.HintChanged += OnToolHintChanged;
        ActiveTool.MeasurementChanged += OnToolMeasurementChanged;
        if (PaintTool is { } paint)
        {
            PaintPicker.Chosen = material => paint.Material = material;
            paint.MaterialChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(PaintName));
                OnPropertyChanged(nameof(PaintBrush));
            };
        }
        ModelTree.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ModelTreeViewModel.SelectedNode))
            {
                // A node and elements are not selected together.
                if (ModelTree.SelectedNode is not null)
                {
                    Elements?.Clear();
                }
                SelectedInView = _selectingInView && ModelTree.SelectedNode is not null;
                ShowProperties();
                Animations.Filter(ModelTree.SelectedNode?.Path);
                EditingChanged?.Invoke(this, EventArgs.Empty);
                OnPropertyChanged(nameof(EmphasizedPath));
                ShowOverlay();
            }
        };
        _rendered = shell.IsRendered;
        shell.PropertyChanged += OnShellChanged;
    }

    /// <summary>
    /// Raised when what can be cut, copied, pasted, deleted, undone or saved may have changed: the selection, the edits.
    /// </summary>
    public event EventHandler? EditingChanged;

    /// <summary>Runs the commands that change the document of the workspace, and undoes them; null without a document.</summary>
    public EditSession? Session { get; private set; }

    /// <summary>The document the workspace shows; null before one is open.</summary>
    [ObservableProperty]
    public partial Document? Document { get; private set; }

    /// <summary>The block the workspace shows and edits, with what it holds; null before a document is open.</summary>
    [ObservableProperty]
    public partial Block? Root { get; private set; }

    /// <summary>The animations of the document, which play in every workspace.</summary>
    private AnimationsViewModel Animations => _shell.Animations;

    /// <summary>
    /// Runs a command on the document; a command that refuses its change reports why in the status bar. Nothing is
    /// changed while a file is being opened or saved, which reads the document on another thread.
    /// </summary>
    public bool Edit(IEditCommand command)
    {
        if (Session is null || _shell.IsBusy)
        {
            return false;
        }

        try
        {
            Session.Execute(command);
            return true;
        }
        catch (EditRefusedException exception)
        {
            _shell.StatusMessage = exception.Message;
            return false;
        }
    }

    /// <summary>
    /// Shows a block of a document edited through a session, its model or another, with nothing selected and the walk
    /// stopped; the active tool starts again on it.
    /// </summary>
    /// <param name="statistics">What the document holds, which the properties of the root show.</param>
    /// <exception cref="ArgumentException">The block is not the model or one of the blocks of the document.</exception>
    public void Show(EditSession session, Block root, DocumentStatistics statistics)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(root);
        Document document = session.Document;
        if (root.Document != document)
        {
            throw new ArgumentException("The root is not a block of the document.", nameof(root));
        }
        Detach();
        Session = session;
        if (PaintTool is { } paint)
        {
            paint.Material = null; // a material of the document closed
        }
        // Before the properties, which show the elements that remain after a change.
        Elements = new ElementSelection(document, root);
        Elements.Changed += OnElementsChanged;
        SelectedElements = [];
        Context = new EditContext(document, root);
        Context.Removed += OnRootRemoved;
        ShowOverlay();
        // The tool starts again on the new document.
        ActiveTool.Deactivate();
        if (IsActive && !_shell.IsRendered)
        {
            ActiveTool.Activate(_toolHost);
        }
        OnPropertyChanged(nameof(ToolHint));
        OnToolMeasurementChanged(this, EventArgs.Empty);

        IsWalking = false; // the view turns to the new document
        IsPlacingWalk = false;
        Properties.Know(document, root, statistics);
        Properties.IsOfBlock = Draft is not null || !ReferenceEquals(root, document.Root);
        _viewPoints = null;
        // The changes of the document are those that subscribed before, the model tree first, already know.
        ModelTree.Show(root);
        Layers.Show(root);
        document.Changed += OnDocumentEdited;
        session.Changed += OnSessionChanged;
        ShowProperties(); // of the model, nothing being selected
        Document = document;
        Root = root;
        OnPropertyChanged(nameof(Title));
        UpdateBeacons();
    }

    /// <summary>The name of the root, which its tab shows, with a "*" after it when its draft has changes not saved.</summary>
    public string Title => (Root?.Name ?? string.Empty) + (Draft is { IsModified: true } ? "*" : string.Empty);

    /// <summary>Whether the tab can be closed: that of a block, not that of the model, which stays.</summary>
    public bool CanClose => Draft is not null || Root is not null && !ReferenceEquals(Root, Document?.Root);

    /// <summary>
    /// The copy of the block that the workspace edits, saved into the document with Save Block; null when it edits the
    /// document itself, as the model does, and a block does when its edits apply at once.
    /// </summary>
    public BlockDraft? Draft { get; private set; }

    /// <summary>The block of the document the workspace is of: that of its draft, or its root.</summary>
    public Block? Block => Draft is { } draft ? draft.Original : Root;

    /// <summary>The document the block of the workspace is in, which its edits, or the saving of its draft, change.</summary>
    public Document? Source => Draft?.Document ?? Document;

    /// <summary>Shows the copy of a block, edited apart until it is saved; the draft shown before is dropped.</summary>
    public void Show(BlockDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        DropDraft();
        Draft = draft;
        draft.OriginalRemoved += OnRootRemoved;
        Show(draft.Session, draft.Copy.Root, DocumentStatistics.Of(draft.Copy));
        OnPropertyChanged(nameof(Draft));
        OnPropertyChanged(nameof(CanClose));
    }

    private void DropDraft()
    {
        if (Draft is { } draft)
        {
            draft.OriginalRemoved -= OnRootRemoved;
            draft.Dispose();
            Draft = null;
        }
    }

    /// <summary>The window, whose settings the 3D view of the workspace follows.</summary>
    public MainWindowViewModel Shell => _shell;

    /// <summary>Whether the workspace is the one the window shows, whose tool takes the input of its 3D view.</summary>
    [ObservableProperty]
    public partial bool IsActive { get; internal set; }

    // The tool of a workspace left stops, what it was doing dropped as by Escape, and starts again when it is shown.
    partial void OnIsActiveChanged(bool value)
    {
        if (!value)
        {
            ActiveTool.Deactivate();
            IsPlacingWalk = false;
            IsWalking = false; // its view lets its viewer go
        }
        else if (Session is not null && !_shell.IsRendered && !ActiveTool.IsActive)
        {
            ActiveTool.Activate(_toolHost);
        }
        OnPropertyChanged(nameof(ToolHint));
        OnToolMeasurementChanged(this, EventArgs.Empty);
    }

    /// <summary>Stops following the document, its session and the window: the workspace is closed.</summary>
    internal void Close()
    {
        IsActive = false;
        Detach();
        Session = null;
        Context = null;
        Elements = null;
        ModelTree.Show(null);
        Layers.Show(null);
        Animations.PropertyChanged -= OnAnimationsChanged;
        _shell.PropertyChanged -= OnShellChanged;
        DropDraft();
    }

    // From the document shown before.
    private void Detach()
    {
        if (Session is not null)
        {
            Session.Changed -= OnSessionChanged;
        }
        if (Document is not null)
        {
            Document.Changed -= OnDocumentEdited;
        }
        if (Elements is not null)
        {
            Elements.Changed -= OnElementsChanged;
            Elements.Dispose();
        }
        if (Context is not null)
        {
            Context.Removed -= OnRootRemoved;
            Context.Dispose();
        }
    }

    private void OnAnimationsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AnimationsViewModel.Pose))
        {
            UpdatePose();
            UpdateBeacons();
        }
    }

    private void OnDocumentEdited(object? sender, DocumentChange change)
    {
        if (change is PropertyChanged { Target: Block renamed } && ReferenceEquals(renamed, Root))
        {
            OnPropertyChanged(nameof(Title));
        }
        ShowProperties(refresh: true);
        ShowOverlay(); // the box of the selection, moved
        _viewPoints = null;
        UpdateBeacons();
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        ShowOverlay();
        OnPropertyChanged(nameof(Title)); // with the "*" of a draft changed
        EditingChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Frames the whole model in the 3D view.</summary>
    public void FitAll() => Camera?.FitAll();

    /// <summary>Turns the 3D view to look from a side, or from a corner.</summary>
    public void ShowView(StandardView view) => Camera?.ShowView(view);

    public ModelTreeViewModel ModelTree { get; } = new();

    public PropertiesViewModel Properties { get; } = new();

    /// <summary>The outline by layer, shown in place of the outline of the structure.</summary>
    public LayersViewModel Layers { get; } = new();

    /// <summary>Whether the outline shows the layers rather than the structure of the model.</summary>
    [ObservableProperty]
    public partial bool ShowsLayers { get; set; }

    partial void OnShowsLayersChanged(bool value) => Layers.IsShown = value;

    [RelayCommand]
    private void ShowStructure() => ShowsLayers = false;

    [RelayCommand]
    private void ShowLayers() => ShowsLayers = true;

    private PaintTool? PaintTool => Tools.Select(item => item.Tool).OfType<PaintTool>().FirstOrDefault();

    /// <summary>Whether the select tool is active, with which a drag holding Command selects in a window.</summary>
    public bool IsSelecting => ActiveTool is SelectTool;

    /// <summary>
    /// Selects the faces and edges of a window, and its components and meshes, in place of the selection or after it.
    /// </summary>
    [RelayCommand]
    private void WindowSelect(WindowSelection selection)
    {
        if (Elements is null || _shell.IsBusy)
        {
            return;
        }
        _selectingInView = true;
        try
        {
            ModelTree.SelectAll([.. selection.Entities.Select(entity => (IReadOnlyList<Entity>)[entity])], selection.Add);
        }
        finally
        {
            _selectingInView = false;
        }
        // After the nodes, whose selection clears the elements.
        Elements.Select(selection.Elements, selection.Add);
    }

    /// <summary>Whether the paint tool is active, which shows its material in the status bar.</summary>
    public bool IsPainting => ActiveTool is PaintTool;

    /// <summary>The choice of the material of the paint tool.</summary>
    public MaterialPickerViewModel PaintPicker { get; } = new();

    public string PaintName => PaintTool?.Material?.Name ?? "Default";

    public Avalonia.Media.IBrush PaintBrush => MaterialSwatch.BrushOf(PaintTool?.Material);

    [RelayCommand]
    private void OpenPaintPicker() => PaintPicker.Open(Document);

    /// <summary>The faces, edges and vertices selected in the open document; null without a document.</summary>
    public ElementSelection? Elements { get; private set; }

    /// <summary>The elements of <see cref="Elements"/>, which the 3D view highlights.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownElements))]
    public partial IReadOnlyList<ElementReference> SelectedElements { get; private set; } = [];

    /// <summary>The elements that the 3D view highlights: those selected, but in the rendered display mode.</summary>
    public IReadOnlyList<ElementReference> ShownElements => IsLookOnly ? [] : SelectedElements;

    /// <summary>Where the edits happen: the model, or the block of a reference entered; null without a document.</summary>
    public EditContext? Context { get; private set; }

    /// <summary>Whether a block is being edited rather than the model.</summary>
    /// <summary>
    /// The entities that the 3D view shows in front of the rest, which it fades: the node selected in the outline; null
    /// for none.
    /// </summary>
    public IReadOnlyList<Entity>? EmphasizedPath => IsLookOnly || FramedByBox ? null : ModelTree.SelectedNode?.Path;

    // Whether the node selected in the 3D view is a component, which it frames by its box and handles; a
    // mesh or a shape that was picked is shown in front of the rest instead, as one selected in the outline is.
    private bool FramedByBox => SelectedInView &&
        (ModelTree.SelectedNode is { Entity: BlockReference } || ActiveTool is SelectTool { IsPlacing: true });

    /// <summary>
    /// Whether the selected node was picked in the 3D view, which frames it by its box, rather than in the outline, which
    /// shows it in front of the rest.
    /// </summary>
    public bool SelectedInView { get; private set; }

    private bool _selectingInView;

    /// <summary>
    /// The menu of a right click in the 3D view, for what is under the pointer: what is clicked in the block being
    /// edited is selected first, as the select tool would, and the menu offers what can be done with it; over nothing,
    /// what can be done with the view.
    /// </summary>
    public IReadOnlyList<ContextAction> ContextActions(ViewportPick pick)
    {
        ArgumentNullException.ThrowIfNull(pick);
        var actions = new List<ContextAction>();
        if (Session is null || _shell.IsBusy)
        {
            return actions;
        }
        bool editable = IsEditable;
        if (pick.Path is [{ } entity, ..] path && editable)
        {
            IReadOnlyList<Entity> target = [entity];
            _selectingInView = true;
            try
            {
                ModelTree.SelectCommand.Execute(target);
            }
            finally
            {
                _selectingInView = false;
            }
            SelectedInView = ModelTree.SelectedNode is not null;
            ShowOverlay();
            if (entity is BlockReference && ModelTree.SelectedNode is { } node)
            {
                actions.Add(new("Open block", OpenNodeCommand, node));
            }
            if (Animations.CanToggleAt(path, pick.Point))
            {
                actions.Add(new("Interact", ToggleAtCommand, path));
            }
            actions.Add(ContextAction.Separator);
            foreach (ToolItemViewModel tool in Tools.Where(item => item.Tool is MoveTool or RotateTool or ScaleTool))
            {
                actions.Add(new(tool.Name, ActivateToolCommand, tool));
            }
            if (SimplifiedComponent.MeshesOf(entity).Count > 0)
            {
                actions.Add(new("Simplify…", SimplifyAtCommand, target));
            }
            actions.Add(ContextAction.Separator);
            actions.Add(new("Hide", ModelTree.ToggleVisibleCommand, ModelTree.SelectedNode));
            actions.Add(new("Copy", _shell.CopyCommand, Gesture: "⌘C"));
            actions.Add(new("Cut", _shell.CutCommand, Gesture: "⌘X"));
            actions.Add(new("Delete", _shell.DeleteCommand, Gesture: "⌫"));
            actions.Add(ContextAction.Separator);
        }
        else if (pick.Path is { Count: > 0 } walked && Animations.CanToggleAt(walked, pick.Point))
        {
            actions.Add(new("Interact", ToggleAtCommand, walked));
            actions.Add(ContextAction.Separator);
        }
        if (editable && _shell.CanPaste)
        {
            actions.Add(new("Paste", _shell.PasteCommand, Gesture: "⌘V"));
        }
        actions.Add(new("Fit all", _shell.FitAllCommand));
        if (editable)
        {
            actions.Add(new("Import…", _shell.ImportCommand, Gesture: "⇧⌘I"));
        }
        // No separator first, last, or twice.
        var tidy = new List<ContextAction>();
        foreach (ContextAction action in actions)
        {
            if (!action.IsSeparator || tidy.Count > 0 && !tidy[^1].IsSeparator)
            {
                tidy.Add(action);
            }
        }
        if (tidy.Count > 0 && tidy[^1].IsSeparator)
        {
            tidy.RemoveAt(tidy.Count - 1);
        }
        return tidy;
    }

    [RelayCommand]
    private void ToggleAt(IReadOnlyList<Entity>? path) => Animations.ToggleAt(path);

    /// <summary>Of the eyes above the point clicked, for a point of view added there: those of a person sitting.</summary>
    internal const double SeatedEyeHeight = 750;

    /// <summary>An anchor to add to the component at the end of a path, at a point of the model clicked on it.</summary>
    public sealed record AnchorRequest(IReadOnlyList<Entity> Target, Point3d Point, AnchorKind Kind);

    // The transform of a reference as the 3D view shows it: moved by the animations, or as in the document.
    private Transform Shown(BlockReference reference) =>
        Animations.Pose.TryGetValue(reference, out Transform? posed) ? posed : reference.Transform;

    // From the coordinates of the block of the reference at the end of a path to those of the model, as shown.
    private Transform PlacementOf(IEnumerable<Entity> path) =>
        path.OfType<BlockReference>().Aggregate(Transform.Identity, (all, reference) => all * Shown(reference));

    // An anchor in the block of the component, at the point clicked, facing the way the camera looks at it, the Z axis
    // up; a point of view at the height of the eyes of a person sitting there.
    [RelayCommand]
    private void AddAnchor(AnchorRequest request)
    {
        if (request.Target is not [.., BlockReference component])
        {
            return;
        }
        Transform toBlock = PlacementOf(request.Target).Inverse();
        bool view = request.Kind == AnchorKind.PointOfView;
        Point3d at = view ? request.Point + new Vector3d(0, 0, SeatedEyeHeight) : request.Point;
        Vector3d look = ViewEye is { } eye ? request.Point - eye : Vector3d.UnitX;
        look = new Vector3d(look.X, look.Y, 0);
        look = look.Length < 1e-9 ? Vector3d.UnitX : look.Normalized();
        Vector3d x = toBlock.ApplyVector(look).Normalized();
        Vector3d z = toBlock.ApplyVector(Vector3d.UnitZ);
        z = (z - x * z.Dot(x)).Normalized();
        Vector3d y = z.Cross(x);
        Point3d o = toBlock.Apply(at);
        var placement = new Transform(x.X, y.X, z.X, o.X, x.Y, y.Y, z.Y, o.Y, x.Z, y.Z, z.Z, o.Z);
        int count = component.Block.Entities.OfType<AnchorEntity>().Count(anchor => anchor.Kind == request.Kind);
        string name = (view ? "Point of view" : "Anchor") + (count > 0 ? $" {count + 1}" : string.Empty);
        if (Edit(new AddEntityCommand(view ? "Add point of view" : "Add anchor", component.Block,
                new AnchorEntity(placement, request.Kind) { Name = name })))
        {
            _shell.StatusMessage = view
                ? $"{name} added to {component.Name ?? component.Block.Name}: click it while walking to look from there."
                : $"{name} added to {component.Name ?? component.Block.Name}.";
        }
    }

    // The anchor or point of view to add by the next click in the 3D view, on the component at the end of the path.
    private (AnchorKind Kind, IReadOnlyList<Entity> Target)? _placingAnchor;

    /// <summary>Whether the next click in the 3D view places an anchor or a point of view on the component selected.</summary>
    public bool IsPlacingAnchor => _placingAnchor is not null;

    // Begins to place an anchor or a point of view on the component selected; Escape cancels.
    private void PlaceAnchor(AnchorKind kind)
    {
        if (ModelTree.SelectedNode is not { Entity: BlockReference, Path: { } path } || !IsEditable)
        {
            return;
        }
        _placingAnchor = (kind, path);
        _shell.StatusMessage = PlacingHint(_placingAnchor.Value);
    }

    private static string PlacingHint((AnchorKind Kind, IReadOnlyList<Entity> Target) placing)
    {
        string name = placing.Target[^1] is BlockReference component ? component.Name ?? component.Block.Name : "the component";
        return placing.Kind == AnchorKind.PointOfView
            ? $"Click on {name} where to look from: the eyes are above the point clicked. Escape cancels."
            : $"Click on {name} where to put the anchor. Escape cancels.";
    }

    // Looks from a point of view of a component, walking: from where the walk is, or from below it.
    private void LookFrom(AnchorEntity anchor, IReadOnlyList<Entity> path)
    {
        BlockReference[] chain = [.. path.OfType<BlockReference>()];
        if (!IsWalking)
        {
            Point3d eye = PlacementOf(chain).Apply(anchor.Point);
            double floor = Document?.GetBoundingBox() is { IsEmpty: false } box ? box.Min.Z : 0;
            StartWalkAt(new Point3d(eye.X, eye.Y, floor));
        }
        SitAt((anchor, chain));
    }

    private static readonly Avalonia.Media.Color AnchorColor = Avalonia.Media.Color.FromRgb(0xE8, 0x8A, 0x1A);

    // The anchors of the component selected, at any depth, where the 3D view shows them: rings for those to attach to,
    // crosses for the points of view.
    private IEnumerable<OverlayMarker> AnchorMarkers()
    {
        if (IsLookOnly || ModelTree.SelectedNode is not { Entity: BlockReference selected, Path: { } path })
        {
            yield break;
        }
        var pending = new Stack<(Block Block, Transform Placement, int Depth)>();
        pending.Push((selected.Block, PlacementOf(path), 0));
        while (pending.Count > 0)
        {
            (Block block, Transform placement, int depth) = pending.Pop();
            foreach (Entity entity in block.Entities)
            {
                if (entity is AnchorEntity anchor)
                {
                    yield return new OverlayMarker(placement.Apply(anchor.Point), AnchorColor,
                        anchor.Kind == AnchorKind.PointOfView ? MarkerShape.Plus : MarkerShape.Circle);
                }
                else if (entity is BlockReference reference && depth < 16)
                {
                    pending.Push((reference.Block, placement * Shown(reference), depth + 1));
                }
            }
        }
    }

    [RelayCommand]
    private void SimplifyAt(IReadOnlyList<Entity>? path)
    {
        if (path is { Count: > 0 })
        {
            OpenSimplify(path);
        }
    }

    // Opens the simplification of the component or the mesh at the end of a path.
    private void OpenSimplify(IReadOnlyList<Entity> path)
    {
        if (_shell.ShowSimplify is not { } show || path.Count == 0 || _shell.IsBusy)
        {
            return;
        }
        Entity entity = path[^1];
        if (SimplifiedComponent.MeshesOf(entity).Count == 0)
        {
            _shell.StatusMessage = "It has no meshes to simplify.";
            return;
        }
        string name = entity.Name ?? (entity as BlockReference)?.Block.Name ?? (entity as MeshEntity)?.Material?.Name ?? "the mesh";
        _ = show(new SimplifyViewModel(entity, name, Edit));
    }

    // The tool that opens and closes what is clicked, as the rendered view and the walk do.
    private ToolItemViewModel Interact() =>
        new(new InteractTool((path, point) => Animations.CanToggleAt(path, point), (path, point) => Animations.ToggleAt(path, point)), "Icon.Interact");

    /// <summary>The tools of the tool column.</summary>
    public IReadOnlyList<ToolItemViewModel> Tools { get; }

    /// <summary>The tool that the input of the 3D view goes to; it works once a document is open.</summary>
    public Tool ActiveTool => Tools.Single(item => item.IsActive).Tool;

    /// <summary>What the active tool expects next.</summary>
    public string ToolHint => ActiveTool.IsActive && CanUse(ActiveTool) ? ActiveTool.Hint : string.Empty;

    /// <summary>Whether a tool takes the input of the 3D view now: any while the model is edited, some while walking.</summary>
    public bool CanUse(Tool tool) => IsEditable || IsWalking && !_shell.IsRendered && tool.WorksWhileWalking;

    /// <summary>Whether a drag in the 3D view goes to the active tool rather than turning the view.</summary>
    public bool ToolTakesDrags => ActiveTool.TakesDrags && CanUse(ActiveTool);

    // Which tools can be chosen, as the walk and the display mode allow.
    private void UpdateAvailability()
    {
        foreach (ToolItemViewModel item in Tools)
        {
            item.IsAvailable = CanUse(item.Tool);
        }
        OnPropertyChanged(nameof(ToolTakesDrags));
        OnPropertyChanged(nameof(ToolHint));
    }

    /// <summary>
    /// Passes from the move tool to the rotate tool or back, the point the selection was taken by kept, to turn around
    /// or move from; whether the active tool was one of them.
    /// </summary>
    public bool SwitchMoveRotate()
    {
        if (!IsEditable || _shell.IsBusy || ActiveTool is not TransformTool { IsActive: true } from || from is not (MoveTool or RotateTool) ||
            Tools.FirstOrDefault(item => item.Tool is MoveTool or RotateTool && item.Tool.GetType() != from.GetType())
                is not { } other)
        {
            return false;
        }
        Point3d? taken = from.TakenAt;
        ActivateTool(other);
        if (taken is { } point)
        {
            ((TransformTool)other.Tool).Grab(new Inference(InferenceKind.Endpoint, point));
        }
        ShowOverlay();
        return true;
    }

    [RelayCommand]
    private void ActivateTool(ToolItemViewModel item)
    {
        Tool previous = ActiveTool;
        if (ReferenceEquals(item.Tool, previous) || !CanUse(item.Tool))
        {
            return;
        }

        previous.Deactivate();
        previous.HintChanged -= OnToolHintChanged;
        previous.MeasurementChanged -= OnToolMeasurementChanged;
        foreach (ToolItemViewModel tool in Tools)
        {
            tool.IsActive = ReferenceEquals(tool, item);
        }
        item.Tool.HintChanged += OnToolHintChanged;
        item.Tool.MeasurementChanged += OnToolMeasurementChanged;
        if (Session is not null && IsActive)
        {
            item.Tool.Activate(_toolHost);
        }
        OnPropertyChanged(nameof(ActiveTool));
        OnPropertyChanged(nameof(IsPainting));
        OnPropertyChanged(nameof(IsSelecting));
        OnPropertyChanged(nameof(ToolTakesDrags));
        OnPropertyChanged(nameof(ToolHint));
        OnToolMeasurementChanged(this, EventArgs.Empty);
        ShowOverlay();
    }

    private void OnToolHintChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(ToolHint));

    private void OnToolMeasurementChanged(object? sender, EventArgs e)
    {
        Measurement = ActiveTool.IsActive ? ActiveTool.Measurement ?? string.Empty : string.Empty;
        MeasurementName = ActiveTool.MeasurementName.ToUpperInvariant();
        OnPropertyChanged(nameof(HasMeasurement));
    }

    /// <summary>
    /// The measure of what the active tool is doing, such as the length of the line being drawn, which a value typed in
    /// its place changes: see <see cref="TypeMeasurementCommand"/>.
    /// </summary>
    [ObservableProperty]
    public partial string Measurement { get; set; } = string.Empty;

    /// <summary>What the measure is, as the label of the field shows it: "LENGTH", "RADIUS".</summary>
    [ObservableProperty]
    public partial string MeasurementName { get; private set; } = "LENGTH";

    /// <summary>Whether the active tool takes typed values now.</summary>
    public bool HasMeasurement => ActiveTool.IsActive && ActiveTool.Measurement is not null;

    /// <summary>Gives the active tool a value typed in the measurement field, such as the length of a line.</summary>
    [RelayCommand]
    private void TypeMeasurement(string? text)
    {
        if (ActiveTool.IsActive && !_shell.IsBusy && CanUse(ActiveTool) && !ActiveTool.TypeMeasurement(text ?? string.Empty))
        {
            _shell.StatusMessage = $"\"{text}\" is not a measure that the {ActiveTool.Name.ToLowerInvariant()} tool takes now.";
            OnToolMeasurementChanged(this, EventArgs.Empty); // shows the measure again
        }
    }

    /// <summary>What the active tool shows over the 3D view.</summary>
    [ObservableProperty]
    public partial ViewOverlay Overlay { get; private set; } = ViewOverlay.Empty;

    /// <summary>Passes a key of the 3D view, such as an arrow that locks an axis, to the active tool.</summary>
    public void PressToolKey(ToolKey key)
    {
        if (ActiveTool.IsActive && !_shell.IsBusy && CanUse(ActiveTool))
        {
            ActiveTool.Key(key, ToolModifiers.None);
        }
    }

    /// <summary>Passes an input of the pointer in the 3D view to the active tool.</summary>
    [RelayCommand]
    private void ViewInput(ViewportPick input)
    {
        if (_placingAnchor is { } placing)
        {
            if (input.Kind == ViewportInputKind.Click)
            {
                // On the component it is for, where it was clicked.
                if (input.Path is { } path && path.Count > placing.Target.Count &&
                    path.Take(placing.Target.Count).SequenceEqual(placing.Target))
                {
                    _placingAnchor = null;
                    AddAnchor(new AnchorRequest(placing.Target, input.Point, placing.Kind));
                }
                else
                {
                    _shell.StatusMessage = PlacingHint(placing);
                }
            }
            return;
        }
        if (IsPlacingWalk)
        {
            if (input.Kind == ViewportInputKind.Click && input.Path is not null)
            {
                // On a wall, stands on the floor of the model; on a surface facing up, on it.
                double floor = Document?.GetBoundingBox() is { IsEmpty: false } box ? box.Min.Z : 0;
                // The face as seen from where the click was made, whichever way its triangle is wound.
                System.Numerics.Vector3 normal = input.Ray is { } ray &&
                    input.Normal.X * ray.Direction.X + input.Normal.Y * ray.Direction.Y + input.Normal.Z * ray.Direction.Z > 0
                    ? -input.Normal : input.Normal;
                StartWalkAt(normal.Z > 0.5f ? input.Point : BeforeWall(input.Point, normal, floor));
            }
            return;
        }
        // While walking, a click uses what is clicked, unless the tool works while walking.
        if ((IsWalking || _shell.IsRendered) && !(IsWalking && CanUse(ActiveTool)))
        {
            if (input.Kind != ViewportInputKind.Click || _shell.IsBusy)
            {
                return;
            }
            // Sitting, a click on the seat stands up; what opens and closes still does.
            if (Seat is not null && PointOfViewAt(input.Path, input.Point) is { } same && same.Anchor == _seatAnchor)
            {
                Seat = null;
            }
            else if (Animations.ToggleAt(input.Path, input.Point))
            {
                UpdateBeacons(); // what was opened is no longer marked
            }
            else if (IsWalking && PointOfViewAt(input.Path, input.Point) is { } view)
            {
                SitAt(view);
            }
            else if (Seat is not null)
            {
                Seat = null; // a click on nothing stands up, back where the walk was
            }
            else
            {
                _shell.StatusMessage = input.Path is null ? string.Empty : "Nothing there to interact with.";
            }
            return;
        }
        Tool tool = ActiveTool;
        if (!tool.IsActive || _shell.IsBusy)
        {
            return;
        }

        var toolInput = new ToolInput(
            new ToolPick(input.Path, input.Element, input.Point, new Vector3d(input.Normal.X, input.Normal.Y, input.Normal.Z),
                input.Ray),
            ToToolModifiers(input.Modifiers), input.ClickCount,
            input.Handle is SelectTool.SelectionBody ? SelectTool.SelectionBody
                : input.Handle is { } point && point >= 0 && point < _handleIndices.Length ? _handleIndices[point] : null);
        switch (input.Kind)
        {
            case ViewportInputKind.Hover:
                tool.Hover(toolInput);
                // The handles of the face pointed at.
                if (tool is SelectTool { Face: var face } && face != _shownFace)
                {
                    ShowOverlay();
                }
                break;
            case ViewportInputKind.Press:
                tool.Press(toolInput);
                break;
            case ViewportInputKind.Drag:
                tool.Drag(toolInput);
                break;
            case ViewportInputKind.Release:
                tool.Release(toolInput);
                break;
            default:
                tool.Click(toolInput);
                break;
        }
    }

    /// <summary>
    /// Escape stops what is being placed or walked; otherwise it drops what the active tool is doing, keeping the tool,
    /// or, when it is doing nothing, goes back to the select tool, whose Escape clears the selection.
    /// </summary>
    public void Escape()
    {
        if (_placingAnchor is not null)
        {
            _placingAnchor = null;
            _shell.StatusMessage = string.Empty;
            return;
        }
        // While walking, a tool that works then drops what it was doing first.
        if (IsWalking && ActiveTool is { IsActive: true, WorksWhileWalking: true } measuring &&
            measuring.Key(ToolKey.Escape, ToolModifiers.None))
        {
            return;
        }
        if (Seat is not null)
        {
            Seat = null;
            return;
        }
        if (IsWalking || IsPlacingWalk)
        {
            IsWalking = false;
            IsPlacingWalk = false;
            _shell.StatusMessage = string.Empty;
            return;
        }
        if (ActiveTool is { IsActive: true } tool && tool.Key(ToolKey.Escape, ToolModifiers.None))
        {
            return; // what the tool was doing is dropped; the tool stays
        }
        // What is shown in front of the rest, selected in the outline, goes back among it, still selected.
        if (ModelTree.SelectedNode is not null && !SelectedInView && !_shell.IsRendered)
        {
            SelectedInView = true;
            OnPropertyChanged(nameof(EmphasizedPath));
            ShowOverlay();
            return;
        }
        // A tool with nothing to drop gives way to the select tool.
        if (ActiveTool is not SelectTool && IsEditable && Tools.FirstOrDefault(item => item.Tool is SelectTool) is { } select)
        {
            ActivateTool(select);
        }
    }

    private static ToolModifiers ToToolModifiers(KeyModifiers modifiers) =>
        (modifiers.HasFlag(KeyModifiers.Shift) ? ToolModifiers.Shift : ToolModifiers.None) |
        (modifiers.HasFlag(KeyModifiers.Control) ? ToolModifiers.Control : ToolModifiers.None) |
        (modifiers.HasFlag(KeyModifiers.Alt) ? ToolModifiers.Alt : ToolModifiers.None) |
        (modifiers.HasFlag(KeyModifiers.Meta) ? ToolModifiers.Meta : ToolModifiers.None);

    private readonly ToolHost _toolHost;

    // What the tools work on: the open document, and the selection, whose entity is the node of the model tree.
    private sealed class ToolHost(WorkspaceViewModel owner) : IToolHost
    {
        public EditSession Session => owner.Session!;

        public EditContext Context => owner.Context!;

        public ElementSelection Elements => owner.Elements!;

        public IReadOnlyList<Entity>? SelectedEntity => owner.ModelTree.SelectedNode?.Path;

        // Selected in the 3D view: framed by its box, the rest as it is.
        public void SelectEntity(IReadOnlyList<Entity>? path)
        {
            owner._selectingInView = true;
            try
            {
                owner.ModelTree.SelectCommand.Execute(path);
            }
            finally
            {
                owner._selectingInView = false;
            }
        }

        public SnapKinds Snaps => owner._shell.Snaps;

        public void ToggleEntity(IReadOnlyList<Entity> path)
        {
            owner._selectingInView = true;
            try
            {
                owner.ModelTree.Toggle(path);
            }
            finally
            {
                owner._selectingInView = false;
            }
        }

        public void ShowPreview(ToolPreview preview)
        {
            owner._preview = preview;
            owner.ShowOverlay();
        }

        public void PreviewPlacement(BlockReference reference, Transform? transform)
        {
            owner._toolPose = transform is null ? null : (reference, transform);
            owner.UpdatePose();
        }

        public void Report(string message) => owner._shell.StatusMessage = message;

        public void Open(BlockReference reference) => owner._shell.Open(reference.Block, owner.TrailTo([reference]));
    }

    private (BlockReference Reference, Transform Transform)? _toolPose; // as a tool shows it while moving it

    /// <summary>
    /// The block references the 3D view shows placed otherwise than by their transformation: as the animations play,
    /// and as a tool moves them.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyDictionary<BlockReference, Transform>? Pose { get; private set; }

    /// <summary>The reference a tool moves with the pointer, which the pointer looks through; null for none.</summary>
    [ObservableProperty]
    public partial BlockReference? MovingReference { get; private set; }

    private void UpdatePose()
    {
        MovingReference = _toolPose?.Reference;
        if (_toolPose is not { } moved)
        {
            Pose = Animations.Pose;
            return;
        }
        var pose = new Dictionary<BlockReference, Transform>(Animations.Pose, ReferenceEqualityComparer.Instance)
        {
            [moved.Reference] = moved.Transform,
        };
        Pose = pose;
    }

    /// <summary>Opens the block of the component of a node of the outline, in a workspace of its own.</summary>
    [RelayCommand]
    private void OpenNode(ModelNodeViewModel? node)
    {
        if (node?.Entity is BlockReference reference && !_shell.IsBusy)
        {
            _shell.Open(reference.Block, TrailTo(node.Path));
        }
    }

    /// <summary>Where the workspace was opened from, by name, for the label of its tab: "Model › Room › Table".</summary>
    public string Trail { get; internal set; } = string.Empty;

    // The trail of a workspace opened from this one, on the component at the end of a path from its root.
    private string TrailTo(IEnumerable<Entity> path) => string.Join(" › ", path.OfType<BlockReference>()
        .Select(reference => reference.Name ?? reference.Block.Name).Prepend(Trail.Length > 0 ? Trail : Title));

    /// <summary>
    /// Raised when the block is taken away from its document, as by the undo of what added it: the root, or the block
    /// a draft is of.
    /// </summary>
    public event EventHandler? RootRemoved;

    private void OnRootRemoved(object? sender, EventArgs e) => RootRemoved?.Invoke(this, EventArgs.Empty);

    private void OnElementsChanged(object? sender, EventArgs e)
    {
        SelectedElements = Elements!.Elements;
        ShowProperties();
        EditingChanged?.Invoke(this, EventArgs.Empty);
    }

    // The elements selected, or else the node, or else the model.
    private void ShowProperties(bool refresh = false)
    {
        if (SelectedElements.Count > 0)
        {
            Properties.ShowElements(SelectedElements);
        }
        else if (refresh)
        {
            Properties.Refresh(ModelTree.SelectedNode ?? ModelTree.Model);
        }
        else
        {
            Properties.Show(ModelTree.SelectedNode ?? ModelTree.Model);
        }
    }

    /// <summary>
    /// The point an entity added follows the pointer by, in the coordinates of its block: the origin of a component when
    /// it is at the bottom of its box, within its outline, as for a piece of furniture made standing on its origin;
    /// otherwise the middle of the bottom of its box, as for a model whose origin is far from it.
    /// </summary>
    internal static Point3d PlacingPoint(Entity added)
    {
        ArgumentNullException.ThrowIfNull(added);
        BoundingBox box = added.GetBoundingBox();
        if (box.IsEmpty)
        {
            return added is BlockReference empty ? empty.Transform.Apply(Point3d.Origin) : Point3d.Origin;
        }
        double tolerance = Math.Max(1, 0.01 * (box.Max - box.Min).Length);
        if (added is BlockReference reference && reference.Transform.Apply(Point3d.Origin) is var origin &&
            origin.X >= box.Min.X - tolerance && origin.X <= box.Max.X + tolerance &&
            origin.Y >= box.Min.Y - tolerance && origin.Y <= box.Max.Y + tolerance &&
            Math.Abs(origin.Z - box.Min.Z) <= tolerance)
        {
            return origin;
        }
        return new Point3d((box.Min.X + box.Max.X) / 2, (box.Min.Y + box.Max.Y) / 2, box.Min.Z);
    }

    /// <summary>
    /// An entity just added by a command, selected as in the 3D view, follows the pointer by a point of its bottom until
    /// a click places it, snapped to what is there; Escape undoes the command. False when it cannot be placed so.
    /// </summary>
    internal bool PlaceAdded(Entity added, IEditCommand command)
    {
        _toolHost.SelectEntity([added]);
        if (!IsEditable || Tools.FirstOrDefault(item => item.Tool is SelectTool) is not { } select)
        {
            return false;
        }
        ActivateTool(select);
        Point3d anchor = PlacingPoint(added);
        return ((SelectTool)select.Tool).Place(anchor, () =>
        {
            if (Session is { CanUndo: true } session && session.UndoName == command.Name && added.Owner is not null)
            {
                session.Undo();
            }
        });
    }

    /// <summary>Deletes the guides of the block being edited, as one command.</summary>
    public void DeleteGuides()
    {
        if (Context?.Block.Entities.OfType<GuideEntity>().ToArray() is { Length: > 0 } guides)
        {
            Edit(new CompositeCommand("Delete Guides", [.. guides.Select(guide => new DeleteCommand(guide))]));
        }
    }

    /// <summary>Erases the faces and edges selected, or else deletes the entities selected in the outline.</summary>
    public void Delete()
    {
        if (SelectedElements.Count == 0)
        {
            ModelTree.DeleteCommand.Execute(ModelTree.SelectedNode); // with the others selected in the outline
            return;
        }
        try
        {
            if (EraseCommand.Of(SelectedElements) is { } erase)
            {
                Edit(erase);
            }
        }
        catch (Exception exception) when (exception is GeometryKernelException or ArgumentException)
        {
            _shell.StatusMessage = $"The selection could not be erased: {exception.Message}";
        }
        // A window may have taken components and meshes with the faces and edges.
        if (ModelTree.SelectedNode is { Entity: not null } node)
        {
            ModelTree.DeleteCommand.Execute(node);
        }
    }

    /// <summary>The camera of the 3D view, provided by the layout that shows it.</summary>
    public IViewCamera? Camera { get; set; }

    /// <summary>Whether the tools edit the model through the 3D view: not when it is rendered, nor while walking.</summary>
    public bool IsEditable => !_shell.IsRendered && !IsWalking;

    /// <summary>Whether the view is only to look at, rendered or walked through: what is selected is not shown then.</summary>
    private bool IsLookOnly => _shell.IsRendered || IsWalkActive;

    private bool _rendered; // as the display mode was, to know when it turns to rendered or back

    private void OnShellChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.DisplayMode))
        {
            OnDisplayModeChanged();
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.ShowsUsable))
        {
            UpdateBeacons();
        }
    }

    // The tool at work stops when the view is only to look at, and starts again after.
    private void OnDisplayModeChanged()
    {
        OnPropertyChanged(nameof(IsEditable));
        UpdateAvailability();
        OnPropertyChanged(nameof(ToolHint));
        OnPropertyChanged(nameof(EmphasizedPath));
        OnPropertyChanged(nameof(ShownElements));
        if (_shell.IsRendered == _rendered)
        {
            return;
        }
        _rendered = _shell.IsRendered;
        if (_rendered)
        {
            ActiveTool.Deactivate();
            Overlay = ViewOverlay.Empty;
        }
        else if (Session is not null && IsActive && !ActiveTool.IsActive)
        {
            ActiveTool.Activate(_toolHost);
        }
    }

    /// <summary>
    /// Whether the 3D view walks through the model at the height of the eyes: the tools take no input then, and a click
    /// opens or closes the part under the pointer that an animation moves.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolHint), nameof(IsEditable), nameof(IsWalkActive), nameof(EmphasizedPath),
        nameof(ShownElements))]
    public partial bool IsWalking { get; set; }

    partial void OnIsWalkingChanged(bool value)
    {
        ShowOverlay(); // the box of the selection goes, and comes back
        if (!value)
        {
            Seat = null;
        }
        UpdateBeacons();
        UpdateAvailability();
    }

    /// <summary>The point of view taken while walking, as sitting on a chair; null while walking on the floor.</summary>
    [ObservableProperty]
    public partial WalkSeat? Seat { get; set; }

    private AnchorEntity? _seatAnchor; // of the point of view taken

    partial void OnSeatChanged(WalkSeat? value)
    {
        if (value is null && _seatAnchor is not null)
        {
            _seatAnchor = null;
            _shell.StatusMessage = string.Empty; // the hint to stand up
        }
        UpdateBeacons();
    }

    /// <summary>What can be used, which the 3D view marks while walking: see <see cref="MainWindowViewModel.ShowsUsable"/>.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<WalkBeacon> Beacons { get; private set; } = [];

    // What opens or closes, at its start, and the points of view not taken.
    private void UpdateBeacons()
    {
        if (!_shell.ShowsUsable || Document is null)
        {
            if (Beacons.Count > 0)
            {
                Beacons = [];
            }
            return;
        }
        var beacons = new List<WalkBeacon>(Animations.Beacons());
        // Where to sit is of the walk.
        foreach ((AnchorEntity anchor, BlockReference[] chain) in IsWalking ? ViewPoints() : [])
        {
            if (anchor != _seatAnchor)
            {
                // Over the seat, below the eyes.
                Point3d eye = PlacementOf(chain).Apply(anchor.Point);
                beacons.Add(new WalkBeacon(eye - new Vector3d(0, 0, SeatedEyeHeight / 2), 300));
            }
        }
        Beacons = beacons;
    }

    private List<(AnchorEntity Anchor, BlockReference[] Chain)>? _viewPoints;

    // The points of view of the root, each with the references from the root to the one holding it, once for every
    // place it is in; found again after a change of the document.
    private List<(AnchorEntity Anchor, BlockReference[] Chain)> ViewPoints()
    {
        if (_viewPoints is not null)
        {
            return _viewPoints;
        }
        var found = new List<(AnchorEntity, BlockReference[])>();
        var chain = new List<BlockReference>();
        void Walk(Block block)
        {
            foreach (Entity entity in block.Entities)
            {
                if (entity is AnchorEntity { Kind: AnchorKind.PointOfView } anchor)
                {
                    found.Add((anchor, [.. chain]));
                }
                else if (entity is BlockReference reference && chain.Count < 64)
                {
                    chain.Add(reference);
                    Walk(reference.Block);
                    chain.RemoveAt(chain.Count - 1);
                }
            }
        }
        if (Root is { } root)
        {
            Walk(root);
        }
        return _viewPoints = found;
    }

    /// <summary>How far from the click a point of view of what was clicked may be, in millimetres.</summary>
    private const double ViewPointReach = 1500;

    // The point of view of what was clicked: among those inside the components of the path, the innermost, then the
    // nearest to the point clicked, within reach.
    private (AnchorEntity Anchor, BlockReference[] Chain)? PointOfViewAt(IReadOnlyList<Entity>? path, Point3d point)
    {
        if (path is null || ViewPoints() is not { Count: > 0 } all)
        {
            return null;
        }
        BlockReference[] references = [.. path.OfType<BlockReference>()];
        (AnchorEntity, BlockReference[])? best = null;
        int bestDepth = 0;
        double bestDistance = double.MaxValue;
        foreach ((AnchorEntity anchor, BlockReference[] chain) in all)
        {
            int depth = 0;
            while (depth < references.Length && depth < chain.Length && references[depth] == chain[depth])
            {
                depth++;
            }
            if (depth < AnimationsViewModel.Owning(chain) || depth < bestDepth)
            {
                continue;
            }
            Point3d eye = PlacementOf(chain).Apply(anchor.Point);
            // Across the floor: the eyes are above what is clicked.
            double distance = Math.Sqrt((eye.X - point.X) * (eye.X - point.X) + (eye.Y - point.Y) * (eye.Y - point.Y));
            if (distance <= ViewPointReach && (depth > bestDepth || distance < bestDistance))
            {
                best = (anchor, chain);
                bestDepth = depth;
                bestDistance = distance;
            }
        }
        return best;
    }

    // Looks from a point of view: the eyes at its origin, the way its X axis faces across the floor.
    private void SitAt((AnchorEntity Anchor, BlockReference[] Chain) view)
    {
        Transform frame = PlacementOf(view.Chain) * view.Anchor.Placement;
        Vector3d ahead = frame.ApplyVector(Vector3d.UnitX);
        _seatAnchor = view.Anchor;
        Seat = new WalkSeat(frame.Apply(Point3d.Origin), Math.Atan2(ahead.Y, ahead.X));
        _shell.StatusMessage = $"{view.Anchor.Name ?? "Point of view"}: click or press Escape to stand up.";
    }

    /// <summary>
    /// Whether the next click in the 3D view chooses where to stand, to walk from there: the pointer is a person with a
    /// cross under it. The inspector closes when the walk begins, to see more of the view.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWalkActive), nameof(EmphasizedPath), nameof(ShownElements))]
    public partial bool IsPlacingWalk { get; set; }

    partial void OnIsPlacingWalkChanged(bool value) => ShowOverlay();

    /// <summary>Where the walk begins, on the floor; null for the middle of what the camera looks at.</summary>
    [ObservableProperty]
    public partial Point3d? WalkStart { get; private set; }

    /// <summary>Whether the walk is on or waits for the place to stand.</summary>
    public bool IsWalkActive => IsWalking || IsPlacingWalk;

    /// <summary>Stops the walk, or begins it, by the choice of where to stand.</summary>
    public void ToggleWalk()
    {
        if (IsWalking || IsPlacingWalk)
        {
            IsWalking = false;
            IsPlacingWalk = false;
            return;
        }
        IsPlacingWalk = true;
        _shell.StatusMessage = "Click where to stand; Escape cancels.";
    }

    // On the floor of the model, in front of the wall that was clicked, on the side it faces, rather than in it.
    private Point3d BeforeWall(Point3d point, System.Numerics.Vector3 normal, double floor)
    {
        double x = normal.X, y = normal.Y, length = Math.Sqrt(x * x + y * y);
        double away = length > 1e-6 ? _shell.WalkSettings.CollisionRadius / length : 0;
        return new Point3d(point.X + x * away, point.Y + y * away, floor);
    }

    private void StartWalkAt(Point3d point)
    {
        WalkStart = point;
        IsPlacingWalk = false;
        _shell.IsInspectorOpen = false;
        _shell.StatusMessage = string.Empty;
        IsWalking = true;
    }

    private ToolPreview _preview = ToolPreview.Empty;

    // What the tool shows, with the guides of the block being edited.
    private void ShowOverlay()
    {
        GuideLine[] guides = Context is null ? [] : [.. Context.Block.Entities.OfType<GuideEntity>()
            .Select(guide => new GuideLine(guide.Point, guide.Direction.Normalized()))];
        ViewOverlay overlay = ToolOverlay.Of(_preview, _shell.IsDark, _shell.RenderStyle == RenderStyle.Cad, guides);
        Overlay = SelectionBox() is { } box ? overlay with { Lines = [.. overlay.Lines, .. box] } : overlay;
        if (AnchorMarkers().ToList() is { Count: > 0 } anchors)
        {
            Overlay = Overlay with { Markers = [.. Overlay.Markers, .. anchors] };
        }
        // The points to take the selection by, with the move and rotate tools, shown so as not to be looked for: those
        // the box does not hide; with the box only.
        IReadOnlyList<int>? seen = null;
        if (FramedByBox && IsEditable && ActiveTool is TransformTool { IsActive: true } transform &&
            transform.GripPoints is { Count: > 0 } grips && SelectedHandles() is { } selectedBox)
        {
            seen = Seen(selectedBox);
            Overlay = Overlay with
            {
                // Squares move, dots turn: all the points of the box alike.
                Markers = [.. seen.Where(i => i < grips.Count).Select(i => new OverlayMarker(grips[i].Point,
                    SelectionBoxColor, transform is RotateTool ? MarkerShape.Dot : MarkerShape.Square)), .. Overlay.Markers],
            };
        }
        if (FocusAxes() is { } axes)
        {
            Overlay = Overlay with { Lines = [.. Overlay.Lines, .. axes] };
        }
        // With the select tool, the handles of the face pointed at: squares move, the arrow lying on it turns.
        SelectionHandles? handles = ShownHandles();
        _shownFace = (ActiveTool as SelectTool)?.Face;
        var points = new List<Point3d>();
        var indices = new List<int>();
        if (handles is not null)
        {
            seen = SeenToSelect(handles);
            var markers = new List<OverlayMarker>();
            var lines = new List<OverlayLine>();
            foreach (int i in seen)
            {
                SelectionHandle handle = handles.Handles[i];
                points.Add(handle.Point);
                indices.Add(i);
                if (handle.Kind != HandleKind.Rotate)
                {
                    markers.Add(new OverlayMarker(handle.Point, SelectionBoxColor, ShapeOf(handle.Grip.Kind)));
                    continue;
                }
                IReadOnlyList<IReadOnlyList<Point3d>> arrow = handles.TurnArrow(handle, ViewEye);
                lines.AddRange(arrow.Select(stroke => new OverlayLine(stroke, SelectionBoxColor, 2.5)));
                // The arrow is taken anywhere along it.
                foreach (Point3d along in arrow.Count > 0 ? arrow[0] : [])
                {
                    points.Add(along);
                    indices.Add(i);
                }
            }
            Overlay = Overlay with { Lines = [.. Overlay.Lines, .. lines], Markers = [.. Overlay.Markers, .. markers] };
        }
        Handles = points;
        _handleIndices = [.. indices];
        // A drag on the selection, with the select tool, moves it from the point pressed.
        GrabbablePath = IsEditable && ActiveTool is SelectTool { IsActive: true, IsPlacing: false, IsDraggingHandle: false } &&
            SelectedHandles() is not null ? ModelTree.SelectedNode?.Path : null;
        _seenHandles = SeenKey();
    }

    // What the camera sees of the handles shown, to show them again only when it changes.
    private string? SeenKey()
    {
        if (ViewEye is not { } eye)
        {
            return null;
        }
        if (ShownHandles() is { } handles)
        {
            return SeenKey(handles, SeenToSelect(handles), eye);
        }
        return ActiveTool is TransformTool && SelectedHandles() is { } box ? SeenKey(box, Seen(box), eye) : null;
    }

    // What is seen of the handles: which ones, and the size of the arrows to turn.
    private static string SeenKey(SelectionHandles handles, IReadOnlyList<int> seen, Point3d eye) => string.Join(",", seen
        .Select(i => handles.Handles[i] is { Kind: HandleKind.Rotate } turn
            ? $"{i}:{SelectionHandles.SightStep(turn.Point, eye)}"
            : $"{i}"));

    private static MarkerShape ShapeOf(InferenceKind kind) => kind switch
    {
        InferenceKind.Midpoint => MarkerShape.Diamond,
        _ => MarkerShape.Square,
    };

    private int? _shownFace; // the face of the box whose handles the select tool shows

    // The handles of the select tool: those of the face pointed at, none off the box; all those seen of a flat box,
    // which has no faces to point at.
    private IReadOnlyList<int> SeenToSelect(SelectionHandles handles) =>
        (ActiveTool as SelectTool)?.Face is { } face ? handles.OnFace(face)
        : handles.IsFlat ? Seen(handles)
        : [];

    // The handles the box of the selection does not hide from the camera; all of them before the view has drawn.
    private IReadOnlyList<int> Seen(SelectionHandles handles) =>
        ViewEye is { } eye ? handles.VisibleFrom(eye) : [.. Enumerable.Range(0, handles.Handles.Count)];

    // The box of the selection in the 3D view, for the move and rotate tools.
    private SelectionHandles? SelectedHandles()
    {
        if (ModelTree.SelectedNode?.Path is not { } path || Context?.Reach(path) is not { } entity)
        {
            return null;
        }
        int revision = Session?.Revision ?? 0;
        if (_selectedHandles is not { } made || !ReferenceEquals(made.Entity, entity) || _selectedHandlesFor != revision)
        {
            _selectedHandles = new SelectionHandles(entity, Transform.Identity);
            _selectedHandlesFor = revision;
        }
        return _selectedHandles;
    }

    private SelectionHandles? _selectedHandles;
    private int? _selectedHandlesFor; // the revision of the document they were made at
    private int[] _handleIndices = []; // for each point of Handles, the index of the handle of the select tool
    private string? _seenHandles; // which handles were shown, to show them again only when the camera changes that

    /// <summary>Where the camera of the 3D view is, as of its last frame.</summary>
    public Point3d? ViewEye
    {
        get => _viewEye;
        set
        {
            if (_viewEye == value)
            {
                return;
            }
            _viewEye = value;
            // Turning the view shows other handles only when it shows other faces of the box, or nears the arrows.
            if (value is not null && SeenKey() is { } seen && seen != _seenHandles)
            {
                ShowOverlay();
            }
        }
    }

    private Point3d? _viewEye;

    /// <summary>The points of the handles of the selection, which the 3D view lets drag.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Point3d> Handles { get; private set; } = [];

    /// <summary>The selection that a drag on it in the 3D view moves; null for none.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Entity>? GrabbablePath { get; private set; }

    // The handles of the entity selected in the 3D view, when the select tool can drag them.
    private SelectionHandles? ShownHandles() =>
        FramedByBox && IsEditable && ActiveTool is SelectTool { IsActive: true, IsDraggingHandle: false } select
            ? select.Handles
            : null;

    // The axes of the reference shown in front of the rest, from its origin, their positive halves only: red X, green
    // Y, blue Z, a quarter of the diagonal of its box long.
    private List<OverlayLine>? FocusAxes()
    {
        if (EmphasizedPath is not [.., BlockReference focused] path)
        {
            return null;
        }
        Transform placement = path.OfType<BlockReference>().Aggregate(Transform.Identity,
            (current, reference) => current * reference.Transform);
        BoundingBox box = focused.Block.GetBoundingBox();
        double length = box.IsEmpty ? 100 : Math.Max(100, 0.25 * box.Min.DistanceTo(box.Max));
        Point3d origin = placement.Apply(Point3d.Origin);
        return
        [
            new OverlayLine([origin, placement.Apply(new Point3d(length, 0, 0))], Avalonia.Media.Color.FromRgb(0xD8, 0x32, 0x2A), 2),
            new OverlayLine([origin, placement.Apply(new Point3d(0, length, 0))], Avalonia.Media.Color.FromRgb(0x2E, 0x9E, 0x44), 2),
            new OverlayLine([origin, placement.Apply(new Point3d(0, 0, length))], Avalonia.Media.Color.FromRgb(0x2F, 0x6F, 0xDE), 2),
        ];
    }

    private static readonly Avalonia.Media.Color SelectionBoxColor = Avalonia.Media.Color.FromRgb(0x2F, 0x7B, 0xF5);

    // The box of the entity selected in the 3D view, turned with it: its twelve edges.
    private List<OverlayLine>? SelectionBox()
    {
        if (!FramedByBox || IsLookOnly || ActiveTool is SelectTool { IsDraggingHandle: true } ||
            ModelTree.SelectedNode is not { Entity: { } entity, Path: { } path })
        {
            return null;
        }
        Transform placement = path.Take(path.Count - 1).OfType<BlockReference>()
            .Aggregate(Transform.Identity, (current, reference) => current * reference.Transform);
        BoundingBox box;
        if (entity is BlockReference selected)
        {
            box = selected.Block.GetBoundingBox();
            placement *= selected.Transform;
        }
        else
        {
            box = entity.GetBoundingBox();
        }
        if (box.IsEmpty)
        {
            return null;
        }
        Point3d Corner(int i) => placement.Apply(new Point3d(
            (i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z));
        int[][] edges = [[0, 1], [2, 3], [4, 5], [6, 7], [0, 2], [1, 3], [4, 6], [5, 7], [0, 4], [1, 5], [2, 6], [3, 7]];
        return [.. edges.Select(edge => new OverlayLine([Corner(edge[0]), Corner(edge[1])], SelectionBoxColor, 1.5))];
    }

}
