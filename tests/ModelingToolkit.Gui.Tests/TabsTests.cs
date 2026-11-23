using Avalonia.Input;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.IO;
using ModelingToolkit.Core.Model;
using ModelingToolkit.Gui.ViewModels;
using ModelingToolkit.Gui.Viewport;
using ModelingToolkit.IO.Native;
using ModelingToolkit.Kernel.Occt;

namespace ModelingToolkit.Gui.Tests;

/// <summary>Blocks opened in tabs of their own, from the 3D view and the outline, and closed.</summary>
public sealed class TabsTests : IDisposable
{
    private readonly OcctKernel _kernel = new();
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mtk");
    private MainWindowViewModel _viewModel = null!;
    private BlockReference _left = null!, _right = null!;
    private BrepEntity _box = null!;

    public void Dispose() => File.Delete(_path);

    private WorkspaceViewModel Model => _viewModel.Workspaces[0];

    [Fact]
    public async Task AClickOnAComponentSelectsItAndADoubleClickOpensItsBlockInATab()
    {
        await OpenParts();
        Assert.False(_viewModel.HasTabs);

        Model.ViewInputCommand.Execute(Click(_left));
        Assert.Equal([_left], Model.ModelTree.SelectedNode?.Path);
        Model.ViewInputCommand.Execute(Click(_left, clicks: 2));

        Assert.True(_viewModel.HasTabs);
        WorkspaceViewModel block = _viewModel.ActiveWorkspace;
        Assert.Same(_left.Block, block.Root);
        Assert.Equal("Part", block.Title);
        Assert.Equal("Model › Left", block.Trail);
        Assert.True(block.CanClose);
        Assert.False(Model.CanClose);
        Assert.True(block.IsActive);
        Assert.False(Model.IsActive);
        Assert.Equal([_left], Model.ModelTree.SelectedNode?.Path); // still selected where it was opened from
    }

    [Fact]
    public async Task InTheTabOfABlockAClickSelectsAnElementOfItsShapesByItsPathFromTheBlock()
    {
        await OpenParts();
        Model.ViewInputCommand.Execute(Click(_left, clicks: 2));
        WorkspaceViewModel block = _viewModel.ActiveWorkspace;
        var face = new ElementReference([_box], ElementKind.Face, 0);

        block.ViewInputCommand.Execute(new ViewportPick([_box], face, default, default, KeyModifiers.None));

        Assert.Equal([face], block.SelectedElements);
        Assert.Empty(Model.SelectedElements);
    }

    [Fact]
    public async Task ABlockHasOneTabWhereverItIsOpenedFrom()
    {
        await OpenParts();
        Model.ViewInputCommand.Execute(Click(_left, clicks: 2));
        WorkspaceViewModel block = _viewModel.ActiveWorkspace;
        _viewModel.ActiveWorkspace = Model;

        Model.ModelTree.OpenCommand!.Execute(Model.ModelTree.Roots[1]); // the right one, of the same block

        Assert.Equal(2, _viewModel.Workspaces.Count);
        Assert.Same(block, _viewModel.ActiveWorkspace);
    }

    [Fact]
    public async Task ClosingATabShowsTheModelAgainWhichStays()
    {
        await OpenParts();
        Model.ViewInputCommand.Execute(Click(_left, clicks: 2));
        WorkspaceViewModel block = _viewModel.ActiveWorkspace;
        Assert.False(Model.ActiveTool.IsActive); // the tool of a tab not shown waits

        _viewModel.CloseCommand.Execute(block);
        _viewModel.CloseCommand.Execute(Model);

        Assert.Same(Model, Assert.Single(_viewModel.Workspaces));
        Assert.Same(Model, _viewModel.ActiveWorkspace);
        Assert.True(Model.IsActive);
        Assert.True(Model.ActiveTool.IsActive);
        Assert.False(_viewModel.HasTabs);
        Assert.Null(block.ModelTree.Model);
    }

    [Fact]
    public async Task WhatIsEditedInTheTabOfABlockIsEditedInEveryPlacementAndUndoneThere()
    {
        await OpenParts();
        Model.ViewInputCommand.Execute(Click(_left, clicks: 2));
        WorkspaceViewModel block = _viewModel.ActiveWorkspace;
        block.ModelTree.SelectCommand.Execute(new Entity[] { _box });

        _viewModel.DeleteCommand.Execute(null);

        Assert.Empty(_left.Block.Entities);
        Assert.Empty(_right.Block.Entities);
        Assert.True(_viewModel.CanUndo);
        _viewModel.UndoCommand.Execute(null);
        Assert.Same(_box, Assert.Single(_right.Block.Entities));
    }

    [Fact]
    public async Task ANewBlockOpensInItsTabAndItsTabClosesWhenTheBlockIsTakenAway()
    {
        await OpenParts();

        Model.ModelTree.AddBlockCommand.Execute(Model.ModelTree.Model);

        WorkspaceViewModel added = _viewModel.ActiveWorkspace;
        Assert.Equal("New block", added.Title);
        Assert.Empty(added.Root!.Entities);
        _viewModel.UndoCommand.Execute(null); // the new block, taken away

        Assert.Same(Model, Assert.Single(_viewModel.Workspaces));
        Assert.Same(Model, _viewModel.ActiveWorkspace);
    }

    [Fact]
    public async Task OpeningAnotherDocumentClosesTheTabsOfTheBlocks()
    {
        await OpenParts();
        Model.ViewInputCommand.Execute(Click(_left, clicks: 2));

        await _viewModel.LoadAsync(_path);

        Assert.Same(Model, Assert.Single(_viewModel.Workspaces));
        Assert.Same(_viewModel.Document!.Root, Model.Root);
    }

    [Fact]
    public async Task TheViewEmphasizesTheNodeSelectedInTheOutline()
    {
        await OpenParts();
        Assert.Null(Model.EmphasizedPath);

        Model.ModelTree.SelectCommand.Execute(new Entity[] { _left, _box });

        Assert.Equal([_left, _box], Model.EmphasizedPath);
    }

    [Fact]
    public async Task TheCountsOfAGeometryFollowItsShapes()
    {
        await OpenParts();
        ModelNodeViewModel geometry = Assert.Single(Model.ModelTree.Roots[0].Children);

        _viewModel.Edit(new Core.Editing.ReplaceShapeCommand("Cylinder", _box, _kernel.MakeCylinder(5, 10)));

        Assert.Equal("1 solid · 3 faces", geometry.Detail);
    }

    [Fact]
    public async Task TheSelectToolIsActiveAndItsHintFollowsThePointer()
    {
        await OpenParts();
        ToolItemViewModel select = Model.Tools[0];
        Assert.Equal(["Select", "Interact"], Model.Tools.Select(tool => tool.Name));
        Assert.True(select.IsActive);
        Assert.Equal("Click an object to select it", Model.ToolHint);
        var changes = new List<string?>();
        Model.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        Model.ViewInputCommand.Execute(Click(_right) with { Kind = ViewportInputKind.Hover });

        Assert.Equal("Click to select Right, double-click to open its block", Model.ToolHint);
        Assert.Contains(nameof(WorkspaceViewModel.ToolHint), changes);
        Assert.Null(Model.ModelTree.SelectedNode); // a hover selects nothing
    }

    [Fact]
    public async Task EscapeClearsTheSelectionAndStaysInTheTab()
    {
        await OpenParts();
        Model.ViewInputCommand.Execute(Click(_left, clicks: 2));
        WorkspaceViewModel block = _viewModel.ActiveWorkspace;
        block.ViewInputCommand.Execute(new ViewportPick([_box], new ElementReference([_box], ElementKind.Face, 0),
            default, default, KeyModifiers.None));

        _viewModel.EscapeCommand.Execute(null);
        _viewModel.EscapeCommand.Execute(null);

        Assert.Empty(block.SelectedElements);
        Assert.Same(block, _viewModel.ActiveWorkspace);
    }

    private ElementReference Face(BlockReference reference) => new([reference, _box], ElementKind.Face, 0);

    private ViewportPick Click(BlockReference reference, int clicks = 1) =>
        new([reference, _box], Face(reference), default, default, KeyModifiers.None, clicks);

    private async Task OpenParts()
    {
        var part = new Block("Part") { Entities = { new BrepEntity(_kernel, _kernel.MakeBox(10, 10, 10)) } };
        var document = new Document();
        document.Blocks.Add(part);
        document.Root.Entities.Add(new BlockReference(part, Transform.Identity) { Name = "Left" });
        document.Root.Entities.Add(new BlockReference(part, Transform.Translation(50, 0, 0)) { Name = "Right" });
        new NativeDocumentWriter().Write(document, _path, null, CancellationToken.None);

        _viewModel = new MainWindowViewModel(
            new DocumentFormats([new NativeDocumentReader(_kernel)], []), new NoAppearance());
        await _viewModel.LoadAsync(_path);
        Document read = _viewModel.Document!;
        _left = (BlockReference)read.Root.Entities[0];
        _right = (BlockReference)read.Root.Entities[1];
        _box = (BrepEntity)_left.Block.Entities[0];
    }

    private sealed class NoAppearance : IAppearance
    {
        public void Apply(bool dark)
        {
        }
    }
}
