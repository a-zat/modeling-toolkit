using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModelingToolkit.Core.Editing;
using ModelingToolkit.Core.Editing.Tools;
using ModelingToolkit.Core.IO;
using ModelingToolkit.Core.Kernel;
using ModelingToolkit.Core.Model;
using ModelingToolkit.Gui.Viewport;

namespace ModelingToolkit.Gui.ViewModels;

/// <summary>State and commands of the main window.</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private const string ApplicationName = "Modeling Toolkit";

    private readonly DocumentFormats _formats;
    private readonly IAppearance _appearance;
    private readonly IGeometryKernel? _kernel;
    private readonly bool _initialized;
    private string? _path;
    private Action? _cancelOperation; // of the file being opened or saved, whose method owns its source
    private bool _saving;
    private TaskCompletionSource _idle = Completed();

    /// <param name="kernel">The kernel the drawing tools work with; without one, only the selection tool is offered.</param>
    /// <param name="settings">Where the settings are kept; in memory without one.</param>
    public MainWindowViewModel(DocumentFormats formats, IAppearance appearance, IGeometryKernel? kernel = null,
        ISettingsStore? settings = null)
    {
        _formats = formats;
        _appearance = appearance;
        _kernel = kernel;
        foreach (SnapOptionViewModel option in SnapOptions)
        {
            option.PropertyChanged += OnSnapOptionChanged;
        }
        _settingsStore = settings ?? new MemorySettingsStore();

        Title = ApplicationName;
        DocumentName = "No document";
        Summary = "Start a model with File › New, or open one with File › Open";
        StatusMessage = string.Empty;
        IsInspectorOpen = true;
        IsOutlineExpanded = true;
        // The application starts in a view to edit with, never rendered.
        AppSettings saved = _settingsStore.Load();
        ApplySettings(saved.DisplayMode == DisplayMode.Rendered ? saved with { DisplayMode = DisplayMode.ShadedWithEdges } : saved);
        _settingsStore.Changed += (_, _) =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplySettings(_settingsStore.Load()));

        Workspaces.Add(NewWorkspace());
        ActiveWorkspace = Workspaces[0];
        Palette.Commands =
        [
            new("Open…", OpenCommand, Gesture: Shortcut("O")),
            new("Save", SaveCommand, Gesture: Shortcut("S")),
            new("Save As…", SaveAsCommand, Gesture: Shortcut("S", shift: true)),
            new("Undo", UndoCommand, Gesture: Shortcut("Z")),
            new("Redo", RedoCommand, Gesture: OperatingSystem.IsMacOS() ? Shortcut("Z", shift: true) : Shortcut("Y")),
            new("Cut", CutCommand, Gesture: Shortcut("X")),
            new("Copy", CopyCommand, Gesture: Shortcut("C")),
            new("Paste", PasteCommand, Gesture: Shortcut("V")),
            new("Delete", DeleteCommand),
            new("Delete Guides", DeleteGuidesCommand),
            new("Walk", ToggleWalkCommand),
            new("Fit All", FitAllCommand),
            new("Top View", ShowViewCommand, StandardView.Top),
            new("Bottom View", ShowViewCommand, StandardView.Bottom),
            new("Front View", ShowViewCommand, StandardView.Front),
            new("Back View", ShowViewCommand, StandardView.Back),
            new("Left View", ShowViewCommand, StandardView.Left),
            new("Right View", ShowViewCommand, StandardView.Right),
            new("Isometric View", ShowViewCommand, StandardView.Isometric),
            new("Shaded", SetDisplayModeCommand, DisplayMode.Shaded),
            new("Shaded with Edges", SetDisplayModeCommand, DisplayMode.ShadedWithEdges),
            new("Wireframe", SetDisplayModeCommand, DisplayMode.Wireframe),
            new("Rendered", SetDisplayModeCommand, DisplayMode.Rendered),
            new("Standard Rendering", SetRenderStyleCommand, RenderStyle.Standard),
            new("CAD Rendering", SetRenderStyleCommand, RenderStyle.Cad),
            new("Toggle Perspective", TogglePerspectiveCommand),
            new("Toggle Grid", ToggleGridCommand),
            new("Toggle Dark Theme", ToggleDarkCommand),
            new("Show or Hide the Inspector", ToggleInspectorCommand),
            new("Settings", OpenSettingsCommand),
        ];
        _initialized = true;
    }

    /// <summary>The animations of the document, which the properties of what they move play and the 3D view shows.</summary>
    public AnimationsViewModel Animations { get; } = new();

    public CommandPaletteViewModel Palette { get; } = new();

    /// <summary>
    /// The workspaces of the document, one for each tab: the model first, which stays, then the blocks opened, each
    /// shown on its own.
    /// </summary>
    public System.Collections.ObjectModel.ObservableCollection<WorkspaceViewModel> Workspaces { get; } = [];

    /// <summary>Whether there are tabs to choose from: blocks are open besides the model.</summary>
    public bool HasTabs => Workspaces.Count > 1;

    /// <summary>
    /// The workspace the 3D view, the panels and the tools show, which the commands of the menus act on: where the
    /// document is edited.
    /// </summary>
    /// <remarks>Only it takes the input of its view; undo and what can be edited follow it. Null is ignored, as tabs emptied give it.</remarks>
    public WorkspaceViewModel ActiveWorkspace
    {
        get => _activeWorkspace;
        set
        {
            if (value is null || ReferenceEquals(value, _activeWorkspace))
            {
                return;
            }
            WorkspaceViewModel? left = _activeWorkspace;
            _activeWorkspace = value;
            if (left is not null)
            {
                left.IsActive = false;
            }
            value.IsActive = true;
            OnPropertyChanged();
            OnEditingChanged();
        }
    }

    private WorkspaceViewModel _activeWorkspace = null!;

    private WorkspaceViewModel NewWorkspace()
    {
        var workspace = new WorkspaceViewModel(this, _kernel);
        workspace.EditingChanged += (_, _) => OnEditingChanged();
        workspace.RootRemoved += (_, _) =>
        {
            StatusMessage = $"{workspace.Root?.Name} was taken away from the model: its tab is closed.";
            Remove(workspace);
        };
        return workspace;
    }

    // Shows a workspace, made by a function, in a tab of its own.
    private void Add(WorkspaceViewModel workspace)
    {
        Workspaces.Add(workspace);
        OnPropertyChanged(nameof(HasTabs));
        ActiveWorkspace = workspace;
    }

    /// <summary>
    /// Opens a block of the document in a tab of its own, or shows the tab it is open in. The tab edits the block itself:
    /// its edits show at once wherever the block is placed, and undo with the others of the document.
    /// </summary>
    /// <param name="trail">Where it is opened from, by name, for the label of its tab: "Model › Room › Table".</param>
    public void Open(Block block, string trail)
    {
        ArgumentNullException.ThrowIfNull(block);
        if (Workspaces.FirstOrDefault(open => ReferenceEquals(open.Root, block)) is { } shown)
        {
            ActiveWorkspace = shown;
            return;
        }
        if (Session is not { } session || !ReferenceEquals(block.Document, session.Document))
        {
            return;
        }
        WorkspaceViewModel workspace = NewWorkspace();
        workspace.Trail = trail;
        workspace.Show(session, block, DocumentStatistics.Of(session.Document, block));
        Add(workspace);
    }

    /// <summary>
    /// Starts a new block, empty, with a reference to it at the origin of a block, the model or another, and opens it in
    /// a tab of its own.
    /// </summary>
    /// <param name="trail">Where it is made from, by name: "Model › Room".</param>
    public void NewBlock(Block into, string trail)
    {
        ArgumentNullException.ThrowIfNull(into);
        if (Session is not { } session || !ReferenceEquals(into.Document, session.Document) || IsBusy)
        {
            return;
        }
        const string name = "New block";
        var command = new NewBlockCommand(session.Document, into, name);
        try
        {
            session.Execute(command);
        }
        catch (EditRefusedException exception)
        {
            StatusMessage = exception.Message;
            return;
        }
        Open(command.Reference.Block, $"{trail} › {name}");
    }

    /// <summary>Closes the tab of a block; the model stays. The model is shown if the tab was the one shown.</summary>
    [RelayCommand]
    private void Close(WorkspaceViewModel? workspace)
    {
        if (workspace is { CanClose: true })
        {
            Remove(workspace);
        }
    }

    // Takes a tab away, showing the model if it was the one shown.
    private void Remove(WorkspaceViewModel workspace)
    {
        if (ReferenceEquals(workspace, Workspaces[0]) || !Workspaces.Contains(workspace))
        {
            return;
        }
        if (ReferenceEquals(workspace, ActiveWorkspace))
        {
            ActiveWorkspace = Workspaces[0];
        }
        Workspaces.Remove(workspace);
        workspace.Close();
        OnPropertyChanged(nameof(HasTabs));
    }

    /// <summary>The session of the open document, whose changes are saved with it; null without a document.</summary>
    public EditSession? Session { get; private set; }

    // Undo and redo follow the workspace being worked in.
    private EditSession? WorkSession => ActiveWorkspace.Session;

    public bool CanUndo => WorkSession?.CanUndo == true && !IsBusy;

    public bool CanRedo => WorkSession?.CanRedo == true && !IsBusy;

    /// <summary>The tooltip of the undo button, with the name of the command it undoes.</summary>
    public string UndoTip => $"Undo{(CanUndo ? " " + WorkSession!.UndoName : "")} ({Shortcut("Z")})";

    public string RedoTip =>
        $"Redo{(CanRedo ? " " + WorkSession!.RedoName : "")} ({(OperatingSystem.IsMacOS() ? Shortcut("Z", shift: true) : Shortcut("Y"))})";

    private readonly EntityClipboard _clipboard = new();

    /// <summary>Whether an entity is selected, which can be cut or copied.</summary>
    public bool CanCopy => WorkSession is not null && !IsBusy && ActiveWorkspace.Entities is { Count: > 0 };

    /// <summary>Whether an entity was cut or copied in the document worked on, which can be pasted.</summary>
    public bool CanPaste => WorkSession is not null && !IsBusy && _clipboard.CanPaste(WorkSession.Document);

    /// <summary>Whether a text field has the keyboard: the keys that delete then delete text, from the menu too.</summary>
    public bool IsTypingInField
    {
        get => _isTypingInField;
        set
        {
            if (SetProperty(ref _isTypingInField, value))
            {
                OnPropertyChanged(nameof(CanDelete));
                DeleteCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private bool _isTypingInField;

    /// <summary>Whether faces or edges are selected, which can be erased, or else an entity, which can be deleted.</summary>
    public bool CanDelete => WorkSession is not null && !IsBusy && !IsTypingInField &&
        (ActiveWorkspace.SelectedElements.Any(element => element.Kind != ElementKind.Vertex) ||
            ActiveWorkspace.Entities is { Count: > 0 });

    /// <summary>Runs a command where the document is worked on: see <see cref="WorkspaceViewModel.Edit"/>.</summary>
    public bool Edit(IEditCommand command) => ActiveWorkspace.Edit(command);

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => WorkSession!.Undo();

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        try
        {
            WorkSession!.Redo();
        }
        catch (EditRefusedException exception)
        {
            StatusMessage = exception.Message;
        }
    }

    /// <summary>Shows the simplification of a component, in a window of its own; set by the main window.</summary>
    public Func<SimplifyViewModel, Task>? ShowSimplify { get; set; }

    /// <summary>Copies the entities selected, all those selected with the one selected last.</summary>
    [RelayCommand(CanExecute = nameof(CanCopy))]
    private void Copy()
    {
        _clipboard.Copy(WorkSession!.Document, ActiveWorkspace.Entities!.Targets);
        OnEditingChanged();
    }

    /// <summary>Copies the entities selected and deletes them, in one step.</summary>
    [RelayCommand(CanExecute = nameof(CanCopy))]
    private void Cut()
    {
        IReadOnlyList<IReadOnlyList<Entity>> targets = ActiveWorkspace.Entities!.Targets;
        _clipboard.Copy(WorkSession!.Document, targets);
        if (Core.Editing.DeleteCommand.Of(targets.Select(path => path[^1])) is { } delete)
        {
            Edit(new CompositeCommand("Cut", [delete]));
        }
        OnEditingChanged();
    }

    /// <summary>
    /// Pastes what was cut or copied in the block being edited, as an imported model: it follows the pointer until a
    /// click places it, selected as in the 3D view; Escape takes it out again. Several are pasted where they were copied
    /// from, selected.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanPaste))]
    private void Paste()
    {
        WorkspaceViewModel workspace = ActiveWorkspace;
        if (_clipboard.Paste(WorkSession!.Document, workspace.Context!) is not { } paste)
        {
            StatusMessage = "A block cannot be pasted into itself.";
            return;
        }
        if (!workspace.Edit(paste.Command))
        {
            return;
        }
        StatusMessage = workspace.PlaceAdded(paste.Pasted, paste.Command)
            ? "Pasted. Click where it goes, or press Esc to leave it out."
            : paste.Pasted.Count > 1 ? $"Pasted {paste.Pasted.Count} items where they were copied from." : "Pasted.";
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void Delete() => ActiveWorkspace.Delete();

    [RelayCommand]
    private void DeleteGuides() => ActiveWorkspace.DeleteGuides();

    /// <summary>Closes the settings when they are open; otherwise goes to the workspace: see <see cref="WorkspaceViewModel.Escape"/>.</summary>
    [RelayCommand]
    private void Escape()
    {
        if (IsSettingsOpen)
        {
            IsSettingsOpen = false;
            return;
        }
        ActiveWorkspace.Escape();
    }

    /// <summary>Passes a key of the 3D view, such as an arrow that locks an axis, to the active tool.</summary>
    [RelayCommand]
    private void PressToolKey(ToolKey key) => ActiveWorkspace.PressToolKey(key);

    [RelayCommand]
    private void ToggleWalk() => ActiveWorkspace.ToggleWalk();

    // What can be edited, undone and redone follows the session, the selection and the file operations.
    private void OnEditingChanged()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoTip));
        OnPropertyChanged(nameof(RedoTip));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(CanCopy));
        OnPropertyChanged(nameof(CanPaste));
        CutCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
        PasteCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        if (Session is not null)
        {
            IsModified = Session.IsModified;
            ShowTitle();
        }
    }

    partial void OnIsBusyChanged(bool value) => OnEditingChanged();

    /// <summary>A shortcut as the platform writes it: ⇧⌘S on macOS, Ctrl+Shift+S elsewhere.</summary>
    internal static string Shortcut(string key, bool shift = false) => OperatingSystem.IsMacOS()
        ? $"{(shift ? "⇧" : "")}⌘{key}"
        : $"Ctrl+{(shift ? "Shift+" : "")}{key}";

    /// <summary>The open and save dialogs, provided by the window.</summary>
    public IFileDialogs? FileDialogs { get; set; }

    /// <summary>The open document, shown in the 3D view.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDocument), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(SaveAsCommand))]
    public partial Document? Document { get; private set; }

    public bool HasDocument => Document is not null;

    /// <summary>Whether a file is being opened or saved; the other file commands wait for it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand), nameof(SaveCommand), nameof(SaveAsCommand),
        nameof(CancelCommand))]
    public partial bool IsBusy { get; private set; }

    public bool IsIdle => !IsBusy;

    public bool CanSave => HasDocument && !IsBusy;

    /// <summary>The part done of the file being opened or saved, from 0 to 1.</summary>
    [ObservableProperty]
    public partial double OperationProgress { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; }

    [ObservableProperty]
    public partial string DocumentName { get; private set; }

    /// <summary>Whether the project has changes not saved, which a "*" after its name shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DocumentLabel))]
    public partial bool IsModified { get; private set; }

    public string DocumentLabel => IsModified ? $"{DocumentName}*" : DocumentName;

    partial void OnDocumentNameChanged(string value) => OnPropertyChanged(nameof(DocumentLabel));

    private void ShowTitle() => Title = $"{DocumentLabel} — {ApplicationName}";

    /// <summary>Whether closing asks to save the changes; not in debug builds, quit and run again while developing.</summary>
    public bool AsksToSaveOnClose { get; set; }

    /// <summary>Asks whether to save the changes of the project named, before it is closed.</summary>
    public Func<string, Task<SaveChoice>>? AskToSave { get; set; }

    /// <summary>
    /// Whether the project can be closed: it has no changes, or they are saved or dropped as asked; false when the
    /// question is cancelled, or the project is not saved after all.
    /// </summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        if (!AsksToSaveOnClose)
        {
            return true;
        }
        if (!IsModified || AskToSave is not { } ask)
        {
            return true;
        }
        switch (await ask(DocumentName))
        {
            case SaveChoice.DontSave:
                return true;
            case SaveChoice.Save:
                await Save();
                return !IsModified;
            default:
                return false;
        }
    }

    /// <summary>What the document contains, for the status bar.</summary>
    [ObservableProperty]
    public partial string Summary { get; private set; }

    /// <summary>Outcome of the last operation, for the status bar.</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; internal set; }

    /// <summary>Tells an error that nothing handled, in the status bar.</summary>
    public void ReportError(string message) => StatusMessage = message;

    /// <summary>All the warnings of the last opened file, one per line, when the status message reports them.</summary>
    [ObservableProperty]
    public partial string? StatusDetails { get; private set; }

    /// <summary>Whether the inspector is shown, on the right of the 3D view: the outline and the properties.</summary>
    [ObservableProperty]
    public partial bool IsInspectorOpen { get; set; }

    /// <summary>Whether the outline is open in the inspector, above the properties.</summary>
    [ObservableProperty]
    public partial bool IsOutlineExpanded { get; set; }

    /// <summary>Whether the settings are open, over the middle of the window.</summary>
    [ObservableProperty]
    public partial bool IsSettingsOpen { get; set; }

    [RelayCommand]
    private void CloseSettings() => IsSettingsOpen = false;

    public bool IsDark
    {
        get => _settings.DarkTheme;
        set => SetSetting(_settings with { DarkTheme = value });
    }

    // How the 3D view shows the document.

    public DisplayMode DisplayMode
    {
        get => _settings.DisplayMode;
        set => SetSetting(_settings with { DisplayMode = value });
    }

    /// <summary>
    /// Whether the view is rendered, under the sky at <see cref="TimeOfDay"/>: only to look at, the tools taking no input,
    /// nothing highlighted, a click opening or closing the part under the pointer that an animation moves.
    /// </summary>
    public bool IsRendered
    {
        get => DisplayMode == DisplayMode.Rendered;
        set => Choose(value, DisplayMode.Rendered, nameof(IsRendered));
    }

    /// <summary>The sky and the sun of the rendered display mode, today at <see cref="TimeOfDay"/> where the model is.</summary>
    public ViewEnvironment SkyEnvironment => new(
        SunPosition.Direction(TimeOfDay, DateOnly.FromDateTime(SunDate ?? DateTime.Today), Latitude, NorthAngle),
        (float)Cloudiness, GroundColor);

    /// <summary>The hour shown by the slider of the rendered display mode: "14:30".</summary>
    public string TimeOfDayText => $"{(int)TimeOfDay:00}:{(int)Math.Round(TimeOfDay % 1 * 60) % 60:00}";

    // The display modes are those of a selector: one is always chosen. For its buttons, which turn themselves off when
    // clicked while chosen: the choice is set again, and the button shows it.

    public bool IsShaded
    {
        get => DisplayMode == DisplayMode.Shaded;
        set => Choose(value, DisplayMode.Shaded, nameof(IsShaded));
    }

    public bool IsShadedWithEdges
    {
        get => DisplayMode == DisplayMode.ShadedWithEdges;
        set => Choose(value, DisplayMode.ShadedWithEdges, nameof(IsShadedWithEdges));
    }

    public bool IsWireframe
    {
        get => DisplayMode == DisplayMode.Wireframe;
        set => Choose(value, DisplayMode.Wireframe, nameof(IsWireframe));
    }

    private void Choose(bool chosen, DisplayMode mode, string property)
    {
        if (chosen)
        {
            DisplayMode = mode;
        }
        else if (DisplayMode == mode)
        {
            // After the button has finished unchecking itself.
            Avalonia.Threading.Dispatcher.UIThread.Post(() => OnPropertyChanged(property));
        }
    }

    /// <summary>How the 3D view shades the faces, chosen in the settings.</summary>
    public RenderStyle RenderStyle
    {
        get => _settings.RenderStyle;
        set => SetSetting(_settings with { RenderStyle = value });
    }

    // For the radio buttons of the settings: unchecking one, as the other is checked, changes nothing.

    public bool IsStandardRenderStyle
    {
        get => RenderStyle == RenderStyle.Standard;
        set => SetRenderStyleIf(value, RenderStyle.Standard);
    }

    public bool IsCadRenderStyle
    {
        get => RenderStyle == RenderStyle.Cad;
        set => SetRenderStyleIf(value, RenderStyle.Cad);
    }

    private void SetRenderStyleIf(bool chosen, RenderStyle style)
    {
        if (chosen)
        {
            RenderStyle = style;
        }
    }

    /// <summary>Perspective, or orthographic (parallel) projection.</summary>
    public bool IsPerspective
    {
        get => _settings.Perspective;
        set => SetSetting(_settings with { Perspective = value });
    }

    /// <summary>Whether, while walking, a yellow dot marks what can be used: what opens or closes, where to sit.</summary>
    public bool ShowsUsable
    {
        get => _settings.ShowUsable;
        set => SetSetting(_settings with { ShowUsable = value });
    }


    /// <summary>Whether the grid on the ground and the axes through the origin are shown.</summary>
    public bool IsGridVisible
    {
        get => _settings.Grid;
        set => SetSetting(_settings with { Grid = value });
    }

    /// <summary>Whether the 3D view tints what is under the pointer; what is found there is used either way.</summary>
    public bool HighlightsHover
    {
        get => _settings.HoverHighlight;
        set => SetSetting(_settings with { HoverHighlight = value });
    }

    /// <summary>Applies the variant of the theme chosen here.</summary>
    public void ApplyAppearance() => _appearance.Apply(IsDark);

    /// <summary>
    /// Reads a model and shows it, with its progress in the status bar, where <see cref="CancelCommand"/> stops it;
    /// failures are reported there too.
    /// </summary>
    public async Task LoadAsync(string path)
    {
        string name = Path.GetFileName(path);
        StatusMessage = $"Opening {name}…";
        using CancellationTokenSource cancellation = BeginOperation(saving: false);
        try
        {
            IDocumentReader reader = _formats.ReaderFor(path);
            var warnings = new List<string>();
            IProgress<double> progress = OperationProgressReporter();
            // The statistics visit every placed vertex: they are counted with the reading, away from the interface.
            (Document document, DocumentStatistics statistics) = await Task.Run(() =>
            {
                Document read = reader.Read(path, warnings, progress, cancellation.Token);
                return (read, DocumentStatistics.Of(read));
            }, cancellation.Token);
            Show(document, statistics, path);
            StatusMessage = warnings.Count switch
            {
                0 => $"Opened {name} ({reader.FormatName}).",
                1 => $"Opened {name} ({reader.FormatName}), with a warning: {warnings[0]}",
                _ => $"Opened {name} ({reader.FormatName}), with {warnings.Count} warnings: {warnings[0]}",
            };
            StatusDetails = warnings.Count > 0 ? string.Join(Environment.NewLine, warnings) : null;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = $"Opening {name} was cancelled.";
        }
        catch (Exception exception)
        {
            // Whatever goes wrong with a file is reported rather than closing the application, which has nothing else
            // to lose: a file can fail in more ways than the formats document.
            StatusMessage = $"Cannot open {name}: {exception.Message}";
        }
        finally
        {
            EndOperation();
        }
    }

    /// <summary>Stops the file being opened or saved.</summary>
    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel() => _cancelOperation?.Invoke();

    /// <summary>
    /// Completes once no file is being opened or saved, so that the window can close: a file being opened is
    /// cancelled, one being saved is written to the end, so that the saving is neither lost nor half done.
    /// </summary>
    public Task WhenIdleAsync()
    {
        if (!_saving)
        {
            _cancelOperation?.Invoke();
        }
        return _idle.Task;
    }

    private CancellationTokenSource BeginOperation(bool saving)
    {
        var operation = new CancellationTokenSource();
        _cancelOperation = operation.Cancel;
        _saving = saving;
        _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        OperationProgress = 0;
        IsBusy = true;
        return operation;
    }

    private void EndOperation()
    {
        _cancelOperation = null;
        IsBusy = false;
        _idle.TrySetResult();
    }

    private static TaskCompletionSource Completed()
    {
        var source = new TaskCompletionSource();
        source.SetResult();
        return source;
    }

    // Reports on the thread of the interface, which Progress<T> captures, however the operation reports.
    private Progress<double> OperationProgressReporter() => new(done => OperationProgress = done);

    partial void OnStatusMessageChanged(string value) => StatusDetails = null;

    /// <summary>
    /// Adds to the status bar what the 3D view leaves out of the document, such as shapes that cannot be turned into
    /// triangles; the details list it all.
    /// </summary>
    [RelayCommand]
    private void ReportViewWarnings(IReadOnlyList<string> warnings)
    {
        if (warnings.Count == 0)
        {
            return;
        }

        string? details = StatusDetails;
        StatusMessage = warnings.Count == 1
            ? $"{StatusMessage} The view leaves something out: {warnings[0]}"
            : $"{StatusMessage} The view leaves out {warnings.Count} things: {warnings[0]}";
        StatusDetails = string.Join(Environment.NewLine, details is null ? warnings : [details, .. warnings]);
    }

    private readonly ISettingsStore _settingsStore;
    private AppSettings _settings = new();
    private bool _applyingSettings;

    /// <summary>Where the settings are kept, for the user to edit them; null for nowhere.</summary>
    public string? SettingsLocation => _settingsStore.Location;

    /// <summary>
    /// Whether files are opened and saved as glTF directly: Save writes the .glb opened, Save As offers .glb, and the
    /// model space of a glTF file opened is its root node, without the nodes that only wrap it.
    /// </summary>
    public bool UseGlb
    {
        get => _settings.UseGlb;
        set => SetSetting(_settings with { UseGlb = value });
    }

    /// <summary>
    /// Whether the 3D view turns with the middle button and pans with Shift and it, as with a mouse, a drag with the
    /// left button selecting in a window; otherwise, as on a trackpad, the left button turns it, a drag with Command
    /// selects in a window.
    /// </summary>
    public bool OrbitsWithMiddleButton
    {
        get => _settings.MiddleButtonOrbits;
        set => SetSetting(_settings with { MiddleButtonOrbits = value });
    }

    /// <summary>The keys of the status bar that turn the view, select in a window and pan, as the navigation is set.</summary>
    public string OrbitKeys => OrbitsWithMiddleButton ? "Middle drag" : "Drag";

    public string WindowKeys => OrbitsWithMiddleButton ? "Drag" : OperatingSystem.IsMacOS() ? "⌘ drag" : "Ctrl + drag";

    public string PanKeys => (OperatingSystem.IsMacOS() ? "⇧ " : "Shift + ") + (OrbitsWithMiddleButton ? "middle drag" : "drag");

    /// <summary>The kinds of points and directions the pointer snaps to, which the settings turn on or off.</summary>
    public IReadOnlyList<SnapOptionViewModel> SnapOptions { get; } =
    [
        new(Core.Editing.Tools.SnapKinds.Endpoints, "Endpoints", "The ends of edges and the vertices, the corners of boxes"),
        new(Core.Editing.Tools.SnapKinds.Midpoints, "Midpoints", "The middles of edges, those of boxes too"),
        new(Core.Editing.Tools.SnapKinds.Edges, "On edges", "Any point of an edge"),
        new(Core.Editing.Tools.SnapKinds.Faces, "On faces", "Any point of a face, on its plane"),
        new(Core.Editing.Tools.SnapKinds.Centres, "Centres", "Of circles and arcs, and of the faces of boxes"),
        new(Core.Editing.Tools.SnapKinds.ComponentBoxes, "Boxes of components",
            "The corners, middles and centres of the box of the component under the pointer"),
        new(Core.Editing.Tools.SnapKinds.Axes, "Axes", "Along the red, green and blue axes"),
        new(Core.Editing.Tools.SnapKinds.ParallelAndPerpendicular, "Parallel and perpendicular",
            "To the edge last pointed at"),
        new(Core.Editing.Tools.SnapKinds.Guides, "Guides", "The lines of the tape measure"),
        new(Core.Editing.Tools.SnapKinds.Intersections, "Intersections", "Where guides cross"),
        new(Core.Editing.Tools.SnapKinds.Origin, "Origin", "The origin of the model, or of the block"),
    ];

    /// <summary>The kinds of points and directions the pointer snaps to, as the settings have them.</summary>
    public Core.Editing.Tools.SnapKinds Snaps => _settings.Snaps;

    private void OnSnapOptionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!_applyingSettings)
        {
            SetSetting(_settings with
            {
                Snaps = SnapOptions.Where(option => option.IsOn)
                    .Aggregate(Core.Editing.Tools.SnapKinds.None, (all, option) => all | option.Kind),
            }, nameof(Snaps));
        }
    }

    // The settings read, which the properties show: the snaps, that are options of their own, follow them.
    private void ApplySettings(AppSettings settings)
    {
        _applyingSettings = true;
        try
        {
            AppSettings before = _settings;
            _settings = settings.Normalized();
            foreach (SnapOptionViewModel option in SnapOptions)
            {
                option.IsOn = _settings.Snaps.HasFlag(option.Kind);
            }
            foreach (string property in SettingProperties)
            {
                OnPropertyChanged(property);
            }
            NotifyDependents(SettingProperties);
            if (_initialized && before.DarkTheme != _settings.DarkTheme)
            {
                ApplyAppearance();
            }
        }
        finally
        {
            _applyingSettings = false;
        }
    }

    // The properties that show the settings.
    private static readonly string[] SettingProperties =
    [
        nameof(UseGlb), nameof(OrbitsWithMiddleButton), nameof(Snaps), nameof(IsDark), nameof(DisplayMode),
        nameof(RenderStyle), nameof(IsPerspective), nameof(ShowsUsable), nameof(IsGridVisible), nameof(HighlightsHover),
        nameof(Collisions), nameof(Gravity), nameof(EdgeWidth), nameof(OutlineWidth), nameof(CollisionRadius),
        nameof(EyeHeight), nameof(WalkSpeed), nameof(RunFactor), nameof(WalkFieldOfView), nameof(LookSensitivity),
    ];

    // A setting changed in the interface: the properties that show it, and those computed from it, follow; the
    // settings are written, which the store does when the changes stop.
    private void SetSetting(AppSettings settings, [System.Runtime.CompilerServices.CallerMemberName] string property = "")
    {
        if (settings == _settings)
        {
            return;
        }
        bool dark = _settings.DarkTheme;
        _settings = settings;
        OnPropertyChanged(property);
        NotifyDependents([property]);
        if (_initialized && dark != _settings.DarkTheme)
        {
            ApplyAppearance();
        }
        if (!_applyingSettings)
        {
            _settingsStore.Save(_settings);
        }
    }

    // The properties computed from settings or from the site.
    private void NotifyDependents(IReadOnlyCollection<string> changed)
    {
        foreach (string dependent in changed.SelectMany(property => property switch
                 {
                     nameof(DisplayMode) => [nameof(IsShaded), nameof(IsShadedWithEdges), nameof(IsWireframe), nameof(IsRendered)],
                     nameof(RenderStyle) => [nameof(IsStandardRenderStyle), nameof(IsCadRenderStyle)],
                     nameof(OrbitsWithMiddleButton) => [nameof(OrbitKeys), nameof(WindowKeys), nameof(PanKeys)],
                     nameof(Gravity) or nameof(CollisionRadius) or nameof(EyeHeight) or nameof(WalkSpeed) or nameof(RunFactor)
                         or nameof(WalkFieldOfView) or nameof(LookSensitivity) => [nameof(WalkSettings)],
                     _ => Array.Empty<string>(),
                 }).Distinct())
        {
            OnPropertyChanged(dependent);
        }
    }

    /// <summary>Where the open model is and when it is seen, as the rendered display mode shows it.</summary>
    private Site Site => Document?.Site ?? Site.Default;

    // A change of the site of the open model, as one step to undo with the changes of it that follow it at once.
    private void SetSite(Site site)
    {
        if (Document is { } document && site != document.Site)
        {
            Edit(new SetSiteCommand(document, site));
        }
    }

    // The properties that show the site of the model, as it changes or another model opens.
    private void ShowSite()
    {
        foreach (string property in (string[])[nameof(TimeOfDay), nameof(Latitude), nameof(NorthAngle), nameof(SunDate),
                     nameof(Cloudiness), nameof(GroundColor), nameof(SkyEnvironment), nameof(TimeOfDayText)])
        {
            OnPropertyChanged(property);
        }
    }

    private static Avalonia.Media.Color ColorOf(Color color) => Avalonia.Media.Color.FromRgb(
        (byte)Math.Round(Math.Clamp(color.R, 0, 1) * 255), (byte)Math.Round(Math.Clamp(color.G, 0, 1) * 255),
        (byte)Math.Round(Math.Clamp(color.B, 0, 1) * 255));

    private static Color ColorOf(Avalonia.Media.Color color) => new(color.R / 255f, color.G / 255f, color.B / 255f);

    /// <summary>The hour of the day that the rendered display mode shows, from 0 to 24.</summary>
    public double TimeOfDay
    {
        get => Site.TimeOfDay;
        set => SetSite(Site with { TimeOfDay = value });
    }

    /// <summary>Where the model is, in degrees north, for the course of the sun.</summary>
    public double Latitude
    {
        get => Site.Latitude;
        set => SetSite(Site with { Latitude = value });
    }

    /// <summary>The direction of north from the Y axis of the model, in degrees counterclockwise.</summary>
    public double NorthAngle
    {
        get => Site.NorthAngle;
        set => SetSite(Site with { NorthAngle = value });
    }

    /// <summary>Whether walking stops at walls and other parts of the model, sliding along them.</summary>
    public bool Collisions
    {
        get => _settings.Collisions;
        set => SetSetting(_settings with { Collisions = value });
    }

    /// <summary>Whether walking follows the ground: it falls off an edge and rises over a low step.</summary>
    public bool Gravity
    {
        get => _settings.Gravity;
        set => SetSetting(_settings with { Gravity = value });
    }

    /// <summary>The day of the sun in the rendered display mode; null for today.</summary>
    public DateTime? SunDate
    {
        get => Site.Date?.ToDateTime(TimeOnly.MinValue);
        set => SetSite(Site with { Date = value is { } day ? DateOnly.FromDateTime(day) : null });
    }

    /// <summary>The cover of clouds in the rendered display mode, from 0, a clear sky, to 1.</summary>
    public double Cloudiness
    {
        get => Site.Cloudiness;
        set => SetSite(Site with { Cloudiness = value });
    }

    /// <summary>The colour of the ground in the rendered display mode.</summary>
    public Avalonia.Media.Color GroundColor
    {
        get => ColorOf(Site.GroundColor);
        set => SetSite(Site with { GroundColor = ColorOf(value) });
    }

    [RelayCommand]
    private void SetSunDateToday() => SunDate = null;

    /// <summary>The widths, in points, of the edges over the faces and of the outlines of the CAD render style.</summary>
    public double EdgeWidth
    {
        get => _settings.EdgeWidth;
        set => SetSetting(_settings with { EdgeWidth = value });
    }

    public double OutlineWidth
    {
        get => _settings.OutlineWidth;
        set => SetSetting(_settings with { OutlineWidth = value });
    }

    // How a person walks, in millimetres and seconds; the look sensitivity in degrees per point.

    public double CollisionRadius
    {
        get => _settings.CollisionRadius;
        set => SetSetting(_settings with { CollisionRadius = value });
    }

    public double EyeHeight
    {
        get => _settings.EyeHeight;
        set => SetSetting(_settings with { EyeHeight = value });
    }

    public double WalkSpeed
    {
        get => _settings.WalkSpeed;
        set => SetSetting(_settings with { WalkSpeed = value });
    }

    public double RunFactor
    {
        get => _settings.RunFactor;
        set => SetSetting(_settings with { RunFactor = value });
    }

    public double WalkFieldOfView
    {
        get => _settings.WalkFieldOfView;
        set => SetSetting(_settings with { WalkFieldOfView = value });
    }

    public double LookSensitivity
    {
        get => _settings.LookSensitivity;
        set => SetSetting(_settings with { LookSensitivity = value });
    }

    /// <summary>How the 3D view lets a person walk.</summary>
    public WalkSettings WalkSettings => new(
        EyeHeight, WalkSpeed, RunFactor, WalkFieldOfView, LookSensitivity * Math.PI / 180, CollisionRadius,
        Gravity);

    // The initial value is applied by the application, once Avalonia is ready.
    /// <summary>
    /// Starts an empty model, to draw in, saved under a name chosen when it is first saved; the changes of the one open
    /// are saved first, or dropped, as asked.
    /// </summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task New()
    {
        if (await ConfirmCloseAsync())
        {
            StartEmpty();
        }
    }

    private void StartEmpty()
    {
        var document = new Document();
        Show(document, DocumentStatistics.Of(document), null);
        StatusMessage = string.Empty;
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task Open()
    {
        if (FileDialogs is null || !await ConfirmCloseAsync())
        {
            return;
        }

        List<FileType> types =
        [
            new("3D models", [.. _formats.Readers.SelectMany(reader => reader.Extensions)]),
            .. _formats.Readers.Select(reader => new FileType(reader.FormatName, reader.Extensions)),
        ];
        string? path = await FileDialogs.OpenAsync("Open a model", types);
        if (path is not null)
        {
            await LoadAsync(path);
        }
    }

    /// <summary>
    /// Brings a model from a file into the open one, as a block placed at the origin of the block being edited, in
    /// place of opening it: see <see cref="ImportCommand"/>.
    /// </summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task Import()
    {
        if (FileDialogs is null)
        {
            return;
        }

        List<FileType> types =
        [
            new("3D models", [.. _formats.Readers.SelectMany(reader => reader.Extensions)]),
            .. _formats.Readers.Select(reader => new FileType(reader.FormatName, reader.Extensions)),
        ];
        string? path = await FileDialogs.OpenAsync("Import a model", types);
        if (path is not null)
        {
            await ImportAsync(path);
        }
    }

    /// <summary>Imports a model from a file into the open one, starting an empty one if there is none.</summary>
    public async Task ImportAsync(string path)
    {
        if (Session is null || Document is null)
        {
            StartEmpty();
        }
        WorkspaceViewModel workspace = ActiveWorkspace;

        string name = Path.GetFileName(path);
        StatusMessage = $"Importing {name}…";
        using CancellationTokenSource cancellation = BeginOperation(saving: false);
        try
        {
            IDocumentReader reader = _formats.ReaderFor(path);
            var warnings = new List<string>();
            IProgress<double> progress = OperationProgressReporter();
            Document imported = await Task.Run(() => reader.Read(path, warnings, progress, cancellation.Token),
                cancellation.Token);
            // Into the block being edited, where the document is worked on.
            var command = new ImportCommand(workspace.Document!, workspace.Context!.Block, imported,
                Path.GetFileNameWithoutExtension(path));
            EndOperation(); // the edit is refused while busy
            if (workspace.Edit(command))
            {
                // Placed at the origin, it is then moved where it goes.
                bool placing = workspace.PlaceAdded([command.Reference], command);
                string place = placing ? " Click where it goes, or press Esc to leave it out." : "";
                StatusMessage = warnings.Count switch
                {
                    0 => $"Imported {name} ({reader.FormatName}).{place}",
                    _ => $"Imported {name} ({reader.FormatName}), with {warnings.Count} warning(s): {warnings[0]}{place}",
                };
                StatusDetails = warnings.Count > 0 ? string.Join(Environment.NewLine, warnings) : null;
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = $"Importing {name} was cancelled.";
        }
        catch (Exception exception)
        {
            StatusMessage = $"Cannot import {name}: {exception.Message}";
        }
        finally
        {
            if (IsBusy)
            {
                EndOperation();
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save()
    {
        if (_path is not null && IsWritable(_path))
        {
            await WriteAsync(_path);
        }
        else
        {
            await SaveAs();
        }
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAs()
    {
        if (FileDialogs is null)
        {
            return;
        }

        IDocumentWriter writer = SaveAsWriter;
        string suggestedName = Path.ChangeExtension(Path.GetFileName(_path) ?? "model", writer.Extensions[0]);
        string? path = await FileDialogs.SaveAsync(
            "Save the model", new FileType(writer.FormatName, writer.Extensions), suggestedName);
        if (path is not null)
        {
            await WriteAsync(path);
        }
    }

    [RelayCommand]
    private void FitAll() => ActiveWorkspace.FitAll();

    [RelayCommand]
    private void ShowView(StandardView view) => ActiveWorkspace.ShowView(view);

    [RelayCommand]
    private void SetDisplayMode(DisplayMode mode) => DisplayMode = mode;

    [RelayCommand]
    private void SetRenderStyle(RenderStyle style) => RenderStyle = style;

    [RelayCommand]
    private void TogglePerspective() => IsPerspective = !IsPerspective;

    [RelayCommand]
    private void ToggleGrid() => IsGridVisible = !IsGridVisible;

    [RelayCommand]
    private void ToggleDark() => IsDark = !IsDark;

    [RelayCommand]
    private void ToggleInspector() => IsInspectorOpen = !IsInspectorOpen;

    [RelayCommand]
    private void ToggleOutline() => IsOutlineExpanded = !IsOutlineExpanded;

    [RelayCommand]
    private void OpenSettings() => IsSettingsOpen = true;

    partial void OnDocumentChanged(Document? oldValue, Document? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.ChangesCommitted -= OnChangesCommitted;
        }
        if (newValue is not null)
        {
            newValue.ChangesCommitted += OnChangesCommitted;
        }
        ShowSite();
    }

    // Once the changes made together are done: the animations first, then the workspaces, which look at them.
    private void OnChangesCommitted(object? sender, IReadOnlyList<DocumentChange> changes)
    {
        Animations.Refresh();
        if (Document is { } document)
        {
            ShowSummary(DocumentStatistics.Of(document));
        }
        if (changes.Any(change => change is SiteChanged))
        {
            ShowSite();
        }
        foreach (WorkspaceViewModel workspace in Workspaces.ToArray())
        {
            workspace.OnChangesCommitted(changes);
        }
    }

    // What the model holds, in the status bar.
    private void ShowSummary(DocumentStatistics statistics)
    {
        if (statistics.Meshes == 0 && statistics.BrepShapes == 0)
        {
            Summary = "Empty model · mm · Z up";
            return;
        }

        bool onlyShapes = statistics.BrepShapes > 0 && statistics.Meshes == 0;
        List<string> summary = [];
        if (!onlyShapes)
        {
            summary.Add($"{Formatting.Count(statistics.Meshes, "mesh", "meshes")} " +
                $"({Formatting.Count(statistics.PlacedMeshes)} placed)");
            summary.Add(Formatting.Count(statistics.PlacedTriangles, "triangle", "triangles"));
        }
        if (statistics.BrepShapes > 0)
        {
            summary.Add($"{Formatting.Count(statistics.BrepShapes, "B-rep shape", "B-rep shapes")} " +
                $"({Formatting.Count(statistics.PlacedBrepShapes)} placed)");
        }
        summary.Add(Formatting.Count(statistics.Materials, "material", "materials"));
        summary.Add("mm");
        summary.Add("Z up");
        Summary = string.Join(" · ", summary);
    }


    private void Show(Document document, DocumentStatistics statistics, string? path)
    {
        _path = path;
        DocumentName = path is null ? "Untitled" : Path.GetFileName(path);
        IsModified = false;
        ShowTitle();

        ShowSummary(statistics);

        if (Session is not null)
        {
            Session.Changed -= OnSessionChanged;
        }
        Session = new EditSession(document);
        Session.Changed += OnSessionChanged;
        foreach (WorkspaceViewModel block in Workspaces.Skip(1).ToArray())
        {
            Remove(block); // of the document closed
        }
        Document = document;
        Animations.Show(document);
        Workspaces[0].Show(Session, document.Root, statistics);
        OnEditingChanged();
    }

    private void OnSessionChanged(object? sender, EventArgs e) => OnEditingChanged();

    private async Task WriteAsync(string path)
    {
        string name = Path.GetFileName(path);
        StatusMessage = $"Saving {name}…";
        Document document = Document!;
        using CancellationTokenSource cancellation = BeginOperation(saving: true);
        try
        {
            IDocumentWriter writer = _formats.WriterFor(path);
            IProgress<double> progress = OperationProgressReporter();
            var warnings = new List<string>();
            await Task.Run(() => writer.Write(document, path, warnings, progress, cancellation.Token), cancellation.Token);
            _path = path;
            DocumentName = name;
            Session?.MarkSaved();
            IsModified = false;
            ShowTitle();
            StatusMessage = warnings.Count == 0
                ? $"Saved {name} ({writer.FormatName})."
                : $"Saved {name} ({writer.FormatName}), with {warnings.Count} warning(s): {warnings[0]}";
            StatusDetails = warnings.Count > 0 ? string.Join(Environment.NewLine, warnings) : null;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = $"Saving {name} was cancelled: the file is as it was.";
        }
        catch (Exception exception)
        {
            // As for opening; a failed writing leaves the file as it was, and the document is still open.
            StatusMessage = $"Cannot save {name}: {exception.Message} The file is as it was.";
        }
        finally
        {
            EndOperation();
        }
    }

    // A glTF file is saved as it is only in the glTF mode; otherwise, as before, in the native format.
    private bool IsWritable(string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        return (UseGlb || !IsGltf(path)) && _formats.Writers.Any(writer => writer.Extensions.Contains(extension));
    }

    private static bool IsGltf(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".glb" or ".gltf";

    // The writer of Save As: glTF in the glTF mode, the native format otherwise.
    private IDocumentWriter SaveAsWriter =>
        _formats.Writers.FirstOrDefault(writer => writer.Extensions.Contains(UseGlb ? ".glb" : ".mtk"))
        ?? _formats.Writers[0];
}
