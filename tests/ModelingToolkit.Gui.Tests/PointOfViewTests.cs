using Avalonia.Input;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.IO;
using ModelingToolkit.Core.Model;
using ModelingToolkit.Gui.ViewModels;
using ModelingToolkit.Gui.Viewport;
using ModelingToolkit.IO.Native;
using ModelingToolkit.Kernel.Occt;
using ModelingToolkit.IO.Gltf;
using ModelingToolkit.Kernel.Occt.IO;

namespace ModelingToolkit.Gui.Tests;

public sealed class PointOfViewTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mtk-pov-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // A chair with a point of view over its seat, at (2000, 0), and a door that turns open, at (0, 3000).
    private async Task<MainWindowViewModel> OpenRoomAsync()
    {
        var document = new Document();
        var chair = new Block("Chair");
        chair.Entities.Add(Plate(450));
        chair.Entities.Add(new AnchorEntity(
            Transform.Translation(0, 0, 1200) * Transform.Rotation(Point3d.Origin, Vector3d.UnitZ, Math.PI / 2),
            AnchorKind.PointOfView) { Name = "Sitting" });
        var leaf = new Block("Leaf");
        leaf.Entities.Add(Plate(1000));
        document.Blocks.AddRange([chair, leaf]);
        document.Root.Entities.Add(new BlockReference(chair, Transform.Translation(2000, 0, 0)) { Name = "Chair" });
        var door = new BlockReference(leaf, Transform.Translation(0, 3000, 0)) { Name = "Door" };
        document.Root.Entities.Add(door);
        document.Animations.Add(new Animation("Open_door", [new AnimationChannel(door, AnimatedProperty.Rotation,
            AnimationInterpolation.Linear, [0, 1], [0, 0, 0, 1, 0, 0, 0.7071068, 0.7071068])]));
        string path = Path.Combine(_folder, "room.mtk");
        new NativeDocumentWriter().Write(document, path);

        var viewModel = new MainWindowViewModel(
            new DocumentFormats([new GltfReader(new OcctGltfSceneReader()), new NativeDocumentReader(new OcctKernel())], [new NativeDocumentWriter()]),
            new NoAppearance());
        await viewModel.LoadAsync(path);
        return viewModel;
    }

    private static MeshEntity Plate(double z) => new(
        [new(-200, -200, z), new(200, -200, z), new(200, 200, z), new(-200, 200, z)], [new(0, 1, 2), new(0, 2, 3)]);

    private static IReadOnlyList<Entity> MeshOf(MainWindowViewModel viewModel, string component)
    {
        Entity reference = viewModel.Document!.Root.Entities.First(entity => entity.Name == component);
        return [reference, ((BlockReference)reference).Block.Entities.OfType<MeshEntity>().First()];
    }

    private static void Click(MainWindowViewModel viewModel, IReadOnlyList<Entity> path, Point3d point) =>
        viewModel.ActiveWorkspace.ViewInputCommand.Execute(new ViewportPick(path, null, point, new System.Numerics.Vector3(0, 0, 1),
            KeyModifiers.None, 1, ViewportInputKind.Click));

    [Fact]
    public async Task A_click_on_a_chair_gathered_with_a_table_sits_rather_than_extending_the_table()
    {
        // A dining set: a table with a leaf hidden until it is extended, and a chair beside it, in one component.
        var document = new Document();
        var leaf = new Block("Leaf");
        leaf.Entities.Add(Plate(760));
        var top = new Block("Top");
        top.Entities.Add(Plate(760));
        var hidden = new BlockReference(leaf, Transform.Translation(900, 0, 0) * Transform.Scaling(default, 1e-6)) { Name = "Leaf" };
        top.Entities.Add(hidden);
        var chair = new Block("Chair");
        chair.Entities.Add(Plate(450));
        chair.Entities.Add(new AnchorEntity(Transform.Translation(0, 0, 1200), AnchorKind.PointOfView) { Name = "Sitting" });
        var set = new Block("Set");
        var table = new BlockReference(top, Transform.Identity) { Name = "Table" };
        var seat = new BlockReference(chair, Transform.Translation(1000, 0, 0)) { Name = "Chair" };
        set.Entities.Add(table);
        set.Entities.Add(seat);
        document.Blocks.AddRange([leaf, top, chair, set]);
        var dining = new BlockReference(set, Transform.Identity) { Name = "Dining" };
        document.Root.Entities.Add(dining);
        document.Animations.Add(new Animation("Extend", [new AnimationChannel(hidden, AnimatedProperty.Scale,
            AnimationInterpolation.Linear, [0, 1], [1, 1, 1, 1e6, 1e6, 1e6])]));
        string path = Path.Combine(_folder, "dining.mtk");
        new NativeDocumentWriter().Write(document, path);
        var viewModel = new MainWindowViewModel(
            new DocumentFormats([new NativeDocumentReader(new OcctKernel())], [new NativeDocumentWriter()]),
            new NoAppearance());
        await viewModel.LoadAsync(path);
        BlockReference read = (BlockReference)viewModel.Document!.Root.Entities[0];
        BlockReference[] parts = [.. read.Block.Entities.OfType<BlockReference>()];
        viewModel.ToggleWalkCommand.Execute(null);
        Click(viewModel, [read, parts[0], parts[0].Block.Entities[0]], new Point3d(0, 0, 0));

        // Near where the leaf shows, the chair is sat on and the table stays as it is.
        Click(viewModel, [read, parts[1], parts[1].Block.Entities[0]], new Point3d(1000, 0, 450));
        Assert.NotNull(viewModel.ActiveWorkspace.Seat);
        Assert.DoesNotContain(viewModel.Animations.Items, item => item.IsOpen);

        // A click on the table extends it.
        viewModel.EscapeCommand.Execute(null);
        Click(viewModel, [read, parts[0], parts[0].Block.Entities[0]], new Point3d(800, 0, 760));
        Assert.Null(viewModel.ActiveWorkspace.Seat);
        Assert.Contains(viewModel.Animations.Items, item => item.IsOpen);
    }

    [Fact]
    public async Task A_click_on_nothing_while_seated_stands_up_back_where_the_walk_was()
    {
        MainWindowViewModel viewModel = await OpenRoomAsync();
        viewModel.ToggleWalkCommand.Execute(null);
        Click(viewModel, MeshOf(viewModel, "Door"), new Point3d(500, 500, 0));
        Point3d? walkedFrom = viewModel.ActiveWorkspace.WalkStart;
        Click(viewModel, MeshOf(viewModel, "Chair"), new Point3d(2000, 0, 450));
        Assert.NotNull(viewModel.ActiveWorkspace.Seat);

        // Nothing under the pointer: the sky.
        viewModel.ActiveWorkspace.ViewInputCommand.Execute(new ViewportPick(null, null, default, new System.Numerics.Vector3(0, 0, 1),
            KeyModifiers.None, 1, ViewportInputKind.Click));

        Assert.Null(viewModel.ActiveWorkspace.Seat);
        Assert.True(viewModel.ActiveWorkspace.IsWalking);
        Assert.Equal(walkedFrom, viewModel.ActiveWorkspace.WalkStart);
    }

    [Fact]
    public async Task A_click_on_a_chair_while_walking_looks_from_its_seat_and_a_click_escape_or_a_new_walk_stands_up()
    {
        MainWindowViewModel viewModel = await OpenRoomAsync();
        viewModel.ToggleWalkCommand.Execute(null);
        Click(viewModel, MeshOf(viewModel, "Door"), new Point3d(500, 500, 0));
        Assert.True(viewModel.ActiveWorkspace.IsWalking);

        Click(viewModel, MeshOf(viewModel, "Chair"), new Point3d(2100, 0, 450));
        WalkSeat seat = Assert.IsType<WalkSeat>(viewModel.ActiveWorkspace.Seat);
        Assert.Equal(new Point3d(2000, 0, 1200), seat.Eye);
        Assert.Equal(Math.PI / 2, seat.Yaw, 1e-9);

        Click(viewModel, MeshOf(viewModel, "Chair"), new Point3d(2000, 100, 450));
        Assert.Null(viewModel.ActiveWorkspace.Seat);

        Click(viewModel, MeshOf(viewModel, "Chair"), new Point3d(2000, 100, 450));
        Assert.NotNull(viewModel.ActiveWorkspace.Seat);
        viewModel.EscapeCommand.Execute(null); // stands up, still walking
        Assert.Null(viewModel.ActiveWorkspace.Seat);
        Assert.True(viewModel.ActiveWorkspace.IsWalking);
    }

    [Fact]
    public async Task Yellow_dots_mark_what_is_at_rest_when_asked_for_and_go_once_it_is_used()
    {
        MainWindowViewModel viewModel = await OpenRoomAsync();
        viewModel.ToggleWalkCommand.Execute(null);
        Click(viewModel, MeshOf(viewModel, "Door"), new Point3d(500, 500, 0));
        Assert.Empty(viewModel.ActiveWorkspace.Beacons); // not asked for

        viewModel.ShowsUsable = true;
        Assert.Equal(2, viewModel.ActiveWorkspace.Beacons.Count);
        Assert.Contains(viewModel.ActiveWorkspace.Beacons, beacon => beacon.Point == new Point3d(0, 3000, 1000)); // in the door
        Assert.Contains(viewModel.ActiveWorkspace.Beacons, beacon => beacon.Point.X == 2000 && beacon.Point.Z < 1200); // over the seat

        Click(viewModel, MeshOf(viewModel, "Door"), new Point3d(0, 3000, 1000)); // opens it
        Assert.Single(viewModel.ActiveWorkspace.Beacons);
        Click(viewModel, MeshOf(viewModel, "Chair"), new Point3d(2000, 0, 450)); // sits
        Assert.Empty(viewModel.ActiveWorkspace.Beacons);

        viewModel.EscapeCommand.Execute(null);
        viewModel.EscapeCommand.Execute(null); // out of the walk
        Assert.Empty(viewModel.ActiveWorkspace.Beacons);
    }

    [Fact]
    public async Task The_properties_of_a_component_add_an_anchor_where_clicked_and_attach_another_component_to_it()
    {
        MainWindowViewModel viewModel = await OpenRoomAsync();
        var door = (BlockReference)viewModel.Document!.Root.Entities.First(entity => entity.Name == "Door");
        var chair = (BlockReference)viewModel.Document.Root.Entities.First(entity => entity.Name == "Chair");
        viewModel.ActiveWorkspace.ModelTree.SelectCommand.Execute(new List<Entity> { door });
        Assert.True(viewModel.ActiveWorkspace.Properties.HasAnchors);

        // A click elsewhere does not place it; a click on the door does, in the block of the door.
        viewModel.ActiveWorkspace.Properties.AddAnchorCommand.Execute(null);
        Assert.True(viewModel.ActiveWorkspace.IsPlacingAnchor);
        Click(viewModel, MeshOf(viewModel, "Chair"), new Point3d(2000, 0, 450));
        Assert.Empty(door.Block.Entities.OfType<AnchorEntity>());
        Click(viewModel, MeshOf(viewModel, "Door"), new Point3d(100, 3100, 1000));
        Assert.False(viewModel.ActiveWorkspace.IsPlacingAnchor);
        AnchorEntity anchor = Assert.Single(door.Block.Entities.OfType<AnchorEntity>());
        Assert.Equal(new Point3d(100, 100, 1000), anchor.Point);
        AnchorRowViewModel row = Assert.Single(viewModel.ActiveWorkspace.Properties.Anchors);
        row.Name = "Handle";
        Assert.Equal("Handle", anchor.Name);

        // The chair follows it, chosen in its properties; then it moves with the door, and with the anchor.
        chair.Transform = Transform.Translation(500, 2000, 0);
        viewModel.ActiveWorkspace.ModelTree.SelectCommand.Execute(new List<Entity> { chair });
        AttachChoice choice = Assert.Single(viewModel.ActiveWorkspace.Properties.AttachChoices, item => item.Attachment is not null);
        Assert.Equal("Handle of Door", choice.Label);
        viewModel.ActiveWorkspace.Properties.AttachCommand.Execute(choice);
        Assert.Single(viewModel.Document.Attachments);
        Assert.Equal("Handle of Door", viewModel.ActiveWorkspace.Properties.Attached?.Label);

        door.Transform = Transform.Translation(0, 3500, 0);
        Assert.Equal(new Point3d(500, 2500, 0), chair.Transform.Apply(Point3d.Origin));
        viewModel.ActiveWorkspace.ModelTree.SelectCommand.Execute(new List<Entity> { door });
        viewModel.ActiveWorkspace.Properties.Anchors[0].X = "300";
        Assert.Equal(new Point3d(700, 2500, 0), chair.Transform.Apply(Point3d.Origin));

        viewModel.UndoCommand.Execute(null); // the move of the anchor
        Assert.Equal(new Point3d(500, 2500, 0), chair.Transform.Apply(Point3d.Origin));
        viewModel.UndoCommand.Execute(null); // the attachment
        Assert.Empty(viewModel.Document.Attachments);
    }

    [Fact]
    public async Task A_point_of_view_is_looked_from_by_its_properties_walking_from_below_it()
    {
        MainWindowViewModel viewModel = await OpenRoomAsync();
        var chair = (BlockReference)viewModel.Document!.Root.Entities.First(entity => entity.Name == "Chair");
        viewModel.ActiveWorkspace.ModelTree.SelectCommand.Execute(new List<Entity> { chair });
        AnchorRowViewModel row = Assert.Single(viewModel.ActiveWorkspace.Properties.Anchors);
        Assert.True(row.CanLook);

        row.LookCommand.Execute(null);

        Assert.True(viewModel.ActiveWorkspace.IsWalking);
        WalkSeat seat = Assert.IsType<WalkSeat>(viewModel.ActiveWorkspace.Seat);
        Assert.Equal(new Point3d(2000, 0, 1200), seat.Eye);
    }

    private sealed class NoAppearance : IAppearance
    {
        public void Apply(bool dark)
        {
        }
    }
}
