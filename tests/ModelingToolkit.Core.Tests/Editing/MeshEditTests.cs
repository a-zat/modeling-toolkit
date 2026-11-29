using ModelingToolkit.Core.Editing;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Tests.Editing;

public sealed class MeshEditTests
{
    private static MeshEntity Triangle() => new([new(0, 0, 0), new(100, 0, 0), new(0, 100, 0)], [new(0, 1, 2)]);

    [Fact]
    public void A_mesh_moved_stays_the_same_entity_selected_and_hidden_by_its_option_until_undone()
    {
        var document = new Document();
        var cabinet = new Block("Cabinet");
        MeshEntity door = Triangle();
        cabinet.Entities.Add(door);
        cabinet.VariantSets =
        [
            new VariantSet("Doors", [VariantOption.AsItIs("Closed"),
                new VariantOption("None", new Dictionary<Material, Material>()) { Hidden = [[door]] }]),
        ];
        document.Blocks.Add(cabinet);
        var session = new EditSession(document);
        using var selection = new EntitySelection(document, cabinet);
        selection.Select([door]);
        MeshGeometry before = door.Geometry;
        var changes = new List<DocumentChange>();
        document.Changed += (_, change) => changes.Add(change);

        session.Execute(TransformCommands.Of("Move", door, Transform.Translation(0, 0, 500)));

        Assert.Same(door, Assert.Single(cabinet.Entities));
        Assert.Equal(new Point3d(0, 0, 500), door.Vertices[0]);
        Assert.Equal([door], selection.Primary);
        Assert.True(cabinet.VariantSets[0].Options[1].Hides([door], 0));
        Assert.Equal<DocumentChange>([new MeshReplaced(door, before, door.Geometry)], changes);
        session.Undo();
        Assert.Same(before, door.Geometry);
    }

    [Fact]
    public void A_copy_of_a_mesh_shares_its_triangles_and_its_texture_coordinates()
    {
        MeshEntity mesh = Triangle();

        var copy = (MeshEntity)TransformCommands.Duplicate(mesh, Transform.Translation(10, 0, 0));

        Assert.NotSame(mesh.Geometry, copy.Geometry);
        Assert.Same(mesh.Triangles, copy.Triangles);
        Assert.Equal(new Point3d(10, 0, 0), copy.Vertices[0]);
    }
}
