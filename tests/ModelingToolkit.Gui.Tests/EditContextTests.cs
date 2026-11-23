using Avalonia.Input;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.IO;
using ModelingToolkit.Core.Model;
using ModelingToolkit.Gui.ViewModels;
using ModelingToolkit.Gui.Viewport;
using ModelingToolkit.IO.Native;
using ModelingToolkit.Kernel.Occt;

namespace ModelingToolkit.Gui.Tests;

/// <summary>Entering the blocks of references and leaving them, from the 3D view, the model tree and the keyboard.</summary>
public sealed class EditContextTests : IDisposable
{
    private readonly OcctKernel _kernel = new();
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mtk");
    private MainWindowViewModel _viewModel = null!;
    private BlockReference _left = null!, _right = null!;
    private BrepEntity _box = null!;

    public void Dispose() => File.Delete(_path);

    [Fact]
    public async Task AClickOnAReferenceSelectsItAndADoubleClickEntersIt()
    {
        await OpenParts();

        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(Click(_left));
        Assert.Equal([_left], _viewModel.ActiveWorkspace.ModelTree.SelectedNode?.Path);
        Assert.Empty(_viewModel.ActiveWorkspace.SelectedElements);
        Assert.False(_viewModel.ActiveWorkspace.IsEditingBlock);

        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(Click(_left, clicks: 2));

        Assert.True(_viewModel.ActiveWorkspace.IsEditingBlock);
        Assert.Equal("Left", _viewModel.ActiveWorkspace.ContextName);
        Assert.Equal([_left], _viewModel.ActiveWorkspace.Context!.Path);
        Assert.Null(_viewModel.ActiveWorkspace.ModelTree.SelectedNode);
    }

    [Fact]
    public async Task InABlockAClickSelectsAnElementOfItsShapes()
    {
        await OpenParts();
        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(Click(_left, clicks: 2));

        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(Click(_left));

        Assert.Equal([Face(_left)], _viewModel.ActiveWorkspace.SelectedElements);
        Assert.True(_viewModel.ActiveWorkspace.IsEditingBlock);
    }

    [Fact]
    public async Task ADoubleClickOutsideTheBlockLeavesItAndSelectsWhatWasClicked()
    {
        await OpenParts();
        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(Click(_left, clicks: 2));
        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(Click(_left));

        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(Click(_right));
        Assert.True(_viewModel.ActiveWorkspace.IsEditingBlock); // one click is not enough
        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(Click(_right, clicks: 2));

        Assert.False(_viewModel.ActiveWorkspace.IsEditingBlock);
        Assert.Empty(_viewModel.ActiveWorkspace.SelectedElements);
        Assert.Equal([_right], _viewModel.ActiveWorkspace.ModelTree.SelectedNode?.Path);
    }

    [Fact]
    public async Task ADoubleClickOnNothingOrEscapeLeavesTheBlock()
    {
        await OpenParts();
        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(Click(_left, clicks: 2));
        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(new ViewportPick(null, null, default, default, KeyModifiers.None));
        Assert.True(_viewModel.ActiveWorkspace.IsEditingBlock);
        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(new ViewportPick(null, null, default, default, KeyModifiers.None, 2));
        Assert.False(_viewModel.ActiveWorkspace.IsEditingBlock);

        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(Click(_left, clicks: 2));
        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(Click(_left));
        _viewModel.ActiveWorkspace.LeaveContextCommand.Execute(null);

        Assert.False(_viewModel.ActiveWorkspace.IsEditingBlock);
        Assert.Empty(_viewModel.ActiveWorkspace.SelectedElements);
        Assert.Equal(string.Empty, _viewModel.ActiveWorkspace.ContextName);
    }

    [Fact]
    public async Task ADoubleClickOnANodeOfAReferenceEntersItAndSelectingANodeOutsideLeaves()
    {
        await OpenParts();
        ModelNodeViewModel right = _viewModel.ActiveWorkspace.ModelTree.Roots[1];

        _viewModel.ActiveWorkspace.ModelTree.EnterCommand!.Execute(right);
        Assert.Equal([_right], _viewModel.ActiveWorkspace.Context!.Path);
        _viewModel.ActiveWorkspace.ModelTree.SelectCommand.Execute(new Entity[] { _right, _box });
        Assert.True(_viewModel.ActiveWorkspace.IsEditingBlock); // inside

        _viewModel.ActiveWorkspace.ModelTree.SelectCommand.Execute(new Entity[] { _left });

        Assert.False(_viewModel.ActiveWorkspace.IsEditingBlock);
        Assert.Equal([_left], _viewModel.ActiveWorkspace.ModelTree.SelectedNode?.Path);
    }

    [Fact]
    public async Task TheViewEmphasizesTheSelectedNodeOrElseTheBlockBeingEdited()
    {
        await OpenParts();
        Assert.Null(_viewModel.ActiveWorkspace.EmphasizedPath);

        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(Click(_left, clicks: 2));
        Assert.Equal([_left], _viewModel.ActiveWorkspace.EmphasizedPath);
        _viewModel.ActiveWorkspace.ModelTree.SelectCommand.Execute(new Entity[] { _left, _box });
        Assert.Equal([_left, _box], _viewModel.ActiveWorkspace.EmphasizedPath);

        _viewModel.ActiveWorkspace.LeaveContextCommand.Execute(null);
        Assert.Null(_viewModel.ActiveWorkspace.EmphasizedPath);
    }

    [Fact]
    public async Task TheTreeMarksTheReferenceWhoseBlockIsBeingEdited()
    {
        await OpenParts();
        ModelNodeViewModel left = _viewModel.ActiveWorkspace.ModelTree.Roots[0];

        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(Click(_left, clicks: 2));
        Assert.True(left.IsContext);
        Assert.True(left.IsExpanded);
        Assert.Equal("1 solid · 6 faces", Assert.Single(left.Children).Detail);

        _viewModel.ActiveWorkspace.EnterNodeCommand.Execute(_viewModel.ActiveWorkspace.ModelTree.Roots[1]);
        Assert.False(left.IsContext);
        Assert.True(_viewModel.ActiveWorkspace.ModelTree.Roots[1].IsContext);

        _viewModel.ActiveWorkspace.LeaveContextCommand.Execute(null);
        Assert.DoesNotContain(_viewModel.ActiveWorkspace.ModelTree.Roots, node => node.IsContext);
    }

    [Fact]
    public async Task TheCountsOfAGeometryFollowItsShapes()
    {
        await OpenParts();
        ModelNodeViewModel geometry = Assert.Single(_viewModel.ActiveWorkspace.ModelTree.Roots[0].Children);

        _viewModel.Edit(new Core.Editing.ReplaceShapeCommand("Cylinder", _box, _kernel.MakeCylinder(5, 10)));

        Assert.Equal("1 solid · 3 faces", geometry.Detail);
    }

    [Fact]
    public async Task TheSelectToolIsActiveAndItsHintFollowsThePointer()
    {
        await OpenParts();
        ToolItemViewModel select = _viewModel.ActiveWorkspace.Tools[0];
        Assert.Equal(["Select", "Interact"], _viewModel.ActiveWorkspace.Tools.Select(tool => tool.Name));
        Assert.True(select.IsActive);
        Assert.Equal("Select", select.Name);
        Assert.Equal("Click an object to select it", _viewModel.ActiveWorkspace.ToolHint);
        var changes = new List<string?>();
        _viewModel.ActiveWorkspace.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(Click(_right) with { Kind = ViewportInputKind.Hover });

        Assert.Equal("Click to select Right, double-click to edit its block", _viewModel.ActiveWorkspace.ToolHint);
        Assert.Contains(nameof(WorkspaceViewModel.ToolHint), changes);
        Assert.Null(_viewModel.ActiveWorkspace.ModelTree.SelectedNode); // a hover selects nothing
    }

    [Fact]
    public async Task EscapeClearsTheSelectionThenLeavesTheBlock()
    {
        await OpenParts();
        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(Click(_left, clicks: 2));
        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(Click(_left));

        _viewModel.EscapeCommand.Execute(null);
        Assert.Empty(_viewModel.ActiveWorkspace.SelectedElements);
        Assert.True(_viewModel.ActiveWorkspace.IsEditingBlock);

        _viewModel.ActiveWorkspace.ViewInputCommand.Execute(Click(_left) with { Kind = ViewportInputKind.Hover });
        Assert.StartsWith("Click to select the face", _viewModel.ActiveWorkspace.ToolHint, StringComparison.Ordinal);

        _viewModel.EscapeCommand.Execute(null);
        Assert.False(_viewModel.ActiveWorkspace.IsEditingBlock);
        Assert.Equal("Click to select Left, double-click to edit its block", _viewModel.ActiveWorkspace.ToolHint); // in the model now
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
