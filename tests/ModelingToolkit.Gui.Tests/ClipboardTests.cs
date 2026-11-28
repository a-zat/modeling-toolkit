using ModelingToolkit.Core.Editing.Tools;
using ModelingToolkit.Core.IO;
using ModelingToolkit.Core.Model;
using ModelingToolkit.Gui.ViewModels;
using ModelingToolkit.IO.Native;
using ModelingToolkit.Kernel.Occt;

namespace ModelingToolkit.Gui.Tests;

/// <summary>Cut, copy and paste of the entities selected.</summary>
public sealed class ClipboardTests : IDisposable
{
    private readonly OcctKernel _kernel = new();
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mtk");

    public void Dispose() => File.Delete(_path);

    [Fact]
    public async Task A_copy_pasted_follows_the_pointer_selected_as_in_the_3D_view_and_Escape_takes_it_out()
    {
        MainWindowViewModel viewModel = await Open();
        Entity box = viewModel.Document!.Root.Entities[0];
        Assert.False(viewModel.CopyCommand.CanExecute(null));
        Assert.False(viewModel.PasteCommand.CanExecute(null));

        viewModel.ActiveWorkspace.ModelTree.SelectCommand.Execute(new[] { box });
        viewModel.CopyCommand.Execute(null);
        viewModel.PasteCommand.Execute(null);

        Assert.Equal(2, viewModel.Document.Root.Entities.Count);
        Entity pasted = viewModel.Document.Root.Entities[1];
        Assert.Equal("Box", pasted.Name);
        Assert.Equal(box.GetBoundingBox(), pasted.GetBoundingBox());
        Assert.Same(pasted, viewModel.ActiveWorkspace.ModelTree.SelectedNode?.Entity);
        Assert.True(Assert.IsType<SelectTool>(viewModel.ActiveWorkspace.ActiveTool).IsPlacing);
        Assert.Equal([pasted], Assert.Single(viewModel.ActiveWorkspace.SelectedPaths));
        Assert.Contains("Paste", viewModel.UndoTip, StringComparison.Ordinal);

        viewModel.EscapeCommand.Execute(null);
        Assert.Same(box, Assert.Single(viewModel.Document.Root.Entities));
    }

    [Fact]
    public async Task Cut_removes_the_entity_and_paste_puts_it_back()
    {
        MainWindowViewModel viewModel = await Open();
        Entity box = viewModel.Document!.Root.Entities[0];
        viewModel.ActiveWorkspace.ModelTree.SelectCommand.Execute(new[] { box });

        viewModel.CutCommand.Execute(null);
        Assert.Empty(viewModel.Document.Root.Entities);
        viewModel.PasteCommand.Execute(null);

        Assert.Equal(box.GetBoundingBox(), Assert.Single(viewModel.Document.Root.Entities).GetBoundingBox());
    }

    [Fact]
    public async Task Several_entities_selected_are_cut_in_one_step_and_pasted_together_where_they_were_selected()
    {
        MainWindowViewModel viewModel = await Open();
        Entity box = viewModel.Document!.Root.Entities[0];
        var other = new BrepEntity(_kernel, _kernel.MakeBox(10, 10, 10)) { Name = "Small" };
        viewModel.Document.Root.Entities.Add(other);
        ModelTreeViewModel tree = viewModel.ActiveWorkspace.ModelTree;
        tree.SelectAll([[box], [other]], add: false);

        viewModel.CutCommand.Execute(null);
        Assert.Empty(viewModel.Document.Root.Entities);
        Assert.Contains("Cut", viewModel.UndoTip, StringComparison.Ordinal);
        viewModel.PasteCommand.Execute(null);

        Assert.Equal(["Box", "Small"], viewModel.Document.Root.Entities.Select(entity => entity.Name));
        Assert.Equal(box.GetBoundingBox(), viewModel.Document.Root.Entities[0].GetBoundingBox());
        Assert.Equal(2, viewModel.ActiveWorkspace.SelectedPaths.Count);
        Assert.False(Assert.IsType<SelectTool>(viewModel.ActiveWorkspace.ActiveTool).IsPlacing);
        Assert.Contains("2 items", viewModel.StatusMessage, StringComparison.Ordinal);
        viewModel.UndoCommand.Execute(null); // the paste, in one step
        Assert.Empty(viewModel.Document.Root.Entities);
    }

    private async Task<MainWindowViewModel> Open()
    {
        var document = new Document();
        document.Root.Entities.Add(new BrepEntity(_kernel, _kernel.MakeBox(100, 100, 100)) { Name = "Box" });
        new NativeDocumentWriter().Write(document, _path, null, CancellationToken.None);
        var viewModel = new MainWindowViewModel(
            new DocumentFormats([new NativeDocumentReader(_kernel)], []), new NoAppearance(), _kernel);
        await viewModel.LoadAsync(_path);
        return viewModel;
    }

    private sealed class NoAppearance : IAppearance
    {
        public void Apply(bool dark)
        {
        }
    }
}
