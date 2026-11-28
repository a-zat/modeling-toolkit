using ModelingToolkit.Core.Editing;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Tests.Model;

public sealed class VariantTests
{
    private readonly Document _document = new();
    private readonly Material _fabric = new("Fabric");
    private readonly Material _velvet = new("Blue velvet");
    private readonly Material _leather = new("Leather");
    private readonly Material _oak = new("Oak");
    private readonly Material _walnut = new("Walnut");
    private readonly Block _armchair = new("Armchair");
    private readonly MeshEntity _seat;

    public VariantTests()
    {
        _document.Materials.AddRange([_fabric, _velvet, _leather, _oak, _walnut]);
        _seat = new MeshEntity([new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], [new(0, 1, 2)]) { Material = _fabric };
        _armchair.Entities.Add(_seat);
        _document.Blocks.Add(_armchair);
        _armchair.VariantSets =
        [
            new VariantSet("Covering",
            [
                VariantOption.AsItIs("Fabric"),
                new VariantOption("Velvet", new Dictionary<Material, Material> { [_fabric] = _velvet }),
                new VariantOption("Leather", new Dictionary<Material, Material> { [_fabric] = _leather }),
            ]),
        ];
    }

    [Fact]
    public void Each_reference_shows_the_option_it_chose_the_first_when_none()
    {
        var plain = new BlockReference(_armchair, Transform.Identity);
        var blue = new BlockReference(_armchair, Transform.Identity)
        {
            Variants = new Dictionary<string, string> { ["Covering"] = "Velvet" },
        };
        var gone = new BlockReference(_armchair, Transform.Identity)
        {
            Variants = new Dictionary<string, string> { ["Covering"] = "Silk" }, // an option no longer there
        };

        Assert.Same(_fabric, BlockReference.Shown(_seat.Material, [plain, _seat]));
        Assert.Same(_velvet, BlockReference.Shown(_seat.Material, [blue, _seat]));
        Assert.Same(_fabric, BlockReference.Shown(_seat.Material, [gone, _seat]));
        Assert.Null(BlockReference.Shown(null, [blue, _seat]));
    }

    [Fact]
    public void Options_of_the_blocks_inside_apply_first_then_those_of_the_blocks_around()
    {
        var room = new Block("Living room");
        _document.Blocks.Add(room);
        var chair = new BlockReference(_armchair, Transform.Identity)
        {
            Variants = new Dictionary<string, string> { ["Covering"] = "Velvet" },
        };
        room.Entities.Add(chair);
        // The room makes the velvet of its armchairs leather.
        room.VariantSets = [new VariantSet("Style", [new VariantOption("Classic",
            new Dictionary<Material, Material> { [_velvet] = _leather, [_oak] = _walnut })])];
        var placed = new BlockReference(room, Transform.Identity);

        Assert.Same(_leather, BlockReference.Shown(_seat.Material, [placed, chair, _seat]));
    }

    [Fact]
    public void Choosing_an_option_is_undone_and_an_option_the_block_does_not_have_is_refused()
    {
        var reference = new BlockReference(_armchair, Transform.Identity);
        _document.Root.Entities.Add(reference);
        var changes = new List<DocumentChange>();
        _document.Changed += (_, change) => changes.Add(change);
        var command = new ChooseVariantCommand([reference], "Covering", "Leather");

        command.Apply();
        Assert.Equal("Leather", reference.Variants["Covering"]);
        Assert.Contains(changes, change => change is PropertyChanged { Property: nameof(BlockReference.Variants) });
        command.Revert();
        Assert.Empty(reference.Variants);

        Assert.Throws<EditRefusedException>(() => new ChooseVariantCommand([reference], "Covering", "Silk"));
        Assert.Throws<EditRefusedException>(() => new ChooseVariantCommand([reference], "Legs", "Oak"));
    }

    [Fact]
    public void Renaming_a_set_or_an_option_keeps_the_choices_of_the_references()
    {
        var reference = new BlockReference(_armchair, Transform.Identity)
        {
            Variants = new Dictionary<string, string> { ["Covering"] = "Velvet" },
        };
        _document.Root.Entities.Add(reference);
        VariantSet set = _armchair.VariantSets[0];
        IReadOnlyList<VariantSet> renamed =
        [
            new VariantSet("Fabric", [set.Options[0], set.Options[1] with { Name = "Blue velvet" }, set.Options[2]]),
        ];
        var command = new SetVariantSetsCommand("Rename", _armchair, renamed, _document,
            new Dictionary<string, string> { ["Covering"] = "Fabric" },
            new Dictionary<(string, string), string> { [("Fabric", "Velvet")] = "Blue velvet" });

        command.Apply();
        Assert.Equal("Blue velvet", reference.Variants["Fabric"]);
        Assert.Same(_velvet, BlockReference.Shown(_seat.Material, [reference, _seat]));
        command.Revert();
        Assert.Equal("Velvet", reference.Variants["Covering"]);
        Assert.Same(set, _armchair.VariantSets[0]);
    }

    [Fact]
    public void Sets_or_options_of_the_same_name_or_without_one_are_refused()
    {
        VariantOption a = VariantOption.AsItIs("A");
        Assert.Throws<EditRefusedException>(() => new SetVariantSetsCommand("Edit", _armchair,
            [new VariantSet("Covering", [a]), new VariantSet("Covering", [a])]));
        Assert.Throws<EditRefusedException>(() => new SetVariantSetsCommand("Edit", _armchair,
            [new VariantSet("Covering", [a, a])]));
        Assert.Throws<EditRefusedException>(() => new SetVariantSetsCommand("Edit", _armchair,
            [new VariantSet(" ", [a])]));
    }

    [Fact]
    public void A_copy_of_a_reference_keeps_its_choices_and_a_block_draft_saves_them()
    {
        var reference = new BlockReference(_armchair, Transform.Identity)
        {
            Variants = new Dictionary<string, string> { ["Covering"] = "Velvet" },
        };
        _document.Root.Entities.Add(reference);

        var copy = (BlockReference)TransformCommands.Duplicate(reference, Transform.Translation(1000, 0, 0));
        Assert.Equal("Velvet", copy.Variants["Covering"]);

        var session = new EditSession(_document);
        using var draft = new BlockDraft(_document, _armchair);
        IReadOnlyList<VariantSet> more =
            [.. draft.Copy.Root.VariantSets, new VariantSet("Legs", [VariantOption.AsItIs("Oak")])];
        draft.Session.Execute(new SetVariantSetsCommand("Add set", draft.Copy.Root, more));
        draft.Save(session);

        Assert.Equal(["Covering", "Legs"], _armchair.VariantSets.Select(set => set.Name));
        session.Undo();
        Assert.Equal(["Covering"], _armchair.VariantSets.Select(set => set.Name));
    }

    [Fact]
    public void An_option_hides_parts_of_the_block_by_their_path_from_it_and_the_reference_that_chose_it_shows_it()
    {
        // A wardrobe: a column holding a door, and a sliding door in the wardrobe itself.
        var door = new Block("Door");
        door.Entities.Add(new MeshEntity([new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], [new(0, 1, 2)]));
        var column = new Block("Column");
        var hinged = new BlockReference(door, Transform.Identity);
        column.Entities.Add(hinged);
        var wardrobe = new Block("Wardrobe");
        var inColumn = new BlockReference(column, Transform.Identity);
        var sliding = new BlockReference(door, Transform.Translation(0, 0, 100));
        wardrobe.Entities.Add(inColumn);
        wardrobe.Entities.Add(sliding);
        _document.Blocks.AddRange([door, column, wardrobe]);
        wardrobe.VariantSets =
        [
            new VariantSet("Doors",
            [
                new VariantOption("Hinged", new Dictionary<Material, Material>()) { Hidden = [[sliding]] },
                new VariantOption("Sliding", new Dictionary<Material, Material>()) { Hidden = [[inColumn, hinged]] },
            ]),
        ];
        var first = new BlockReference(wardrobe, Transform.Identity);
        var other = new BlockReference(wardrobe, Transform.Identity)
        {
            Variants = new Dictionary<string, string> { ["Doors"] = "Sliding" },
        };
        Entity panel = door.Entities[0];

        Assert.True(BlockReference.IsHiddenByVariants([first, sliding]));
        Assert.True(BlockReference.IsHiddenByVariants([first, sliding, panel])); // what it holds goes with it
        Assert.False(BlockReference.IsHiddenByVariants([first, inColumn, hinged, panel]));
        Assert.False(BlockReference.IsHiddenByVariants([other, sliding, panel]));
        Assert.True(BlockReference.IsHiddenByVariants([other, inColumn, hinged, panel]));
        Assert.False(BlockReference.IsHiddenByVariants([other, inColumn])); // the column stays
        // The door placed elsewhere, not through the column of the wardrobe, is not hidden.
        Assert.False(BlockReference.IsHiddenByVariants([new BlockReference(column, Transform.Identity), hinged, panel]));
    }

    [Fact]
    public void The_box_of_a_reference_leaves_out_the_parts_its_options_hide_even_inside_the_blocks_it_places()
    {
        // A wardrobe: a column with a post and a hinged door, and a sliding door further on and higher.
        var door = new Block("Door");
        door.Entities.Add(new MeshEntity([new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], [new(0, 1, 2)]));
        var column = new Block("Column");
        var hinged = new BlockReference(door, Transform.Identity);
        column.Entities.Add(hinged);
        column.Entities.Add(new MeshEntity([new(5, 0, 0), new(6, 0, 0), new(5, 1, 0)], [new(0, 1, 2)]));
        var wardrobe = new Block("Wardrobe");
        var inColumn = new BlockReference(column, Transform.Identity);
        var sliding = new BlockReference(door, Transform.Translation(10, 0, 100));
        wardrobe.Entities.Add(inColumn);
        wardrobe.Entities.Add(sliding);
        _document.Blocks.AddRange([door, column, wardrobe]);
        wardrobe.VariantSets =
        [
            new VariantSet("Doors",
            [
                new VariantOption("Hinged", new Dictionary<Material, Material>()) { Hidden = [[sliding]] },
                new VariantOption("Sliding", new Dictionary<Material, Material>()) { Hidden = [[inColumn, hinged]] },
            ]),
        ];
        var first = new BlockReference(wardrobe, Transform.Translation(0, 0, 1000));
        var other = new BlockReference(wardrobe, Transform.Identity)
        {
            Variants = new Dictionary<string, string> { ["Doors"] = "Sliding" },
        };

        BoundingBox hingedBox = first.GetBoundingBox();
        Assert.Equal(new Point3d(0, 0, 1000), hingedBox.Min);
        Assert.Equal(new Point3d(6, 1, 1000), hingedBox.Max);
        BoundingBox slidingBox = other.GetBoundingBox();
        Assert.Equal(new Point3d(5, 0, 0), slidingBox.Min);
        Assert.Equal(new Point3d(11, 1, 100), slidingBox.Max);
        // The block keeps the box of all its parts, and a reference that hides nothing has it too.
        Assert.Equal(new Point3d(11, 1, 100), wardrobe.GetBoundingBox().Max);
        wardrobe.VariantSets = [wardrobe.VariantSets[0] with { Options = [VariantOption.AsItIs("All")] }];
        Assert.Equal(new Point3d(0, 0, 1000), first.GetBoundingBox().Min);
        Assert.Equal(new Point3d(11, 1, 1100), first.GetBoundingBox().Max);
    }

    [Fact]
    public void A_block_draft_hides_its_own_copies_of_the_parts_and_saves_the_parts_it_hides_as_those_of_the_block()
    {
        var door = new Block("Door");
        door.Entities.Add(new MeshEntity([new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], [new(0, 1, 2)]));
        var hinged = new BlockReference(door, Transform.Identity);
        _armchair.Entities.Add(hinged);
        _document.Blocks.Add(door);
        _armchair.VariantSets =
        [
            new VariantSet("Doors", [VariantOption.AsItIs("Hinged"),
                new VariantOption("Open", new Dictionary<Material, Material>()) { Hidden = [[hinged]] }]),
        ];
        var session = new EditSession(_document);
        using var draft = new BlockDraft(_document, _armchair);
        Block copy = draft.Copy.Root;
        Entity hingedCopy = copy.Entities.Single(entity => entity is BlockReference);
        Assert.Same(hingedCopy, Assert.Single(copy.VariantSets[0].Options[1].Hidden)[0]);

        // A sliding door added in the copy, hidden by the first option.
        var slidingCopy = new BlockReference(copy.Entities.OfType<BlockReference>().First().Block, Transform.Translation(0, 0, 50));
        draft.Session.Execute(new AddEntityCommand("Add", copy, slidingCopy));
        VariantSet set = copy.VariantSets[0];
        draft.Session.Execute(new SetVariantSetsCommand("Hide", copy,
            [set with { Options = [set.Options[0] with { Hidden = [[slidingCopy]] }, set.Options[1]] }]));
        draft.Save(session);

        VariantSet saved = _armchair.VariantSets[0];
        BlockReference sliding = _armchair.Entities.OfType<BlockReference>().Single(reference => !ReferenceEquals(reference, hinged));
        Assert.Same(sliding, Assert.Single(saved.Options[0].Hidden)[0]);
        Assert.Same(hinged, Assert.Single(saved.Options[1].Hidden)[0]);
        session.Undo();
        Assert.Empty(_armchair.VariantSets[0].Options[0].Hidden);
    }
}
