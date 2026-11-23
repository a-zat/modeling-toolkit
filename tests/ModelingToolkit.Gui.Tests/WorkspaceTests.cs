using Avalonia.Input;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.IO;
using ModelingToolkit.Core.Model;
using ModelingToolkit.Gui.ViewModels;
using ModelingToolkit.Gui.Viewport;
using ModelingToolkit.IO.Native;
using ModelingToolkit.Kernel.Occt;

namespace ModelingToolkit.Gui.Tests;

/// <summary>A workspace shows a block of the document, the model or another: its outline, its selection, its edits.</summary>
public sealed class WorkspaceTests : IDisposable
{
    private readonly OcctKernel _kernel = new();
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mtk");
    private MainWindowViewModel _viewModel = null!;
    private Block _part = null!;
    private BrepEntity _box = null!;

    public void Dispose() => File.Delete(_path);

    [Fact]
    public async Task TheModelIsTheRootOfTheWorkspaceOfADocumentOpened()
    {
        await OpenParts();
        WorkspaceViewModel workspace = _viewModel.ActiveWorkspace;

        Assert.Same(_viewModel.Document!.Root, workspace.Root);
        Assert.Same(workspace.Root, workspace.Context!.Root);
        Assert.Equal("Project", workspace.Properties.Kind);
    }

    [Fact]
    public async Task AWorkspaceOfABlockShowsAndEditsThatBlockAlone()
    {
        await OpenParts();
        WorkspaceViewModel workspace = _viewModel.ActiveWorkspace;

        workspace.Show(_viewModel.Session!, _part, DocumentStatistics.Of(_viewModel.Document!));

        Assert.Same(_part, workspace.Root);
        Assert.Same(_part, workspace.Context!.Block);
        Assert.Equal(Transform.Identity, workspace.Context.Placement); // in its own coordinates
        ModelNodeViewModel root = workspace.ModelTree.Model!;
        Assert.True(root.IsRoot);
        Assert.Same(_part, root.Block);
        Assert.Equal([[_box]], root.Children.Select(node => node.Path));
        Assert.Equal("Block", workspace.Properties.Kind);

        // A click picks the box by its path from the block, as the view of the block gives it.
        workspace.ViewInputCommand.Execute(new ViewportPick([_box], new ElementReference([_box], ElementKind.Face, 0),
            default, default, KeyModifiers.None));
        Assert.Equal([new ElementReference([_box], ElementKind.Face, 0)], workspace.SelectedElements);

        workspace.ViewInputCommand.Execute(new ViewportPick([_box], null, default, default, KeyModifiers.None));
        Assert.Equal([_box], workspace.ModelTree.SelectedNode?.Path);
        _viewModel.DeleteCommand.Execute(null);

        Assert.Empty(_part.Entities); // of both its placements
        Assert.Empty(root.Children);
    }

    [Fact]
    public async Task ABlockRenamedFromTheRootOfItsOutlineKeepsItsPlacements()
    {
        await OpenParts();
        WorkspaceViewModel workspace = _viewModel.ActiveWorkspace;
        workspace.Show(_viewModel.Session!, _part, DocumentStatistics.Of(_viewModel.Document!));

        workspace.Properties.EditedName = "Cube";

        Assert.Equal("Cube", _part.Name);
        Assert.Equal("Cube", workspace.ModelTree.Model!.Name);
        Assert.Equal("Model", _viewModel.Document!.Root.Name);
    }

    private async Task OpenParts()
    {
        var part = new Block("Part") { Entities = { new BrepEntity(_kernel, _kernel.MakeBox(10, 10, 10)) } };
        var document = new Document();
        document.Blocks.Add(part);
        document.Root.Entities.Add(new BlockReference(part, Transform.Identity) { Name = "Left" });
        document.Root.Entities.Add(new BlockReference(part, Transform.Translation(50, 0, 0)) { Name = "Right" });
        new NativeDocumentWriter().Write(document, _path, null, CancellationToken.None);

        _viewModel = new MainWindowViewModel(
            new DocumentFormats([new NativeDocumentReader(_kernel)], []), new NoAppearance(), _kernel);
        await _viewModel.LoadAsync(_path);
        _part = _viewModel.Document!.Blocks.Single();
        _box = (BrepEntity)_part.Entities[0];
    }

    private sealed class NoAppearance : IAppearance
    {
        public void Apply(bool dark)
        {
        }
    }
}
