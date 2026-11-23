using Avalonia.Controls;
using ModelingToolkit.Gui.ViewModels;

namespace ModelingToolkit.Gui.Views;

public partial class SaveBlockWindow : Window
{
    public SaveBlockWindow() : this("the block", [])
    {
    }

    public SaveBlockWindow(string name, IReadOnlyList<string> breaks)
    {
        InitializeComponent();
        Question.Text = $"Saving {name} changes the model:";
        Breaks.ItemsSource = breaks;
        Save.Click += (_, _) => Close(BlockSaveChoice.Save);
        Discard.Click += (_, _) => Close(BlockSaveChoice.Discard);
        Back.Click += (_, _) => Close(BlockSaveChoice.BackToDraft);
    }
}
