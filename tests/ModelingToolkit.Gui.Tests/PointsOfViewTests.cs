using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;
using ModelingToolkit.Gui.ViewModels;

namespace ModelingToolkit.Gui.Tests;

public sealed class PointsOfViewTests
{
    [Fact]
    public void A_click_takes_the_point_of_view_within_reach_of_the_component_clicked()
    {
        var chair = new Block("Chair");
        var seat = new MeshEntity([new(0, 0, 450), new(400, 0, 450), new(0, 400, 450)], [new(0, 1, 2)]);
        var eyes = new AnchorEntity(Transform.Translation(200, 200, 1200), AnchorKind.PointOfView);
        chair.Entities.Add(seat);
        chair.Entities.Add(eyes);
        var room = new Block("Room");
        var near = new BlockReference(chair, Transform.Identity);
        var far = new BlockReference(chair, Transform.Translation(5000, 0, 0));
        room.Entities.Add(near);
        room.Entities.Add(far);
        var views = new PointsOfView(room);
        static Transform PlacementOf(IEnumerable<Entity> chain) => EntityPaths.Placement(chain);
        static int Owning(BlockReference[] chain) => Math.Max(1, chain.Length);

        Assert.Equal(2, views.All.Count);
        Assert.Equal(near, views.At([near, seat], new Point3d(100, 100, 450), PlacementOf, Owning)?.Chain.Single());
        Assert.Equal(far, views.At([far, seat], new Point3d(5100, 100, 450), PlacementOf, Owning)?.Chain.Single());
        Assert.Null(views.At([near, seat], new Point3d(3000, 3000, 450), PlacementOf, Owning)); // out of reach
        Assert.Null(views.At(null, new Point3d(100, 100, 450), PlacementOf, Owning));
    }
}
