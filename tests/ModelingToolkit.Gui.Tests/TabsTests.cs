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
        Assert.Same(_left.Block, block.Block);
        Assert.NotNull(block.Draft); // a copy, saved into the model by Save Block
        Assert.Same(block.Draft.Copy.Root, block.Root);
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
        Entity box = block.Root!.Entities[0];
        var face = new ElementReference([box], ElementKind.Face, 0);

        block.ViewInputCommand.Execute(new ViewportPick([box], face, default, default, KeyModifiers.None));

        Assert.Equal([face], block.SelectedElements);
        Assert.Empty(Model.SelectedElements);
    }

    [Fact]
    public async Task AShiftClickAddsAComponentToTheSelectionAndTakesItOut()
    {
        await OpenParts();
        Model.ViewInputCommand.Execute(Click(_left));

        Model.ViewInputCommand.Execute(Click(_right) with { Modifiers = KeyModifiers.Shift });
        Assert.Equal([[_left], [_right]], Model.ModelTree.SelectedNodes.OfType<ModelNodeViewModel>().Select(node => node.Path));

        Model.ViewInputCommand.Execute(Click(_left) with { Modifiers = KeyModifiers.Shift });
        Assert.Equal([[_right]], Model.ModelTree.SelectedNodes.OfType<ModelNodeViewModel>().Select(node => node.Path));
        Assert.Equal([_right], Model.ModelTree.SelectedNode?.Path);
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
    public async Task TheTabOfABlockEditsACopyUndoneThereAndSavedIntoTheModelInOneStep()
    {
        await OpenParts();
        Model.ViewInputCommand.Execute(Click(_left, clicks: 2));
        WorkspaceViewModel block = _viewModel.ActiveWorkspace;
        block.ModelTree.SelectCommand.Execute(new Entity[] { block.Root!.Entities[0] });

        _viewModel.DeleteCommand.Execute(null);

        Assert.Empty(block.Root.Entities);
        Assert.Same(_box, Assert.Single(_left.Block.Entities)); // the model is as it was
        Assert.Equal("Part*", block.Title);
        Assert.True(_viewModel.CanUndo);
        Assert.True(_viewModel.CanSaveBlock);
        Assert.False(_viewModel.IsModified);

        await _viewModel.SaveBlockCommand.ExecuteAsync(null);

        Assert.Empty(_left.Block.Entities);
        Assert.Equal("Part", block.Title);
        Assert.False(_viewModel.CanSaveBlock);
        Assert.True(_viewModel.IsModified);
        _viewModel.ActiveWorkspace = Model;
        _viewModel.UndoCommand.Execute(null); // the saving, one step in the model
        Assert.Same(_box, Assert.Single(_right.Block.Entities));
    }

    [Fact]
    public async Task WithTheEditsAppliedAtOnceTheTabEditsTheModelItself()
    {
        await OpenParts();
        _viewModel.AppliesBlockEditsAtOnce = true;
        Model.ViewInputCommand.Execute(Click(_left, clicks: 2));
        WorkspaceViewModel block = _viewModel.ActiveWorkspace;
        Assert.Null(block.Draft);
        Assert.Same(_left.Block, block.Root);
        block.ModelTree.SelectCommand.Execute(new Entity[] { _box });

        _viewModel.DeleteCommand.Execute(null);

        Assert.Empty(_right.Block.Entities);
        Assert.False(_viewModel.HasDraft);
        _viewModel.UndoCommand.Execute(null);
        Assert.Same(_box, Assert.Single(_right.Block.Entities));
    }

    [Fact]
    public async Task WhatSavingWouldBreakIsAskedAndGoingBackSavesNothing()
    {
        await OpenParts();
        var anchor = new AnchorEntity(Transform.Identity) { Name = "Seat" };
        _viewModel.Edit(new Core.Editing.AddEntityCommand("Add", _left.Block, anchor));
        Model.ViewInputCommand.Execute(Click(_left, clicks: 2));
        WorkspaceViewModel block = _viewModel.ActiveWorkspace;
        block.Draft!.Session.Execute(new Core.Editing.DeleteCommand(block.Root!.Entities[1]));
        var asked = new List<string>();
        BlockSaveChoice answer = BlockSaveChoice.BackToDraft;
        _viewModel.AskToSaveBlock = (name, breaks) =>
        {
            asked.Add($"{name}: {string.Join(" ", breaks)}");
            return Task.FromResult(answer);
        };

        await _viewModel.SaveBlockCommand.ExecuteAsync(null);

        Assert.Equal(["Part: The anchor Seat is taken away."], asked);
        Assert.Contains(anchor, _left.Block.Entities);
        answer = BlockSaveChoice.Discard;
        await _viewModel.SaveBlockCommand.ExecuteAsync(null);
        Assert.Contains(anchor, _left.Block.Entities);
        Assert.Equal(2, block.Root!.Entities.Count); // shown again as in the model
        Assert.False(_viewModel.CanSaveBlock);
    }

    [Fact]
    public async Task ClosingATabWithChangesAsksWhetherToSaveThem()
    {
        await OpenParts();
        Model.ViewInputCommand.Execute(Click(_left, clicks: 2));
        WorkspaceViewModel block = _viewModel.ActiveWorkspace;
        block.Draft!.Session.Execute(new Core.Editing.DeleteCommand(block.Root!.Entities[0]));
        SaveChoice answer = SaveChoice.Cancel;
        _viewModel.AskToSave = _ => Task.FromResult(answer);

        await _viewModel.CloseCommand.ExecuteAsync(block);
        Assert.Contains(block, _viewModel.Workspaces);

        answer = SaveChoice.Save;
        await _viewModel.CloseCommand.ExecuteAsync(block);

        Assert.DoesNotContain(block, _viewModel.Workspaces);
        Assert.Empty(_left.Block.Entities);
    }

    [Fact]
    public async Task ANewBlockOpensEmptyInItsTabAndIsAddedWhenSaved()
    {
        await OpenParts();

        Model.ModelTree.AddBlockCommand.Execute(Model.ModelTree.Model);

        WorkspaceViewModel added = _viewModel.ActiveWorkspace;
        Assert.Equal("New block*", added.Title);
        Assert.Empty(added.Root!.Entities);
        Assert.Single(_viewModel.Document!.Blocks); // not yet
        added.Draft!.Session.Execute(new Core.Editing.AddEntityCommand("Add", added.Root,
            new BrepEntity(_kernel, _kernel.MakeBox(5, 5, 5))));

        await _viewModel.SaveBlockCommand.ExecuteAsync(null);

        Block made = Assert.Single(_viewModel.Document.Blocks, block => block.Name == "New block");
        Assert.Same(made, ((BlockReference)_viewModel.Document.Root.Entities[^1]).Block);
        Assert.Same(made, added.Block);
        _viewModel.ActiveWorkspace = Model;
        _viewModel.UndoCommand.Execute(null); // the new block, taken away: its tab closes

        Assert.Same(Model, Assert.Single(_viewModel.Workspaces));
    }

    [Fact]
    public async Task ANewBlockDiscardedLeavesNothing()
    {
        await OpenParts();
        Model.ModelTree.AddBlockCommand.Execute(Model.ModelTree.Model);

        _viewModel.DiscardBlockCommand.Execute(null);

        Assert.Same(Model, Assert.Single(_viewModel.Workspaces));
        Assert.Single(_viewModel.Document!.Blocks);
        Assert.False(_viewModel.Session!.CanUndo);
    }

    [Fact]
    public async Task ABlockOpenedFromTheTabOfAnotherIsSavedIntoItsCopyAndClosesWithIt()
    {
        await OpenParts(inRoom: true);
        Block room = _viewModel.Document!.Blocks.Single(block => block.Name == "Room");
        _viewModel.Open(room, "Model › Room");
        WorkspaceViewModel roomTab = _viewModel.ActiveWorkspace;
        var copyOfLeft = (BlockReference)roomTab.Root!.Entities[0];

        roomTab.ModelTree.OpenCommand!.Execute(roomTab.ModelTree.Roots[0]);

        WorkspaceViewModel part = _viewModel.ActiveWorkspace;
        Assert.Same(copyOfLeft.Block, part.Block);
        Assert.Same(roomTab.Draft!.Copy, part.Source);
        part.Draft!.Session.Execute(new Core.Editing.DeleteCommand(part.Root!.Entities[0]));
        await _viewModel.SaveBlockCommand.ExecuteAsync(null);
        Assert.Empty(copyOfLeft.Block.Entities); // in the copy of the room
        Assert.Same(_box, Assert.Single(_right.Block.Entities)); // not yet in the model
        Assert.True(roomTab.Draft.IsModified);

        _viewModel.DiscardBlockCommand.Execute(null); // not of the part, saved; of the room:
        _viewModel.ActiveWorkspace = roomTab;
        _viewModel.DiscardBlockCommand.Execute(null);

        Assert.DoesNotContain(part, _viewModel.Workspaces);
    }

    [Fact]
    public async Task AnImportGoesWhereTheDocumentIsWorkedOnInTheCopyOfTheBlockShown()
    {
        await OpenParts();
        Model.ViewInputCommand.Execute(Click(_left, clicks: 2));
        WorkspaceViewModel block = _viewModel.ActiveWorkspace;
        int blocks = _viewModel.Document!.Blocks.Count;

        await _viewModel.ImportAsync(_path); // the parts again

        Assert.Equal(2, block.Root!.Entities.Count);
        Assert.Same(_box, Assert.Single(_left.Block.Entities)); // the model is as it was
        Assert.Equal(blocks, _viewModel.Document.Blocks.Count);
        await _viewModel.SaveBlockCommand.ExecuteAsync(null);
        Assert.Equal(2, _left.Block.Entities.Count);
        Assert.True(_viewModel.Document.Blocks.Count > blocks); // those it brought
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
    public async Task TheViewShowsTheNodeSelectedInTheOutlineAsSelected()
    {
        await OpenParts();
        Assert.Empty(Model.SelectedPaths);

        Model.ModelTree.SelectCommand.Execute(new Entity[] { _left, _box });

        Assert.Equal([_left, _box], Assert.Single(Model.SelectedPaths));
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

        Assert.Equal("Click to select Right, Shift-click to add or remove it, double-click to open its block", Model.ToolHint);
        Assert.Contains(nameof(WorkspaceViewModel.ToolHint), changes);
        Assert.Null(Model.ModelTree.SelectedNode); // a hover selects nothing
    }

    [Fact]
    public async Task EscapeWithAToolThatDoesNothingGoesBackToTheSelectTool()
    {
        await OpenParts();
        Model.ActivateToolCommand.Execute(Model.Tools[1]); // interact, which has nothing to drop

        _viewModel.EscapeCommand.Execute(null);

        Assert.IsType<Core.Editing.Tools.SelectTool>(Model.ActiveTool);
        Assert.True(Model.ActiveTool.IsActive);
    }

    [Fact]
    public async Task EscapeClearsTheSelectionAndStaysInTheTab()
    {
        await OpenParts();
        Model.ViewInputCommand.Execute(Click(_left, clicks: 2));
        WorkspaceViewModel block = _viewModel.ActiveWorkspace;
        Entity box = block.Root!.Entities[0];
        block.ViewInputCommand.Execute(new ViewportPick([box], new ElementReference([box], ElementKind.Face, 0),
            default, default, KeyModifiers.None));

        _viewModel.EscapeCommand.Execute(null);
        _viewModel.EscapeCommand.Execute(null);

        Assert.Empty(block.SelectedElements);
        Assert.Same(block, _viewModel.ActiveWorkspace);
    }

    private ElementReference Face(BlockReference reference) => new([reference, _box], ElementKind.Face, 0);

    private ViewportPick Click(BlockReference reference, int clicks = 1) =>
        new([reference, _box], Face(reference), default, default, KeyModifiers.None, clicks);

    // Two placements of a part, Left and Right, in the model; Left in a room placed in the model, when asked.
    [Fact]
    public async Task TheTabOfABlockEditsItsVariantsAndAComponentOfTheModelChoosesOne()
    {
        await OpenParts();
        Document document = _viewModel.Document!;
        Material oak = document.Materials.Single(material => material.Name == "Oak");
        Material walnut = document.Materials.Single(material => material.Name == "Walnut");
        Model.ViewInputCommand.Execute(Click(_left, clicks: 2));
        WorkspaceViewModel tab = _viewModel.ActiveWorkspace;
        tab.ModelTree.SelectedNode = tab.ModelTree.Model;
        VariantsViewModel variants = tab.Properties.Variants;
        Assert.True(variants.IsEditing);

        variants.AddSetCommand.Execute(null);
        VariantSetRow set = Assert.Single(variants.Sets);
        Assert.Equal(["As it is"], set.Options.Select(option => option.Name));
        set.AddOptionCommand.Execute(null);
        set = Assert.Single(variants.Sets);
        set.Name = "Finish";
        VariantOptionRow dark = variants.Sets[0].Options[1];
        Assert.True(dark.IsPreviewed); // a new option is shown in the view
        dark.Name = "Dark";
        dark = variants.Sets[0].Options[1];
        MenuChoice replace = Assert.Single(dark.ToReplace); // the oak of the box
        replace.Choose!.Execute(null);
        ReplacementRow row = Assert.Single(variants.Sets[0].Options[1].Replacements);
        Assert.Same(oak, row.Replaced);
        row.Choices.Single(choice => choice.Value == walnut).Choose!.Execute(null);
        Assert.Equal("Dark", variants.Preview["Finish"]);
        await _viewModel.SaveBlockCommand.ExecuteAsync(null);

        VariantSet saved = Assert.Single(_left.Block.VariantSets);
        Assert.Equal("Finish", saved.Name);
        Assert.Same(walnut, saved.Options[1].Materials[oak]);
        _viewModel.ActiveWorkspace = Model;
        Model.ModelTree.SelectCommand.Execute(new Entity[] { _right });
        VariantChoiceRow choice = Assert.Single(Model.Properties.Variants.Choices);
        Assert.Equal(("Finish", "As it is"), (choice.Set, choice.Chosen));
        choice.Options.Single(option => option.Label == "Dark").Choose!.Execute(null);
        Assert.Equal("Dark", _right.Variants["Finish"]);
        Assert.Empty(_left.Variants);
        Assert.Equal("Dark", Assert.Single(Model.Properties.Variants.Choices).Chosen);
    }

    [Fact]
    public async Task InTheTabOfABlockThePartsSelectedAreHiddenByTheOptionsUnticked()
    {
        await OpenParts(inRoom: true);
        Block room = _viewModel.Document!.Blocks.Single(block => block.Name == "Room");
        _viewModel.Open(room, "Model");
        WorkspaceViewModel tab = _viewModel.ActiveWorkspace;
        tab.ModelTree.SelectedNode = tab.ModelTree.Model;
        VariantsViewModel variants = tab.Properties.Variants;
        variants.AddSetCommand.Execute(null);
        variants.Sets[0].AddOptionCommand.Execute(null); // "As it is" and "Option 2", or as the set names it
        string second = variants.Sets[0].Options[1].Name;
        var copyOfLeft = (BlockReference)tab.Root!.Entities[0];

        tab.ModelTree.SelectCommand.Execute(new Entity[] { copyOfLeft });
        Assert.True(tab.Properties.Variants.HasParts);
        VariantPartsRow row = Assert.Single(tab.Properties.Variants.Parts);
        Assert.Equal([true, true], row.Options.Select(option => option.IsShown));
        row.Options[1].Toggle.Execute(null);

        row = Assert.Single(tab.Properties.Variants.Parts);
        Assert.Equal([true, false], row.Options.Select(option => option.IsShown));
        Assert.Equal(second, tab.Properties.Variants.Preview.Values.Single()); // the view shows the option changed
        await _viewModel.SaveBlockCommand.ExecuteAsync(null);
        Assert.Equal([_left], Assert.Single(room.VariantSets[0].Options[1].Hidden));
        Assert.Empty(room.VariantSets[0].Options[0].Hidden);
        tab.ModelTree.SelectedNode = tab.ModelTree.Model; // the sets of the block, each option with what it hides
        Assert.Equal(["Left"], tab.Properties.Variants.Sets[0].Options[1].HiddenParts.Select(part => part.Path));

        tab.ModelTree.SelectCommand.Execute(new Entity[] { copyOfLeft });
        tab.Properties.Variants.Parts[0].Options[1].Toggle.Execute(null); // shown again
        Assert.Empty(tab.Root.VariantSets[0].Options[1].Hidden);
    }

    private async Task OpenParts(bool inRoom = false)
    {
        var oak = new Material("Oak");
        var part = new Block("Part")
        {
            Entities = { new BrepEntity(_kernel, _kernel.MakeBox(10, 10, 10), new Dictionary<int, Material> { [0] = oak }) },
        };
        var document = new Document();
        document.Materials.AddRange([oak, new Material("Walnut")]);
        document.Blocks.Add(part);
        var left = new BlockReference(part, Transform.Identity) { Name = "Left" };
        if (inRoom)
        {
            var room = new Block("Room") { Entities = { left } };
            document.Blocks.Add(room);
            document.Root.Entities.Add(new BlockReference(room, Transform.Identity));
        }
        else
        {
            document.Root.Entities.Add(left);
        }
        document.Root.Entities.Add(new BlockReference(part, Transform.Translation(50, 0, 0)) { Name = "Right" });
        new NativeDocumentWriter().Write(document, _path, null, CancellationToken.None);

        _viewModel = new MainWindowViewModel(
            new DocumentFormats([new NativeDocumentReader(_kernel)], []), new NoAppearance());
        await _viewModel.LoadAsync(_path);
        Document read = _viewModel.Document!;
        _left = read.Root.Entities[0] is BlockReference { Block.Name: "Room" } placed
            ? (BlockReference)placed.Block.Entities[0]
            : (BlockReference)read.Root.Entities[0];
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
