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
            new("Save Block", SaveBlockCommand),
            new("Discard Block Changes", DiscardBlockCommand),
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

    // The session that edits a document: that of the file, or that of the draft whose copy it is.
    private EditSession? SessionOf(Document? document) =>
        document is null ? null
        : ReferenceEquals(document, Document) ? Session
        : Workspaces.FirstOrDefault(workspace => ReferenceEquals(workspace.Draft?.Copy, document))?.Session;

    // Shows a workspace, made by a function, in a tab of its own.
    private void Add(WorkspaceViewModel workspace)
    {
        Workspaces.Add(workspace);
        OnPropertyChanged(nameof(HasTabs));
        ActiveWorkspace = workspace;
    }

    /// <summary>
    /// Opens a block, of the document or of the copy of another block, in a tab of its own, or shows the tab it is open
    /// in: on a copy saved into its document by Save Block, or on the block itself when the edits apply at once.
    /// </summary>
    /// <param name="trail">Where it is opened from, by name, for the label of its tab: "Model › Room › Table".</param>
    public void Open(Block block, string trail)
    {
        ArgumentNullException.ThrowIfNull(block);
        if (Workspaces.FirstOrDefault(open => ReferenceEquals(open.Block, block)) is { } shown)
        {
            ActiveWorkspace = shown;
            return;
        }
        if (block.Document is not { } document || SessionOf(document) is not { } session)
        {
            return;
        }
        WorkspaceViewModel workspace = NewWorkspace();
        workspace.Trail = trail;
        if (AppliesBlockEditsAtOnce)
        {
            workspace.Show(session, block, DocumentStatistics.Of(document, block));
        }
        else
        {
            workspace.Show(new BlockDraft(document, block));
        }
        Add(workspace);
    }

    /// <summary>
    /// Starts a new block, with a reference to it at the origin of a block, the model or another: it opens empty in a
    /// tab of its own, added when it is saved, or at once when the edits apply at once.
    /// </summary>
    /// <param name="trail">Where it is made from, by name: "Model › Room".</param>
    public void NewBlock(Block into, string trail)
    {
        ArgumentNullException.ThrowIfNull(into);
        if (into.Document is not { } document || SessionOf(document) is not { } session || IsBusy)
        {
            return;
        }
        const string name = "New block";
        if (AppliesBlockEditsAtOnce)
        {
            var command = new NewBlockCommand(document, into, name);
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
            return;
        }
        WorkspaceViewModel workspace = NewWorkspace();
        workspace.Trail = $"{trail} › {name}";
        workspace.Show(BlockDraft.ForNew(document, into, name));
        Add(workspace);
    }

    /// <summary>Whether the project, or the draft of a block open, has changes not saved.</summary>
    public bool HasChangesToSave => IsModified || Workspaces.Any(workspace => workspace.Draft is { IsModified: true });

    /// <summary>Whether the tab shown has a draft with changes to save into the model.</summary>
    public bool CanSaveBlock => ActiveWorkspace.Draft is { IsModified: true } && !IsBusy;

    /// <summary>Whether the tab shown edits a draft, which Save Block and Discard Changes act on.</summary>
    public bool HasDraft => ActiveWorkspace.Draft is not null;

    /// <summary>
    /// Asks what to do with a block whose saving breaks something in the model, given its name and what breaks, one
    /// line each.
    /// </summary>
    public Func<string, IReadOnlyList<string>, Task<BlockSaveChoice>>? AskToSaveBlock { get; set; }

    /// <summary>
    /// Saves the draft of the tab shown into its document, as one step to undo there; when that would break something,
    /// what is asked first.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSaveBlock))]
    private async Task SaveBlock() => await SaveBlockAsync(ActiveWorkspace);

    // Whether the draft of a workspace is saved, or was dropped as asked; false when it was not, as asked or refused.
    private async Task<bool> SaveBlockAsync(WorkspaceViewModel workspace)
    {
        if (workspace.Draft is not { } draft || SessionOf(draft.Document) is not { } session)
        {
            return false;
        }
        string name = draft.Copy.Root.Name;
        if (draft.Breaks() is { Count: > 0 } breaks && AskToSaveBlock is { } ask)
        {
            switch (await ask(name, breaks))
            {
                case BlockSaveChoice.Discard:
                    Discard(workspace);
                    return true;
                case BlockSaveChoice.Save:
                    break;
                default:
                    return false;
            }
        }
        try
        {
            draft.Save(session);
        }
        catch (Exception exception) when (exception is EditRefusedException or InvalidOperationException)
        {
            StatusMessage = $"{name} could not be saved: {exception.Message}";
            return false;
        }
        StatusMessage = $"{name} saved into the model.";
        OnEditingChanged();
        return true;
    }

    /// <summary>Drops the changes of the draft of the tab shown: a block is shown again as it is in the model, a new block closed.</summary>
    [RelayCommand]
    private void DiscardBlock() => Discard(ActiveWorkspace);

    private void Discard(WorkspaceViewModel workspace)
    {
        if (workspace.Draft is not { } draft)
        {
            return;
        }
        foreach (WorkspaceViewModel opened in OpenedFrom(workspace))
        {
            Remove(opened); // on the copy dropped
        }
        if (draft.Original is { } block)
        {
            workspace.Show(new BlockDraft(draft.Document, block));
        }
        else
        {
            Remove(workspace);
        }
        OnEditingChanged();
    }

    // The tabs of the blocks of the copy of a draft, and those opened from them.
    private List<WorkspaceViewModel> OpenedFrom(WorkspaceViewModel workspace) =>
        workspace.Draft is not { } draft ? [] :
        [.. Workspaces.Where(open => ReferenceEquals(open.Source, draft.Copy)).SelectMany(open => OpenedFrom(open).Append(open))];

    /// <summary>
    /// Closes the tab of a block, and those opened from it, asking for each with changes whether to save them first; the
    /// model stays. The model is shown if the tab was the one shown.
    /// </summary>
    [RelayCommand]
    private Task Close(WorkspaceViewModel? workspace) => workspace is null ? Task.CompletedTask : CloseAsync(workspace);

    // Whether the tab is closed: false when the question is cancelled, or saving goes back to the draft.
    private async Task<bool> CloseAsync(WorkspaceViewModel workspace)
    {
        if (!workspace.CanClose || !Workspaces.Contains(workspace))
        {
            return false;
        }
        foreach (WorkspaceViewModel opened in OpenedFrom(workspace))
        {
            if (!await CloseAsync(opened))
            {
                return false;
            }
        }
        if (workspace.Draft is { IsModified: true } draft && AskToSave is { } ask)
        {
            ActiveWorkspace = workspace;
            switch (await ask(draft.Copy.Root.Name))
            {
                case SaveChoice.Save when !await SaveBlockAsync(workspace):
                    return false;
                case SaveChoice.Save or SaveChoice.DontSave:
                    break;
                default:
                    return false;
            }
        }
        Remove(workspace);
        return true;
    }

    // Takes a tab away, with those opened from it, showing the model if it was the one shown.
    private void Remove(WorkspaceViewModel workspace)
    {
        if (ReferenceEquals(workspace, Workspaces[0]) || !Workspaces.Contains(workspace))
        {
            return;
        }
        foreach (WorkspaceViewModel opened in OpenedFrom(workspace))
        {
            Remove(opened);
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
    public bool CanCopy => WorkSession is not null && !IsBusy && ActiveWorkspace.ModelTree.SelectedNode?.Entity is not null;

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
            ActiveWorkspace.ModelTree.SelectedNode?.Entity is not null);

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
        _clipboard.Copy(WorkSession!.Document, [.. ActiveWorkspace.ModelTree.SelectedTargets().Select(node => node.Path)]);
        OnEditingChanged();
    }

    /// <summary>Copies the entities selected and deletes them, in one step.</summary>
    [RelayCommand(CanExecute = nameof(CanCopy))]
    private void Cut()
    {
        List<ModelNodeViewModel> targets = ActiveWorkspace.ModelTree.SelectedTargets();
        _clipboard.Copy(WorkSession!.Document, [.. targets.Select(node => node.Path)]);
        Edit(new CompositeCommand("Cut",
            [.. ModelTreeViewModel.InBlockOrder(targets).Select(node => new DeleteCommand(node.Entity!))]));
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
        OnPropertyChanged(nameof(CanSaveBlock));
        OnPropertyChanged(nameof(HasDraft));
        SaveBlockCommand.NotifyCanExecuteChanged();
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
    /// Whether the project can be closed: the tabs of its blocks are closed, their changes saved into the model or
    /// dropped as asked, and it has no changes, or they are saved or dropped as asked; false when a question is
    /// cancelled, or the project is not saved after all.
    /// </summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        if (!AsksToSaveOnClose)
        {
            return true;
        }
        // The blocks first, which may be saved into the model.
        foreach (WorkspaceViewModel block in Workspaces.Skip(1).Reverse().ToArray())
        {
            if (Workspaces.Contains(block) && !await CloseAsync(block))
            {
                return false;
            }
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

    [ObservableProperty]
    public partial bool IsDark { get; set; }

    // How the 3D view shows the document.

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShaded), nameof(IsShadedWithEdges), nameof(IsWireframe), nameof(IsRendered))]
    public partial DisplayMode DisplayMode { get; set; }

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
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStandardRenderStyle), nameof(IsCadRenderStyle))]
    public partial RenderStyle RenderStyle { get; set; }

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
    [ObservableProperty]
    public partial bool IsPerspective { get; set; }

    /// <summary>Whether, while walking, a yellow dot marks what can be used: what opens or closes, where to sit.</summary>
    [ObservableProperty]
    public partial bool ShowsUsable { get; set; }


    /// <summary>Whether the grid on the ground and the axes through the origin are shown.</summary>
    [ObservableProperty]
    public partial bool IsGridVisible { get; set; }

    /// <summary>Whether the 3D view tints what is under the pointer; what is found there is used either way.</summary>
    [ObservableProperty]
    public partial bool HighlightsHover { get; set; }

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
    [ObservableProperty]
    public partial bool UseGlb { get; set; }

    /// <summary>
    /// Whether a block opened in its tab is edited in the model at once, rather than in a copy that Save Block saves
    /// into it; for the tabs opened from then on.
    /// </summary>
    [ObservableProperty]
    public partial bool AppliesBlockEditsAtOnce { get; set; }

    /// <summary>
    /// Whether the 3D view turns with the middle button and pans with Shift and it, as with a mouse, a drag with the
    /// left button selecting in a window; otherwise, as on a trackpad, the left button turns it, a drag with Command
    /// selects in a window.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OrbitKeys), nameof(WindowKeys), nameof(PanKeys))]
    public partial bool OrbitsWithMiddleButton { get; set; }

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
    public Core.Editing.Tools.SnapKinds Snaps { get; private set; } = Core.Editing.Tools.SnapKinds.All;

    private void OnSnapOptionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        Snaps = SnapOptions.Where(option => option.IsOn)
            .Aggregate(Core.Editing.Tools.SnapKinds.None, (all, option) => all | option.Kind);
        OnPropertyChanged(nameof(Snaps));
    }

    private void ApplySettings(AppSettings settings)
    {
        _applyingSettings = true;
        try
        {
            _settings = settings;
            UseGlb = settings.UseGlb;
            AppliesBlockEditsAtOnce = settings.ApplyBlockEditsAtOnce;
            OrbitsWithMiddleButton = settings.MiddleButtonOrbits;
            foreach (SnapOptionViewModel option in SnapOptions)
            {
                option.IsOn = settings.Snaps.HasFlag(option.Kind);
            }
            IsDark = settings.DarkTheme;
            RenderStyle = settings.RenderStyle;
            DisplayMode = settings.DisplayMode;
            IsPerspective = settings.Perspective;
            IsGridVisible = settings.Grid;
            HighlightsHover = settings.HoverHighlight;
            TimeOfDay = Math.Clamp(settings.TimeOfDay, 0, 24);
            Latitude = Math.Clamp(settings.Latitude, -90, 90);
            NorthAngle = settings.NorthAngle;
            SunDate = settings.SunDate?.ToDateTime(TimeOnly.MinValue);
            Cloudiness = Math.Clamp(settings.Cloudiness, 0, 1);
            GroundColor = Avalonia.Media.Color.TryParse(settings.GroundColor, out Avalonia.Media.Color ground)
                ? Avalonia.Media.Color.FromRgb(ground.R, ground.G, ground.B) : ViewEnvironment.Lawn;
            EdgeWidth = Math.Clamp(settings.EdgeWidth, 0.25, 10);
            OutlineWidth = Math.Clamp(settings.OutlineWidth, 0.25, 10);
            Collisions = settings.Collisions;
            Gravity = settings.Gravity;
            ShowsUsable = settings.ShowUsable;
            CollisionRadius = Math.Clamp(settings.CollisionRadius, 50, 1000);
            EyeHeight = Math.Clamp(settings.EyeHeight, 500, 3000);
            WalkSpeed = Math.Clamp(settings.WalkSpeed, 100, 10000);
            RunFactor = Math.Clamp(settings.RunFactor, 1, 10);
            WalkFieldOfView = Math.Clamp(settings.WalkFieldOfView, 10, 120);
            LookSensitivity = Math.Clamp(settings.LookSensitivity, 0.01, 2);
        }
        finally
        {
            _applyingSettings = false;
        }
    }

    // The settings changed in the interface are written at once.
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_applyingSettings || _settingsStore is null || e.PropertyName is not (nameof(UseGlb)
                or nameof(AppliesBlockEditsAtOnce) or nameof(OrbitsWithMiddleButton) or nameof(Snaps) or nameof(IsDark)
                or nameof(RenderStyle) or nameof(DisplayMode) or nameof(IsPerspective) or nameof(IsGridVisible)
                or nameof(HighlightsHover)
                or nameof(TimeOfDay) or nameof(Latitude) or nameof(NorthAngle) or nameof(Collisions) or nameof(Gravity) or nameof(ShowsUsable)
                or nameof(SunDate) or nameof(Cloudiness) or nameof(GroundColor) or nameof(EdgeWidth) or nameof(OutlineWidth)
                or nameof(CollisionRadius) or nameof(EyeHeight) or nameof(WalkSpeed) or nameof(RunFactor)
                or nameof(WalkFieldOfView) or nameof(LookSensitivity)))
        {
            return;
        }
        _settings = _settings with
        {
            UseGlb = UseGlb, ApplyBlockEditsAtOnce = AppliesBlockEditsAtOnce, MiddleButtonOrbits = OrbitsWithMiddleButton,
            Snaps = Snaps, DarkTheme = IsDark, RenderStyle = RenderStyle, DisplayMode = DisplayMode,
            Perspective = IsPerspective, Grid = IsGridVisible, HoverHighlight = HighlightsHover, TimeOfDay = TimeOfDay, Latitude = Latitude,
            NorthAngle = NorthAngle, Collisions = Collisions, Gravity = Gravity, ShowUsable = ShowsUsable, SunDate = SunDate is { } day ? DateOnly.FromDateTime(day) : null,
            Cloudiness = Cloudiness, GroundColor = $"#{GroundColor.R:X2}{GroundColor.G:X2}{GroundColor.B:X2}",
            EdgeWidth = EdgeWidth, OutlineWidth = OutlineWidth, CollisionRadius = CollisionRadius,
            EyeHeight = EyeHeight, WalkSpeed = WalkSpeed, RunFactor = RunFactor, WalkFieldOfView = WalkFieldOfView,
            LookSensitivity = LookSensitivity,
        };
        _settingsStore.Save(_settings);
    }

    /// <summary>The hour of the day that the rendered display mode shows, from 0 to 24.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SkyEnvironment), nameof(TimeOfDayText))]
    public partial double TimeOfDay { get; set; }

    /// <summary>Where the model is, in degrees north, for the course of the sun.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SkyEnvironment))]
    public partial double Latitude { get; set; }

    /// <summary>The direction of north from the Y axis of the model, in degrees counterclockwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SkyEnvironment))]
    public partial double NorthAngle { get; set; }

    /// <summary>Whether walking stops at walls and other parts of the model, sliding along them.</summary>
    [ObservableProperty]
    public partial bool Collisions { get; set; }

    /// <summary>Whether walking follows the ground: it falls off an edge and rises over a low step.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WalkSettings))]
    public partial bool Gravity { get; set; }

    /// <summary>The day of the sun in the rendered display mode; null for today.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SkyEnvironment))]
    public partial DateTime? SunDate { get; set; }

    /// <summary>The cover of clouds in the rendered display mode, from 0, a clear sky, to 1.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SkyEnvironment))]
    public partial double Cloudiness { get; set; }

    /// <summary>The colour of the ground in the rendered display mode.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SkyEnvironment))]
    public partial Avalonia.Media.Color GroundColor { get; set; }

    [RelayCommand]
    private void SetSunDateToday() => SunDate = null;

    /// <summary>The widths, in points, of the edges over the faces and of the outlines of the CAD render style.</summary>
    [ObservableProperty]
    public partial double EdgeWidth { get; set; }

    [ObservableProperty]
    public partial double OutlineWidth { get; set; }

    // How a person walks, in millimetres and seconds; the look sensitivity in degrees per point.

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WalkSettings))]
    public partial double CollisionRadius { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WalkSettings))]
    public partial double EyeHeight { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WalkSettings))]
    public partial double WalkSpeed { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WalkSettings))]
    public partial double RunFactor { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WalkSettings))]
    public partial double WalkFieldOfView { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WalkSettings))]
    public partial double LookSensitivity { get; set; }

    /// <summary>How the 3D view lets a person walk.</summary>
    public WalkSettings WalkSettings => new(
        EyeHeight, WalkSpeed, RunFactor, WalkFieldOfView, LookSensitivity * Math.PI / 180, CollisionRadius,
        Gravity);

    // The initial value is applied by the application, once Avalonia is ready.
    partial void OnIsDarkChanged(bool value)
    {
        if (_initialized)
        {
            ApplyAppearance();
        }
    }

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

    // The animations follow a change of the document before the workspaces, which subscribe after, look at them.
    partial void OnDocumentChanged(Document? oldValue, Document? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.Changed -= OnDocumentEdited;
        }
        if (newValue is not null)
        {
            newValue.Changed += OnDocumentEdited;
        }
    }

    private void OnDocumentEdited(object? sender, DocumentChange change)
    {
        Animations.Refresh();
        if (Document is { } document)
        {
            ShowSummary(DocumentStatistics.Of(document));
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
            await Task.Run(() =>
            {
                if (writer is Kernel.Occt.IO.GltfWriter gltf)
                {
                    gltf.Write(document, path, warnings, progress, cancellation.Token);
                }
                else
                {
                    writer.Write(document, path, progress, cancellation.Token);
                }
            }, cancellation.Token);
            _path = path;
            DocumentName = name;
            Session?.MarkSaved();
            IsModified = false;
            ShowTitle();
            StatusMessage = warnings.Count == 0
                ? $"Saved {name} ({writer.FormatName})."
                : $"Saved {name} ({writer.FormatName}), with {warnings.Count} warning(s): {warnings[0]}";
            // The file holds the model: the drafts of the blocks are saved into it by Save Block.
            if (Workspaces.Count(workspace => workspace.Draft is { IsModified: true }) is > 0 and var drafts)
            {
                StatusMessage += drafts == 1
                    ? " A block open has changes not saved into the model: Save Block saves them."
                    : $" {drafts} blocks open have changes not saved into the model: Save Block saves them.";
            }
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
