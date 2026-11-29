using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;
using ModelingToolkit.IO.Gltf;
using ModelingToolkit.Kernel.Occt.IO;

namespace ModelingToolkit.Kernel.Occt.Tests;

public sealed class GltfWriterTests : IDisposable
{
    private readonly GltfReader _reader = new(new OcctGltfSceneReader());
    private readonly GltfWriter _writer = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("mtk-gltf-writer-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("CesiumMilkTruck.glb")]
    [InlineData("BoxTextured.glb")]
    [InlineData("SimpleMeshes.gltf")]
    public void A_model_written_and_read_again_places_the_same_vertices_with_the_same_materials(string asset)
    {
        Document original = _reader.Read(Asset(asset), []);

        Document copy = RoundTrip(original);

        AssertSame(Placed(original, new Dictionary<BlockReference, Transform>()),
            Placed(copy, new Dictionary<BlockReference, Transform>()));
        Assert.Equal(original.Materials.Select(material => (material.Name, material.BaseColor, material.Metallic,
                material.Roughness, material.BaseColorTexture?.Data.Length)),
            copy.Materials.Select(material => (material.Name, material.BaseColor, material.Metallic,
                material.Roughness, material.BaseColorTexture?.Data.Length)));
        // Texture coordinates come back as they were, the origin of textures being at the top in glTF only.
        Assert.Equal(Coordinates(original), Coordinates(copy));
    }

    [Fact]
    public void Nodes_of_the_same_name_keep_their_own_extras_animations_and_attachments()
    {
        var document = new Document();
        var shelf = new Layer("Shelves");
        document.AddLayer(shelf);
        var door = new Block("Door");
        door.Entities.Add(new MeshEntity([new(0, 0, 0), new(100, 0, 0), new(0, 100, 0)], [new Triangle(0, 1, 2)]));
        // An anchor followed is written only in a block placed once.
        var withHandle = new Block("Door with a handle");
        withHandle.Entities.Add(new MeshEntity([new(0, 0, 0), new(100, 0, 0), new(0, 100, 0)], [new Triangle(0, 1, 2)]));
        withHandle.Entities.Add(new AnchorEntity(Transform.Translation(50, 0, 0)) { Name = "Handle" });
        document.Blocks.AddRange([door, withHandle]);
        var first = new BlockReference(door, Transform.Identity) { Name = "Door" };
        var second = new BlockReference(withHandle, Transform.Translation(1000, 0, 0)) { Name = "Door", Layer = shelf };
        var third = new BlockReference(door, Transform.Translation(2000, 0, 0)) { Name = "Door", IsHidden = true };
        document.Root.Entities.Add(first);
        document.Root.Entities.Add(second);
        document.Root.Entities.Add(third);
        document.Animations.Add(new Animation("Open",
            [new AnimationChannel(second, AnimatedProperty.Translation, AnimationInterpolation.Linear, [0, 1], [0, 0, 0, 0, 500, 0])]));
        var handle = (AnchorEntity)withHandle.Entities[1];
        document.Attach(new Attachment(third, [second], handle, Attachment.OffsetOf(third, [second], handle)));

        Document copy = RoundTrip(document);

        BlockReference[] doors = [.. copy.Root.Entities.OfType<BlockReference>().Where(reference => reference.Name == "Door")];
        Assert.Equal(3, doors.Length);
        Assert.Equal([null, "Shelves", null], doors.Select(reference => reference.Layer?.Name));
        Assert.Equal([false, false, true], doors.Select(reference => reference.IsHidden));
        Assert.Same(doors[1], Assert.Single(Assert.Single(copy.Animations).Targets));
        Attachment attachment = Assert.Single(copy.Attachments);
        Assert.Same(doors[2], attachment.Follower);
        Assert.Same(doors[1], Assert.Single(attachment.Chain));
    }

    [Fact]
    public void Animations_written_and_read_again_place_the_parts_as_before()
    {
        Document original = _reader.Read(Asset("CesiumMilkTruck.glb"), []);

        Document copy = RoundTrip(original);

        Animation before = Assert.Single(original.Animations), after = Assert.Single(copy.Animations);
        Assert.Equal(before.Name, after.Name);
        Assert.Equal(before.Duration, after.Duration, 1e-6);
        foreach (double time in (double[])[0, 0.3, 0.77, 1.25])
        {
            AssertSame(Placed(original, before.PoseAt(time)), Placed(copy, after.PoseAt(time)));
        }
    }

    [Fact]
    public void The_model_space_gives_the_scene_its_name_with_no_node_around_it_and_hidden_entities_stay_hidden()
    {
        Document original = _reader.Read(Asset("CesiumMilkTruck.glb"), []);
        original.Root.Name = "Truck model";
        BlockReference wheel = Assert.Single(original.Blocks.SelectMany(block => block.Entities)
            .OfType<BlockReference>(), reference => reference.Name == "Wheels");
        wheel.IsHidden = true;
        Material textured = original.Materials.First(material => material.BaseColorTexture is not null);
        textured.TextureSize = 250;
        string rootName = original.Root.Name;

        Document copy = RoundTrip(original);

        Assert.Equal(rootName, copy.Root.Name);
        Assert.Equal(original.Root.Entities.Count, copy.Root.Entities.Count); // none wraps them
        Assert.True(copy.Blocks.SelectMany(block => block.Entities).OfType<BlockReference>()
            .Single(reference => reference.Name == "Wheels").IsHidden);
        Assert.Equal(250, copy.Materials.Single(material => material.Name == textured.Name).TextureSize);
    }

    [Fact]
    public void Anchors_are_empty_nodes_and_attachments_survive_a_round_trip()
    {
        var document = new Document();
        MeshEntity Triangle() => new([new(0, 0, 0), new(100, 0, 0), new(0, 100, 0)], [new(0, 1, 2)]);
        var leaf = new Block("Leaf") { Entities = { Triangle() } };
        var end = new AnchorEntity(Transform.Translation(450, 0, 760) * Transform.Rotation(Point3d.Origin, Vector3d.UnitZ, Math.PI / 2))
            { Name = "End" };
        leaf.Entities.Add(end);
        var chair = new Block("Chair") { Entities = { Triangle() } };
        chair.Entities.Add(new AnchorEntity(Transform.Translation(0, 0, 1200), AnchorKind.PointOfView) { Name = "Sitting" });
        var table = new Block("Table");
        var leafReference = new BlockReference(leaf, Transform.Translation(900, 0, 0)) { Name = "Leaf" };
        table.Entities.Add(leafReference);
        document.Blocks.AddRange([leaf, chair, table]);
        var tableReference = new BlockReference(table, Transform.Translation(0, 1000, 0)) { Name = "Table" };
        var chairReference = new BlockReference(chair, Transform.Translation(1500, 1000, 0)) { Name = "Chair" };
        document.Root.Entities.Add(tableReference);
        document.Root.Entities.Add(chairReference);
        document.Attach(new Attachment(chairReference, [tableReference, leafReference], end,
            Attachment.OffsetOf(chairReference, [tableReference, leafReference], end)));
        tableReference.IsHidden = true; // in the extras

        Document copy = RoundTrip(document);

        BlockReference Named(string name) =>
            copy.Blocks.Prepend(copy.Root).SelectMany(block => block.Entities).OfType<BlockReference>().Single(r => r.Name == name);
        AnchorEntity copiedEnd = Assert.Single(Named("Leaf").Block.Entities.OfType<AnchorEntity>());
        Assert.Equal(("End", AnchorKind.Attach), (copiedEnd.Name, copiedEnd.Kind));
        Assert.Equal(450, copiedEnd.Point.X, 1e-6);
        Assert.Equal(760, copiedEnd.Point.Z, 1e-6);
        Assert.Equal(1, copiedEnd.Placement.ApplyVector(Vector3d.UnitX).Y, 1e-6); // still turned a quarter
        Assert.Equal(AnchorKind.PointOfView, Assert.Single(Named("Chair").Block.Entities.OfType<AnchorEntity>()).Kind);
        Assert.True(Named("Table").IsHidden);
        Attachment attachment = Assert.Single(copy.Attachments);
        Assert.Same(Named("Chair"), attachment.Follower);
        Assert.Equal([Named("Table"), Named("Leaf")], attachment.Chain);
        Assert.True(attachment.IsActive);

        // It works as before: the table moved, the chair goes with it.
        Named("Table").Transform = Transform.Translation(0, 2000, 0);
        Assert.Equal(2000, Named("Chair").Transform.Apply(Point3d.Origin).Y, 1e-6);
    }

    [Fact]
    public void The_names_of_nodes_that_hold_only_geometry_survive_a_round_trip()
    {
        var document = new Document();
        MeshEntity Triangle(string name, double x) => new(
            [new(x, 0, 0), new(x + 100, 0, 0), new(x, 100, 0)], [new(0, 1, 2)]) { Name = name };
        document.Root.Entities.Add(Triangle("Sconce", 0));
        var part = new Block("Fittings") { Entities = { Triangle("Vent", 300), Triangle("Grille", 600) } };
        document.Blocks.Add(part);
        document.Root.Entities.Add(new BlockReference(part, Transform.Translation(0, 500, 0)) { Name = "Fittings" });

        Document copy = RoundTrip(document);

        string?[] names = [.. copy.Blocks.Prepend(copy.Root).SelectMany(block => block.Entities).OfType<MeshEntity>()
            .Select(mesh => mesh.Name)];
        Assert.Equal(["Grille", "Sconce", "Vent"], names.Order());
    }

    [Fact]
    public void A_component_stretched_along_one_axis_stays_stretched()
    {
        var document = new Document();
        var part = new Block("Shelf") { Entities = { new MeshEntity(
            [new(0, 0, 0), new(100, 0, 0), new(0, 100, 0), new(0, 0, 100)], [new(0, 1, 2), new(0, 1, 3)]) } };
        document.Blocks.Add(part);
        document.Root.Entities.Add(new BlockReference(part,
            Transform.Translation(500, 0, 0) * new Transform(3, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0)) { Name = "Shelf" });
        document.Root.Entities.Add(new BlockReference(part, Transform.Identity) { Name = "Other" });

        Document copy = RoundTrip(document);

        BoundingBox box = copy.Root.Entities.Single(entity => entity.Name == "Shelf").GetBoundingBox();
        Assert.Equal(500, box.Min.X, precision: 3);
        Assert.Equal(800, box.Max.X, precision: 3);
        Assert.Equal(100, box.Max.Y, precision: 3);
    }

    [Fact]
    public void What_glTF_cannot_hold_is_reported()
    {
        var document = new Document();
        document.Root.Entities.Add(new GuideEntity(default, Vector3d.UnitX));
        var kernel = new OcctKernel();
        document.Root.Entities.Add(new BrepEntity(kernel, kernel.MakeBox(10, 20, 30)));
        var warnings = new List<string>();

        _writer.Write(document, Path.Combine(_folder, "shapes.glb"), warnings);

        Assert.Contains(warnings, warning => warning.Contains("guide"));
        Assert.Contains(warnings, warning => warning.Contains("B-rep"));
        Document copy = _reader.Read(Path.Combine(_folder, "shapes.glb"), []);
        BoundingBox box = copy.GetBoundingBox();
        Assert.Equal(10, box.Max.X - box.Min.X, 1e-3);
        Assert.Equal(30, box.Max.Z - box.Min.Z, 1e-3);
    }

    [Fact]
    public void Saving_again_what_was_read_adds_no_level_to_a_mesh_placed_in_several_places()
    {
        // A plate placed twice in a cabinet, and the cabinet in the model, as a file of another program holds them.
        var document = new Document();
        var cabinet = new Block("Cabinet");
        var plate = new Block("Plate");
        plate.Entities.Add(new MeshEntity(
            [new(0, 0, 0), new(100, 0, 0), new(100, 100, 0)], [new(0, 1, 2)]));
        cabinet.Entities.Add(new BlockReference(plate, Transform.Identity));
        cabinet.Entities.Add(new BlockReference(plate, Transform.Translation(0, 0, 500)));
        document.Blocks.AddRange([cabinet, plate]);
        document.Root.Entities.Add(new BlockReference(cabinet, Transform.Identity) { Name = "Cabinet" });

        Document once = RoundTrip(document);
        Document twice = RoundTrip(once);
        Document thrice = RoundTrip(twice);

        static int Depth(Block block) =>
            1 + block.Entities.OfType<BlockReference>().Select(reference => Depth(reference.Block)).DefaultIfEmpty(0).Max();
        Assert.Equal(Depth(once.Root), Depth(twice.Root));
        Assert.Equal(Depth(once.Root), Depth(thrice.Root));
        Assert.Equal(once.Blocks.Count, thrice.Blocks.Count);
    }

    [Fact]
    public void A_component_of_a_single_mesh_placed_once_stays_a_component_turned_as_it_was()
    {
        // As a model imported from a file of a single mesh: its block, placed once, turned.
        var document = new Document();
        var chair = new Block("Chair");
        chair.Entities.Add(new MeshEntity([new(0, 0, 0), new(100, 0, 0), new(0, 100, 0)], [new(0, 1, 2)]) { Name = "Seat" });
        document.Blocks.Add(chair);
        Transform turned = Transform.Translation(500, 0, 0) * Transform.Rotation(Point3d.Origin, Vector3d.UnitZ, Math.PI / 4);
        document.Root.Entities.Add(new BlockReference(chair, turned));

        Document once = RoundTrip(document);
        Document twice = RoundTrip(once);

        foreach (Document copy in new[] { once, twice })
        {
            BlockReference reference = Assert.IsType<BlockReference>(Assert.Single(copy.Root.Entities));
            Assert.Equal("Chair", reference.Name ?? reference.Block.Name);
            Assert.Equal("Seat", Assert.IsType<MeshEntity>(Assert.Single(reference.Block.Entities)).Name);
            Point3d corner = reference.Transform.Apply(new Point3d(100, 0, 0));
            Assert.Equal(500 + 100 / Math.Sqrt(2), corner.X, 1e-3);
            Assert.Equal(100 / Math.Sqrt(2), corner.Y, 1e-3);
        }
    }

    [Fact]
    public void Layers_survive_a_round_trip_with_the_references_and_meshes_on_them()
    {
        var document = new Document();
        var living = new Layer("Living room");
        var systems = new Layer("Systems") { IsHidden = true };
        document.AddLayer(living);
        document.AddLayer(systems);
        var table = new Block("Table")
        {
            Entities = { new MeshEntity([new(0, 0, 0), new(100, 0, 0), new(0, 100, 0)], [new(0, 1, 2)]) { Name = "Top" } },
        };
        document.Blocks.Add(table);
        document.Root.Entities.Add(new BlockReference(table, Transform.Identity) { Name = "Table", Layer = living });
        document.Root.Entities.Add(new BlockReference(table, Transform.Translation(500, 0, 0)) { Name = "Table" });
        document.Root.Entities.Add(new MeshEntity([new(0, 0, 0), new(10, 0, 0), new(0, 10, 0)], [new(0, 1, 2)])
        {
            Name = "Socket",
            Layer = systems,
        });

        Document copy = RoundTrip(document);

        Assert.Equal(["Living room", "Systems"], copy.Layers.Select(layer => layer.Name));
        Assert.Equal([false, true], copy.Layers.Select(layer => layer.IsHidden));
        BlockReference[] tables = [.. copy.Root.Entities.OfType<BlockReference>().Where(reference => reference.Name == "Table")];
        Assert.Equal(["Living room", null], tables.Select(reference => reference.Layer?.Name));
        Entity socket = copy.Blocks.Prepend(copy.Root).SelectMany(block => block.Entities).Single(entity => entity.Name == "Socket");
        Assert.Same(copy.Layers[1], socket.Layer);
    }

    [Fact]
    public void Variants_survive_a_round_trip_with_a_textured_material_that_no_mesh_shows()
    {
        var document = new Document();
        var fabric = new Material("Fabric") { BaseColor = new Color(0.8f, 0.8f, 0.7f) };
        var texture = new Texture("velvet", "image/png", Convert.FromBase64String(Pixel));
        var velvet = new Material("Velvet") { BaseColorTexture = texture, TextureSize = 250, Roughness = 0.4f };
        document.Materials.AddRange([fabric, velvet]);
        document.Textures.Add(texture);
        var armchair = new Block("Armchair")
        {
            Entities = { new MeshEntity([new(0, 0, 0), new(100, 0, 0), new(0, 100, 0)], [new(0, 1, 2)]) { Material = fabric } },
            VariantSets =
            [
                new VariantSet("Covering", [VariantOption.AsItIs("Fabric"),
                    new VariantOption("Velvet", new Dictionary<Material, Material> { [fabric] = velvet })]),
            ],
        };
        document.Blocks.Add(armchair);
        document.Root.Entities.Add(new BlockReference(armchair, Transform.Identity)
        {
            Name = "Left",
            Variants = new Dictionary<string, string> { ["Covering"] = "Velvet" },
        });
        document.Root.Entities.Add(new BlockReference(armchair, Transform.Translation(1000, 0, 0)) { Name = "Right" });

        Document copy = RoundTrip(document);

        var left = (BlockReference)copy.Root.Entities.Single(entity => entity.Name == "Left");
        var right = (BlockReference)copy.Root.Entities.Single(entity => entity.Name == "Right");
        Assert.Single(right.Block.VariantSets); // glTF nodes have one parent: each reference has a block of its own
        VariantSet set = Assert.Single(left.Block.VariantSets);
        Assert.Equal(["Fabric", "Velvet"], set.Options.Select(option => option.Name));
        (Material replaced, Material replacement) = Assert.Single(set.Options[1].Materials);
        Assert.Equal("Fabric", replaced.Name);
        Assert.Equal("Velvet", replacement.Name);
        Assert.Equal(0.4f, replacement.Roughness, precision: 3);
        Assert.Equal(250, replacement.TextureSize);
        Assert.Equal(texture.Data, replacement.BaseColorTexture!.Data);
        Assert.Contains(replacement, copy.Materials);
        Assert.Equal("Velvet", left.Variants["Covering"]);
        Assert.Empty(right.Variants);
        List<Entity> path = [left];
        while (path[^1] is BlockReference { Block.Entities: [var inner] })
        {
            path.Add(inner);
        }
        MeshEntity seat = Assert.IsType<MeshEntity>(path[^1]);
        Assert.Same(replacement, BlockReference.Shown(seat.Material, path));
    }

    [Fact]
    public void The_parts_that_options_hide_survive_a_round_trip_as_the_nodes_under_the_node_of_the_block()
    {
        var document = new Document();
        MeshEntity Panel() => new([new(0, 0, 0), new(100, 0, 0), new(0, 100, 0)], [new(0, 1, 2)]);
        var door = new Block("Door") { Entities = { Panel() } };
        var hinged = new BlockReference(door, Transform.Identity) { Name = "Hinged door" };
        var column = new Block("Column") { Entities = { hinged, Panel() } };
        var inColumn = new BlockReference(column, Transform.Identity) { Name = "Column" };
        var sliding = new BlockReference(door, Transform.Translation(0, 0, 100)) { Name = "Sliding door" };
        var wardrobe = new Block("Wardrobe")
        {
            Entities = { inColumn, sliding },
            VariantSets =
            [
                new VariantSet("Doors",
                [
                    new VariantOption("Hinged", new Dictionary<Material, Material>()) { Hidden = [[sliding]] },
                    new VariantOption("Sliding", new Dictionary<Material, Material>()) { Hidden = [[inColumn, hinged]] },
                ]),
            ],
        };
        document.Blocks.AddRange([door, column, wardrobe]);
        document.Root.Entities.Add(new BlockReference(wardrobe, Transform.Identity) { Name = "Wardrobe" });

        Document copy = RoundTrip(document);

        var placed = (BlockReference)copy.Root.Entities.Single(entity => entity.Name == "Wardrobe");
        VariantSet set = Assert.Single(placed.Block.VariantSets);
        Entity copiedSliding = placed.Block.Entities.Single(entity => entity.Name == "Sliding door");
        var copiedColumn = (BlockReference)placed.Block.Entities.Single(entity => entity.Name == "Column");
        Entity copiedHinged = copiedColumn.Block.Entities.Single(entity => entity.Name == "Hinged door");
        Assert.Equal([copiedSliding], Assert.Single(set.Options[0].Hidden));
        Assert.Equal([copiedColumn, copiedHinged], Assert.Single(set.Options[1].Hidden));
    }

    [Fact]
    public void An_option_replaces_the_material_of_its_block_when_other_materials_have_the_same_name()
    {
        var document = new Document();
        var green = new Material("material_0") { BaseColor = new Color(0.1f, 0.6f, 0.2f) };
        var grey = new Material("material_0") { BaseColor = new Color(0.5f, 0.5f, 0.5f) };
        var orange = new Material("Orange") { BaseColor = new Color(0.9f, 0.4f, 0.1f) };
        document.Materials.AddRange([green, grey, orange]);
        MeshEntity Mesh(Material material) =>
            new([new(0, 0, 0), new(100, 0, 0), new(0, 100, 0)], [new(0, 1, 2)]) { Material = material };
        var armchair = new Block("Armchair")
        {
            Entities = { Mesh(green) },
            VariantSets = [new VariantSet("Covering", [VariantOption.AsItIs("Green"),
                new VariantOption("Orange", new Dictionary<Material, Material> { [green] = orange })])],
        };
        var shelf = new Block("Shelf") { Entities = { Mesh(grey) } };
        document.Blocks.AddRange([shelf, armchair]);
        document.Root.Entities.Add(new BlockReference(shelf, Transform.Identity) { Name = "Shelf" });
        document.Root.Entities.Add(new BlockReference(armchair, Transform.Translation(500, 0, 0)) { Name = "Armchair" });

        Document copy = RoundTrip(document);

        var placed = (BlockReference)copy.Root.Entities.Single(entity => entity.Name == "Armchair");
        Material replaced = Assert.Single(placed.Block.VariantSets[0].Options[1].Materials).Key;
        Assert.Equal(new Color(0.1f, 0.6f, 0.2f), replaced.BaseColor); // the green of the armchair, not the grey
    }

    [Fact]
    public void The_variants_of_other_programs_become_a_set_of_the_model()
    {
        var document = new Document();
        var fabric = new Material("Fabric");
        var velvet = new Material("Velvet") { BaseColor = new Color(0.1f, 0.2f, 0.6f) };
        document.Materials.AddRange([fabric, velvet]);
        var armchair = new Block("Armchair")
        {
            Entities = { new MeshEntity([new(0, 0, 0), new(100, 0, 0), new(0, 100, 0)], [new(0, 1, 2)]) { Material = fabric } },
            VariantSets = [new VariantSet("Covering", [new VariantOption("Velvet",
                new Dictionary<Material, Material> { [fabric] = velvet })])],
        };
        document.Blocks.Add(armchair);
        document.Root.Entities.Add(new BlockReference(armchair, Transform.Identity) { Name = "Armchair" });
        string path = Path.Combine(_folder, "khr.glb");
        _writer.Write(document, path);
        // As another program would write it: KHR_materials_variants only.
        GltfFiles.EditJson(path, json =>
        {
            json["asset"]!["generator"] = "Another program";
            foreach (System.Text.Json.Nodes.JsonNode? node in json["nodes"]!.AsArray())
            {
                node!.AsObject().Remove("extras");
            }
        });

        Document read = _reader.Read(path, []);

        VariantSet set = Assert.Single(read.Root.VariantSets);
        Assert.Equal(["As it is", "Covering: Velvet"], set.Options.Select(option => option.Name));
        (Material replaced, Material replacement) = Assert.Single(set.Options[1].Materials);
        Assert.Equal(("Fabric", "Velvet"), (replaced.Name, replacement.Name));
        Assert.Equal(new Color(0.1f, 0.2f, 0.6f), replacement.BaseColor);
    }

    // A PNG of one white pixel.
    private const string Pixel =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8/5+hHgAHggJ/PchI7wAAAABJRU5ErkJggg==";

    private Document RoundTrip(Document document)
    {
        string path = Path.Combine(_folder, Guid.NewGuid() + ".glb");
        _writer.Write(document, path);
        return _reader.Read(path, []);
    }

    private static string Asset(string name) => Path.Combine(AppContext.BaseDirectory, "assets", "gltf", name);

    // The vertices of the meshes in the model space, sorted, with references moved by a pose.
    private static List<Point3d> Placed(Document document, IReadOnlyDictionary<BlockReference, Transform> pose)
    {
        var points = new List<Point3d>();
        Visit(document.Root, Transform.Identity);
        return [.. points.OrderBy(p => Math.Round(p.X, 1)).ThenBy(p => Math.Round(p.Y, 1)).ThenBy(p => Math.Round(p.Z, 1))];

        void Visit(Block block, Transform placement)
        {
            foreach (Entity entity in block.Entities)
            {
                if (entity is MeshEntity mesh)
                {
                    points.AddRange(mesh.Vertices.Select(placement.Apply));
                }
                else if (entity is BlockReference reference)
                {
                    Visit(reference.Block, placement * pose.GetValueOrDefault(reference, reference.Transform));
                }
            }
        }
    }

    private static List<(double, double)> Coordinates(Document document) =>
        [.. document.Blocks.Prepend(document.Root).SelectMany(block => block.Entities).OfType<MeshEntity>()
            .SelectMany(mesh => mesh.TextureCoordinates ?? [])
            .Select(uv => (Math.Round(uv.X, 4), Math.Round(uv.Y, 4))).Order()];

    private static void AssertSame(List<Point3d> expected, List<Point3d> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int index = 0; index < expected.Count; index++)
        {
            Assert.Equal(expected[index].X, actual[index].X, 0.01);
            Assert.Equal(expected[index].Y, actual[index].Y, 0.01);
            Assert.Equal(expected[index].Z, actual[index].Z, 0.01);
        }
    }
}
