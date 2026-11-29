using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using ModelingToolkit.Gui.ViewModels;

namespace ModelingToolkit.Gui.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // Digits typed outside the fields go to the measurement field, as the value of the active tool.
        AddHandler(TextInputEvent, OnTextTyped, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnKeyPressed, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnQuitPressed, RoutingStrategies.Tunnel);
        AddHandler(GotFocusEvent, (_, e) => Typing(e.Source is TextBox), RoutingStrategies.Bubble);
        AddHandler(LostFocusEvent, (_, _) => Typing(false), RoutingStrategies.Bubble);
        // A model file dropped on the window is imported, as with File › Import.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    // The first file dropped that can be imported; one at a time, since each is then placed with a click.
    private string? DroppedModel(DragEventArgs e) =>
        DataContext is MainWindowViewModel viewModel
            ? e.DataTransfer.TryGetFiles()?.Select(file => file.TryGetLocalPath())
                .FirstOrDefault(path => path is not null && viewModel.CanImport(path))
            : null;

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DroppedModel(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (DroppedModel(e) is { } path && DataContext is MainWindowViewModel viewModel)
        {
            e.Handled = true;
            Activate();
            await viewModel.ImportAsync(path);
        }
    }

    private void Typing(bool typing)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.IsTypingInField = typing;
        }
    }

    // Tab, outside the fields, passes between the move and rotate tools, keeping the point taken.
    private void OnKeyPressed(object? sender, KeyEventArgs e)
    {
        // In a field, they delete text, never the selection.
        if (e.Key is Key.Delete or Key.Back && e.Source is not TextBox &&
            e.KeyModifiers is KeyModifiers.None or KeyModifiers.Meta or KeyModifiers.Control &&
            DataContext is MainWindowViewModel deleting && deleting.DeleteCommand.CanExecute(null))
        {
            deleting.DeleteCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.None && e.Source is not TextBox &&
            DataContext is MainWindowViewModel viewModel && viewModel.ActiveWorkspace.SwitchMoveRotate())
        {
            e.Handled = true;
        }
    }

    private void OnTextTyped(object? sender, TextInputEventArgs e)
    {
        // X, Y and Z typed outside the fields lock the axis, as the arrows do.
        if (e.Source is not TextBox && e.Text is [var letter] && char.ToUpperInvariant(letter) is 'X' or 'Y' or 'Z' &&
            DataContext is MainWindowViewModel axes)
        {
            axes.PressToolKeyCommand.Execute(char.ToUpperInvariant(letter) switch
            {
                'X' => Core.Editing.Tools.ToolKey.Right,
                'Y' => Core.Editing.Tools.ToolKey.Left,
                _ => Core.Editing.Tools.ToolKey.Up,
            });
            e.Handled = true;
            return;
        }
        if (e.Source is TextBox || string.IsNullOrEmpty(e.Text) || !(char.IsDigit(e.Text[0]) || e.Text[0] is '.' or ',' or '-'))
        {
            return;
        }
        if (this.GetVisualDescendants().OfType<StatusBarView>().FirstOrDefault() is { } statusBar &&
            statusBar.TakeTyping(e.Text))
        {
            e.Handled = true;
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.FileDialogs = new StorageProviderFileDialogs(this);
            viewModel.ShowSimplify = simplify => new SimplifyWindow { DataContext = simplify }.ShowDialog(this);
            viewModel.AskToSave = name => new SaveChangesWindow(name).ShowDialog<SaveChoice>(this);
            viewModel.ActiveWorkspace.ModelTree.ConfirmDelete = (what, count) => new ConfirmDeleteWindow(what, count).ShowDialog<bool>(this);
        }
    }

    private bool _closeConfirmed;

    // Control and Q leave at once, without waiting for what is open or asking to save: the key of a quick exit.
    private void OnQuitPressed(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Q && e.KeyModifiers == KeyModifiers.Control)
        {
            _closeConfirmed = true;
            e.Handled = true;
            Close();
        }
    }

    // Closing while a file is opened or saved waits for it (see WhenIdleAsync), then asks to save the changes.
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel && !_closeConfirmed && DataContext is MainWindowViewModel viewModel &&
            (viewModel.IsBusy || viewModel is { AsksToSaveOnClose: true, IsModified: true }))
        {
            e.Cancel = true;
            _ = ConfirmCloseAsync(viewModel);
        }
    }

    private async Task ConfirmCloseAsync(MainWindowViewModel viewModel)
    {
        if (viewModel.IsBusy)
        {
            await viewModel.WhenIdleAsync();
        }
        if (await viewModel.ConfirmCloseAsync())
        {
            _closeConfirmed = true;
            Close();
        }
    }

    private void OnPaletteOpened(object? sender, EventArgs e) => Palette.TakeKeyboard();
}
