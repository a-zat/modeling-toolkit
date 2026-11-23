using Avalonia.Input;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.IO;
using ModelingToolkit.Core.Model;
using ModelingToolkit.Gui.ViewModels;
using ModelingToolkit.Gui.Viewport;
using ModelingToolkit.IO.Native;
using ModelingToolkit.Kernel.Occt;
using ModelingToolkit.Kernel.Occt.IO;

namespace ModelingToolkit.Gui.Tests;

/// <summary>The edits of the open document, from the properties panel and the commands, and their undo and redo.</summary>
public sealed class EditingTests
{
    [Fact]
    public async Task NothingCanBeUndoneBeforeAnEdit()
    {
        MainWindowViewModel viewModel = await OpenBox();

        Assert.False(viewModel.UndoCommand.CanExecute(null));
        Assert.False(viewModel.RedoCommand.CanExecute(null));
        Assert.False(viewModel.DeleteCommand.CanExecute(null)); // nothing selected
        Assert.StartsWith("Undo (", viewModel.UndoTip, StringComparison.Ordinal);
        Assert.Equal("Box.glb — Modeling Toolkit", viewModel.Title);
    }

    [Fact]
    public async Task TheModelIsRenamedFromItsPropertiesAndUndoingGivesBackTheName()
    {
        MainWindowViewModel viewModel = await OpenBox();
        string before = viewModel.Document!.Root.Name;
        viewModel.ActiveWorkspace.ModelTree.SelectCommand.Execute(new List<Entity>());
        Assert.True(viewModel.ActiveWorkspace.Properties.IsEditable);

        viewModel.ActiveWorkspace.Properties.EditedName = " Flat ";

        Assert.Equal("Flat", viewModel.Document.Root.Name);
        Assert.Equal("Flat", viewModel.ActiveWorkspace.ModelTree.Model!.Name);
        Assert.Equal("Flat", viewModel.ActiveWorkspace.Properties.Title);
        viewModel.UndoCommand.Execute(null);
        Assert.Equal(before, viewModel.Document.Root.Name);
        Assert.Equal(before, viewModel.ActiveWorkspace.ModelTree.Model!.Name);
    }

    [Fact]
    public async Task TheModelIsRenamedFromTheOutline()
    {
        MainWindowViewModel viewModel = await OpenBox();
        ModelNodeViewModel model = viewModel.ActiveWorkspace.ModelTree.Model!;

        viewModel.ActiveWorkspace.ModelTree.StartRenameCommand.Execute(model);
        Assert.True(model.IsRenaming);
        model.EditedName = "Flat";
        viewModel.ActiveWorkspace.ModelTree.CommitRenameCommand.Execute(model);

        Assert.Equal("Flat", viewModel.Document!.Root.Name);
        Assert.Equal("Flat", model.Name);
    }

    [Fact]
    public async Task ALooseMeshPickedInTheViewIsShownInFrontNotFramedByABoxWithHandles()
    {
        string folder = Directory.CreateTempSubdirectory("mtk-loose-").FullName;
        try
        {
            var document = new Document();
            var mesh = new MeshEntity([new(0, 0, 0), new(100, 0, 0), new(0, 100, 0)], [new(0, 1, 2)]) { Name = "Wall" };
            document.Root.Entities.Add(mesh);
            var part = new Block("Part");
            part.Entities.Add(new MeshEntity([new(0, 0, 0), new(100, 0, 0), new(0, 100, 0)], [new(0, 1, 2)]));
            document.Blocks.Add(part);
            var reference = new BlockReference(part, Transform.Translation(500, 0, 0)) { Name = "Chair" };
            document.Root.Entities.Add(reference);
            string path = Path.Combine(folder, "loose.mtk");
            new NativeDocumentWriter().Write(document, path);
            var viewModel = new MainWindowViewModel(
                new DocumentFormats([new NativeDocumentReader(new OcctKernel())], [new NativeDocumentWriter()]),
                new NoAppearance());
            await viewModel.LoadAsync(path);
            Entity loose = viewModel.Document!.Root.Entities.First(entity => entity.Name == "Wall");
            Entity component = viewModel.Document.Root.Entities.First(entity => entity.Name == "Chair");

            void Pick(IReadOnlyList<Entity> picked) => viewModel.ActiveWorkspace.ViewInputCommand.Execute(
                new ViewportPick(picked, null, default, new System.Numerics.Vector3(0, 0, 1), KeyModifiers.None));

            Pick([loose]);
            Assert.True(viewModel.ActiveWorkspace.SelectedInView);
            Assert.Equal([loose], viewModel.ActiveWorkspace.EmphasizedPath);
            Assert.Empty(viewModel.ActiveWorkspace.Handles);

            Pick([component, ((BlockReference)component).Block.Entities[0]]);
            Assert.Null(viewModel.ActiveWorkspace.EmphasizedPath); // a component is framed by its box instead
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task ClosingAsksToSaveOnlyChangesNotSaved()
    {
        MainWindowViewModel viewModel = await OpenBox();
        var asked = new List<string>();
        SaveChoice answer = SaveChoice.Cancel;
        viewModel.AskToSave = name =>
        {
            asked.Add(name);
            return Task.FromResult(answer);
        };
        viewModel.AsksToSaveOnClose = true;
        Assert.True(await viewModel.ConfirmCloseAsync()); // nothing changed

        SelectMesh(viewModel);
        viewModel.ActiveWorkspace.Properties.EditedName = "Crate";
        Assert.False(await viewModel.ConfirmCloseAsync());
        Document before = viewModel.Document!;
        await viewModel.NewCommand.ExecuteAsync(null); // cancelled: the project stays
        Assert.Same(before, viewModel.Document);
        answer = SaveChoice.DontSave;
        Assert.True(await viewModel.ConfirmCloseAsync());
        Assert.Equal(["Box.glb", "Box.glb", "Box.glb"], asked);

        viewModel.AsksToSaveOnClose = false; // as in debug builds
        Assert.True(await viewModel.ConfirmCloseAsync());
        Assert.Equal(3, asked.Count);
    }

    [Fact]
    public async Task RenamingInThePropertiesUndoesAndRedoes()
    {
        MainWindowViewModel viewModel = await OpenBox();
        ModelNodeViewModel mesh = SelectMesh(viewModel);

        viewModel.ActiveWorkspace.Properties.EditedName = "  Crate ";

        Assert.Equal("Crate", mesh.Entity!.Name);
        Assert.Equal("Crate", mesh.Name);
        Assert.Equal("Crate", viewModel.ActiveWorkspace.Properties.EditedName);
        Assert.StartsWith("Undo Rename (", viewModel.UndoTip, StringComparison.Ordinal);
        Assert.StartsWith("Box.glb*", viewModel.Title, StringComparison.Ordinal);
        Assert.Equal("Box.glb*", viewModel.DocumentLabel);

        viewModel.UndoCommand.Execute(null);
        Assert.Null(mesh.Entity.Name);
        Assert.StartsWith("Redo Rename (", viewModel.RedoTip, StringComparison.Ordinal);
        Assert.Equal("Box.glb — Modeling Toolkit", viewModel.Title);

        viewModel.RedoCommand.Execute(null);
        Assert.Equal("Crate", mesh.Entity.Name);
    }

    [Fact]
    public async Task TypingTheSameNameMakesNoCommand()
    {
        MainWindowViewModel viewModel = await OpenBox();
        SelectMesh(viewModel);

        viewModel.ActiveWorkspace.Properties.EditedName = "";

        Assert.False(viewModel.UndoCommand.CanExecute(null));
    }

    [Fact]
    public async Task ChoosingAMaterialChangesItAndDefaultTakesItAway()
    {
        MainWindowViewModel viewModel = await OpenBox();
        var mesh = (MeshEntity)SelectMesh(viewModel).Entity!;
        Material own = mesh.Material!;
        PropertiesViewModel properties = viewModel.ActiveWorkspace.Properties;
        Assert.Same(own, properties.Material);
        Assert.Equal(own.Name, properties.MaterialName);

        properties.OpenPickerCommand.Execute(null);
        MaterialPickerViewModel picker = properties.Picker;
        Assert.True(picker.IsOpen);
        Assert.Equal(["Default", own.Name], picker.ModelItems.Select(swatch => swatch.Name));
        picker.PickCommand.Execute(picker.ModelItems[1]); // the material it has
        Assert.False(viewModel.UndoCommand.CanExecute(null));

        properties.OpenPickerCommand.Execute(null);
        picker.PickCommand.Execute(picker.ModelItems[0]);
        Assert.False(picker.IsOpen);
        Assert.Null(mesh.Material);
        Assert.Equal("Default", properties.MaterialName);

        viewModel.UndoCommand.Execute(null);
        Assert.Same(own, mesh.Material);
    }

    [Fact]
    public async Task AMaterialOfTheLibraryIsAddedToTheDocumentWhenUsedAndReusedAfterwards()
    {
        MainWindowViewModel viewModel = await OpenBox();
        var mesh = (MeshEntity)SelectMesh(viewModel).Entity!;
        MaterialPickerViewModel picker = viewModel.ActiveWorkspace.Properties.Picker;
        int before = viewModel.Document!.Materials.Count;

        viewModel.ActiveWorkspace.Properties.OpenPickerCommand.Execute(null);
        picker.ShowCategoryCommand.Execute("Metal");
        MaterialSwatch brass = picker.LibraryItems.Single(swatch => swatch.Name == "Brass");
        picker.PickCommand.Execute(brass);

        Material added = viewModel.Document.Materials[^1];
        Assert.Equal(before + 1, viewModel.Document.Materials.Count);
        Assert.Same(added, mesh.Material);
        Assert.Equal(("Brass", 1f), (added.Name, added.Metallic));

        // Another brass of the document, of other values, keeps its name: the new one takes a number.
        viewModel.Document.Materials.Add(new Material("Gold"));
        viewModel.ActiveWorkspace.Properties.OpenPickerCommand.Execute(null);
        picker.PickCommand.Execute(picker.LibraryItems.Single(swatch => swatch.Name == "Gold"));
        Assert.Equal("Gold 2", mesh.Material!.Name);
        viewModel.UndoCommand.Execute(null);
        viewModel.Document.Materials.RemoveAt(viewModel.Document.Materials.Count - 1);

        viewModel.ActiveWorkspace.Properties.OpenPickerCommand.Execute(null);
        picker.PickCommand.Execute(picker.ModelItems[0]);
        picker.PickCommand.Execute(brass); // made before: the same material
        Assert.Same(added, mesh.Material);
        Assert.Equal(before + 1, viewModel.Document.Materials.Count);

        viewModel.UndoCommand.Execute(null);
        viewModel.UndoCommand.Execute(null);
        viewModel.UndoCommand.Execute(null);
        Assert.Equal(before, viewModel.Document.Materials.Count); // the first painting undone, with the addition
    }

    [Fact]
    public async Task AnImageMakesAMaterialWithATextureOfTheSizeGiven()
    {
        MainWindowViewModel viewModel = await OpenBox();
        var mesh = (MeshEntity)SelectMesh(viewModel).Entity!;
        MaterialPickerViewModel picker = viewModel.ActiveWorkspace.Properties.Picker;
        string image = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.png");
        File.WriteAllBytes(image, [1, 2, 3]);
        int textures = viewModel.Document!.Textures.Count;
        try
        {
            picker.ChooseImage = () => Task.FromResult<string?>(image);
            picker.TextureSize = 250;
            viewModel.ActiveWorkspace.Properties.OpenPickerCommand.Execute(null);

            await picker.PickTextureCommand.ExecuteAsync(null);

            Texture texture = mesh.Material!.BaseColorTexture!;
            Assert.Equal(("image/png", 250f), (texture.MediaType, mesh.Material.TextureSize));
            Assert.Equal([1, 2, 3], texture.Data);
            Assert.Contains(texture, viewModel.Document.Textures);
            viewModel.UndoCommand.Execute(null);
            Assert.Equal(textures, viewModel.Document.Textures.Count);

            picker.ChooseImage = () => Task.FromResult<string?>(null); // cancelled
            await picker.PickTextureCommand.ExecuteAsync(null);
            Assert.False(viewModel.UndoCommand.CanExecute(null));
        }
        finally
        {
            File.Delete(image);
        }
    }

    [Fact]
    public async Task ACustomColourMakesAMaterialOfItsOwn()
    {
        MainWindowViewModel viewModel = await OpenBox();
        var mesh = (MeshEntity)SelectMesh(viewModel).Entity!;
        MaterialPickerViewModel picker = viewModel.ActiveWorkspace.Properties.Picker;

        picker.CustomColor = Avalonia.Media.Color.FromRgb(0x20, 0x80, 0xC0);
        picker.Roughness = 0.3;
        picker.Metallic = 1;
        picker.PickCustomCommand.Execute(null);

        Assert.Equal("Custom 2080C0", mesh.Material!.Name);
        Assert.Equal((0.3f, 1f), (mesh.Material.Roughness, mesh.Material.Metallic));
        Assert.Equal("#2080C0", picker.CustomHex);
        picker.CustomHex = "not a colour";
        Assert.Equal("#2080C0", picker.CustomHex);
        picker.CustomHex = "#ff0000";
        Assert.Equal(Avalonia.Media.Color.FromRgb(255, 0, 0), picker.CustomColor);
        Assert.Equal(0.5271152f, mesh.Material.BaseColor.B, precision: 4); // 0xC0, linear
    }

    [Fact]
    public async Task DeletingTheSelectedEntityTakesItOutOfTheTreeUntilUndone()
    {
        MainWindowViewModel viewModel = await OpenBox();
        ModelNodeViewModel mesh = SelectMesh(viewModel);
        Entity entity = mesh.Entity!;
        Block block = entity.Owner!;
        Assert.True(viewModel.DeleteCommand.CanExecute(null));

        viewModel.DeleteCommand.Execute(null);

        Assert.DoesNotContain(entity, block.Entities);
        Assert.Null(viewModel.ActiveWorkspace.ModelTree.SelectedNode);
        Assert.Equal("Project", viewModel.ActiveWorkspace.Properties.Kind);
        Assert.False(viewModel.DeleteCommand.CanExecute(null));

        viewModel.UndoCommand.Execute(null);
        Assert.Contains(entity, block.Entities);
    }

    [Fact]
    public async Task TheModelCannotBeDeleted()
    {
        MainWindowViewModel viewModel = await OpenBox();

        viewModel.ActiveWorkspace.ModelTree.SelectedNode = viewModel.ActiveWorkspace.ModelTree.Model!;

        Assert.False(viewModel.DeleteCommand.CanExecute(null));
        Assert.True(viewModel.ActiveWorkspace.Properties.IsEditable); // it can be renamed
    }

    private static async Task<MainWindowViewModel> OpenBox()
    {
        var viewModel = new MainWindowViewModel(new DocumentFormats([new GltfReader()], []), new NoAppearance());
        await viewModel.LoadAsync(Paths.Asset("gltf", "Box.glb"));
        return viewModel;
    }

    private static ModelNodeViewModel SelectMesh(MainWindowViewModel viewModel)
    {
        ModelNodeViewModel mesh = Flatten(viewModel.ActiveWorkspace.ModelTree.Model!).First(node => node.IsMesh);
        viewModel.ActiveWorkspace.ModelTree.SelectCommand.Execute(mesh.Path);
        return viewModel.ActiveWorkspace.ModelTree.SelectedNode!;
    }

    private static IEnumerable<ModelNodeViewModel> Flatten(ModelNodeViewModel node) =>
        [node, .. node.Children.SelectMany(Flatten)];

    private sealed class NoAppearance : IAppearance
    {
        public void Apply(bool dark)
        {
        }
    }
}
