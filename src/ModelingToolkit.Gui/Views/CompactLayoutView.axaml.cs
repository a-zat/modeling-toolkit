using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using ModelingToolkit.Gui.ViewModels;
using ModelingToolkit.Gui.Viewport;

namespace ModelingToolkit.Gui.Views;

public partial class CompactLayoutView : UserControl
{
    private readonly CollapsibleColumn _inspectorColumn;
    private readonly CollapsibleRow _outlineRow;
    private readonly Dictionary<WorkspaceViewModel, ViewportView> _views = [];
    private MainWindowViewModel? _viewModel;

    public CompactLayoutView()
    {
        InitializeComponent();
        _inspectorColumn = new CollapsibleColumn(Panels.ColumnDefinitions[3]);
        // Set here rather than bound, which the popup might not have yet when it opens.
        TimeOfDayPopup.PlacementTarget = Views;
        Views.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty)
            {
                PlaceTimeOfDay();
            }
        };
        _outlineRow = new CollapsibleRow(Inspector.RowDefinitions[1], Inspector.RowDefinitions[3]);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _viewModel = DataContext as MainWindowViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnPanelsChanged;
            _viewModel.Workspaces.CollectionChanged += OnWorkspacesChanged;
            ShowWorkspaces();
            UpdatePanels(_viewModel);
        }
        UpdateTimeOfDay();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnPanelsChanged;
            _viewModel.Workspaces.CollectionChanged -= OnWorkspacesChanged;
            _viewModel = null;
        }
        ShowWorkspaces();
        TimeOfDayPopup.IsOpen = false;
    }

    private void OnWorkspacesChanged(object? sender, NotifyCollectionChangedEventArgs e) => ShowWorkspaces();

    // A 3D view for each workspace open, made when it opens and dropped when it closes, with its viewer.
    private void ShowWorkspaces()
    {
        IReadOnlyList<WorkspaceViewModel> open = _viewModel?.Workspaces ?? [];
        foreach (WorkspaceViewModel closed in _views.Keys.Except(open).ToArray())
        {
            ViewportView view = _views[closed];
            view.MenuRequested -= OnViewportContextRequested;
            Views.Children.Remove(view);
            _views.Remove(closed);
            if (ReferenceEquals(closed.Camera, view))
            {
                closed.Camera = null;
            }
        }
        foreach (WorkspaceViewModel workspace in open.Where(workspace => !_views.ContainsKey(workspace)))
        {
            var view = (ViewportView)((IDataTemplate)Resources["WorkspaceView"]!).Build(workspace)!;
            view.DataContext = workspace;
            view.MenuRequested += OnViewportContextRequested;
            workspace.Camera = view;
            _views[workspace] = view;
            Views.Children.Add(view);
        }
    }

    // A popup stays where it was opened when the 3D view changes size, as when the inspector closes: it is opened again.
    private void PlaceTimeOfDay()
    {
        if (TimeOfDayPopup.IsOpen)
        {
            TimeOfDayPopup.Close();
            TimeOfDayPopup.Open();
        }
    }

    private void UpdateTimeOfDay() => TimeOfDayPopup.IsOpen = _viewModel is { IsRendered: true };

    private void OnPanelsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.IsInspectorOpen) or nameof(MainWindowViewModel.IsOutlineExpanded))
        {
            UpdatePanels(_viewModel!);
        }
        else if (e.PropertyName is nameof(MainWindowViewModel.IsRendered))
        {
            UpdateTimeOfDay();
        }
    }

    // The grid keeps the space of hidden columns and rows: they are given none, and their size back when shown.
    private void UpdatePanels(MainWindowViewModel viewModel)
    {
        _inspectorColumn.Show(viewModel.IsInspectorOpen);
        _outlineRow.Show(viewModel.IsOutlineExpanded);
    }

    // A menu of what can be done with what was right-clicked, at the pointer, in the workspace of the view.
    private void OnViewportContextRequested(object? sender, ViewportPick pick)
    {
        if (sender is not ViewportView { DataContext: WorkspaceViewModel workspace } view ||
            workspace.ContextActions(pick) is not { Count: > 0 } actions)
        {
            return;
        }
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        foreach (ContextAction action in actions)
        {
            menu.Items.Add(action.IsSeparator
                ? new Separator()
                : new MenuItem
                {
                    Header = action.Header,
                    Command = action.Command,
                    CommandParameter = action.Parameter,
                    InputGesture = action.Gesture is { } gesture ? KeyGesture.Parse(Gesture(gesture)) : null,
                });
        }
        menu.Open(view);
    }

    // The keys as Avalonia names them, from the symbols the menu shows.
    private static string Gesture(string symbols) => symbols
        .Replace("⇧", "Shift+", StringComparison.Ordinal)
        .Replace("⌘", "Meta+", StringComparison.Ordinal)
        .Replace("⌫", "Back", StringComparison.Ordinal);
}
