using System.Text.Json;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.IO;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.IO.Gltf;

/// <summary>
/// Reads glTF files (.gltf, .glb): the geometry through a reader of the geometry kernel, which builds the blocks,
/// meshes, materials and textures of the scene, then, from the JSON read once, what the kernel leaves out: the name of the
/// scene, the animations, the variants, the anchors and attachments, the layers and the hidden nodes. The nodes are
/// told apart by the tags of a copy of the file that the kernel reads (see <see cref="GltfPreparation"/>).
/// </summary>
public sealed class GltfReader(IGltfSceneReader scenes) : IDocumentReader
{
    public string FormatName => "glTF";

    public IReadOnlyList<string> Extensions { get; } = [".gltf", ".glb"];

    public Document Read(string path, ICollection<string> warnings, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(warnings);
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"File '{path}' does not exist.", fullPath);
        }

        using GltfFile file = GltfFile.Load(fullPath);
        GltfExtensions.Check(file, warnings);
        GltfScene scene;
        string? copy = GltfPreparation.WriteCopy(file);
        try
        {
            scene = scenes.Read(copy ?? fullPath, warnings, progress, cancellationToken);
        }
        finally
        {
            if (copy is not null)
            {
                File.Delete(copy);
            }
        }

        Document document = scene.Document;
        var nodes = new GltfNodes(file, scene);
        DropAxisNode(document, nodes);
        ReadSceneName(file, document);
        ReadAnimations(file, nodes, document, warnings);
        ReadExtras(file, nodes, document);
        ReadAnchors(file, nodes, document, warnings);
        return document;
    }

    // OpenCASCADE puts the nodes of the scene under one of its own, "Yup2Zup", which turns the axes of glTF into its
    // own; the file has no such node, so its entities, turned as it turns them, are those of the model space.
    private static void DropAxisNode(Document document, GltfNodes nodes)
    {
        if (document.Root.Entities is [BlockReference { Name: "Yup2Zup", IsHidden: false } wrapper] &&
            wrapper.Block != document.Root &&
            document.Blocks.SelectMany(block => block.Entities).OfType<BlockReference>()
                .All(reference => reference == wrapper || reference.Block != wrapper.Block))
        {
            Transform turn = wrapper.Transform;
            Block block = wrapper.Block;
            document.Root.Entities.Remove(wrapper);
            while (block.Entities.Count > 0)
            {
                Entity entity = block.Entities[0];
                block.Entities.RemoveAt(0);
                if (entity is BlockReference reference)
                {
                    reference.Transform = turn * reference.Transform;
                    document.Root.Entities.Add(reference);
                }
                else
                {
                    Entity turned = Core.Editing.TransformCommands.Duplicate(entity, turn);
                    nodes.Replace(entity, turned);
                    document.Root.Entities.Add(turned);
                }
            }
            document.Blocks.Remove(block);
        }
    }

    // The layer of the model of that name, listed when it is not yet.
    private static Layer LayerNamed(Document document, string name)
    {
        if (document.Layers.FirstOrDefault(layer => layer.Name == name) is { } known)
        {
            return known;
        }
        var layer = new Layer(name);
        document.AddLayer(layer);
        return layer;
    }

    // The name of the scene, when it has one, is the name of the model; the layers the toolkit lists in its extras are
    // those of the model.
    private static void ReadSceneName(GltfFile file, Document document)
    {
        try
        {
            JsonElement root = file.Root;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("scenes", out JsonElement scenes) &&
                scenes.ValueKind == JsonValueKind.Array && scenes.GetArrayLength() > 0)
            {
                int index = root.TryGetProperty("scene", out JsonElement chosen) && chosen.TryGetInt32(out int number) &&
                    number >= 0 && number < scenes.GetArrayLength() ? number : 0;
                JsonElement scene = scenes[index];
                if (scene.ValueKind == JsonValueKind.Object && scene.TryGetProperty("name", out JsonElement name) &&
                    name.ValueKind == JsonValueKind.String && name.GetString() is { Length: > 0 } text)
                {
                    document.Root.Name = text;
                }
                if (GltfFile.Extra(scene, "site") is { ValueKind: JsonValueKind.Object } site)
                {
                    document.Site = SiteOf(site);
                }
                if (scene.ValueKind == JsonValueKind.Object && scene.TryGetProperty("extras", out JsonElement extras) &&
                    extras.ValueKind == JsonValueKind.Object && extras.TryGetProperty("layers", out JsonElement layers) &&
                    layers.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement layer in layers.EnumerateArray())
                    {
                        if (layer.ValueKind == JsonValueKind.Object && layer.TryGetProperty("name", out JsonElement layerName) &&
                            layerName.ValueKind == JsonValueKind.String && LayerNamed(document, layerName.GetString()!) is { } made)
                        {
                            made.IsHidden = layer.TryGetProperty("hidden", out JsonElement hidden) &&
                                hidden.ValueKind == JsonValueKind.True;
                        }
                    }
                }
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException or IOException
                                              or InvalidOperationException)
        {
        }
    }

    // The site the toolkit writes in the extras of the scene; what it lacks, or cannot be read, takes the default.
    private static Site SiteOf(JsonElement entry)
    {
        double Number(string name, double fallback) =>
            entry.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
                ? value.GetDouble()
                : fallback;
        Site site = Site.Default;
        float[] ground = entry.TryGetProperty("groundColor", out JsonElement color) && color.ValueKind == JsonValueKind.Array &&
            color.GetArrayLength() == 3 && color.EnumerateArray().All(c => c.ValueKind == JsonValueKind.Number)
            ? [.. color.EnumerateArray().Select(c => (float)c.GetDouble())]
            : [site.GroundColor.R, site.GroundColor.G, site.GroundColor.B];
        DateOnly? date = entry.TryGetProperty("date", out JsonElement day) && day.ValueKind == JsonValueKind.String &&
            DateOnly.TryParseExact(day.GetString(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateOnly parsed)
            ? parsed
            : null;
        return new Site
        {
            Latitude = Number("latitude", site.Latitude),
            NorthAngle = Number("northAngle", site.NorthAngle),
            TimeOfDay = Number("timeOfDay", site.TimeOfDay),
            Cloudiness = Number("cloudiness", site.Cloudiness),
            Date = date,
            GroundColor = new Color(ground[0], ground[1], ground[2]),
        }.Normalized();
    }

    // The geometry is read already: animations that cannot be read leave it as it is.
    private static void ReadAnimations(GltfFile file, GltfNodes nodes, Document document, ICollection<string> warnings)
    {
        var found = new List<string>();
        try
        {
            document.Animations.AddRange(GltfAnimations.Read(file, nodes, found));
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException or IOException
                                              or InvalidOperationException or ArgumentException)
        {
            found.Add($"The animations cannot be read: {exception.Message}");
        }
        foreach (string warning in found.Distinct())
        {
            warnings.Add(warning);
        }
    }

    // What the toolkit writes in the extras of glTF, which OpenCASCADE ignores: the hidden nodes and the layers of the
    // geometry, and the size of the textures of materials; and the metalness of materials with a texture of it. Extras
    // that cannot be read are of no harm.
    private static void ReadExtras(GltfFile file, GltfNodes nodes, Document document)
    {
        try
        {
            for (int index = 0; index < file.Nodes.Count; index++)
            {
                JsonElement node = file.Nodes[index];
                if (GltfFile.Extra(node, "anchor") is not null || nodes.EntityOf(index) is not { } entity)
                {
                    continue;
                }
                if (GltfFile.Extra(node, "hidden") is { ValueKind: JsonValueKind.True })
                {
                    entity.IsHidden = true;
                }
                if (GltfFile.Extra(node, "layer") is { ValueKind: JsonValueKind.String } layer)
                {
                    entity.Layer = LayerNamed(document, layer.GetString()!);
                }
            }
            var materials = document.Materials.ToLookup(material => material.Name);
            foreach (JsonElement entry in GltfFile.Items(file.Root, "materials"))
            {
                TextureMetalness(entry, materials);
                if (GltfFile.Extra(entry, "textureSize") is { ValueKind: JsonValueKind.Number } size &&
                    GltfFile.NameOf(entry) is { } name && size.GetDouble() > 0)
                {
                    foreach (Material material in materials[name])
                    {
                        material.TextureSize = (float)size.GetDouble();
                    }
                }
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
        }

        // glTF makes the metallic factor 1 when a file leaves it out, and with a texture of metalness and roughness the
        // factors only scale it: the material would be all metal, white and shadowless, where the files that leave it
        // out are of materials that are not. So it is 0 then; a factor that the file states is kept, unless a texture
        // of it comes with it, which is not read.
        static void TextureMetalness(JsonElement entry, ILookup<string, Material> materials)
        {
            if (!entry.TryGetProperty("name", out JsonElement name) || name.ValueKind != JsonValueKind.String)
            {
                return;
            }
            bool stated = entry.TryGetProperty("pbrMetallicRoughness", out JsonElement pbr) &&
                pbr.ValueKind == JsonValueKind.Object;
            if (!stated || !pbr.TryGetProperty("metallicFactor", out _) || pbr.TryGetProperty("metallicRoughnessTexture", out _))
            {
                foreach (Material material in materials[name.GetString()!])
                {
                    material.Metallic = 0;
                }
            }
        }

    }

    // The anchors that the toolkit writes as empty nodes, which OpenCASCADE leaves out, each with its kind in its extras,
    // put in the block of the reference of the node above it; the attachments, in the extras of the nodes that follow
    // them; the variants; and the matrices that stretch nodes. An anchor or an attachment whose reference cannot be
    // found is left out, with a warning.
    private static void ReadAnchors(GltfFile file, GltfNodes nodes, Document document, ICollection<string> warnings)
    {
        try
        {
            IReadOnlyList<JsonElement> all = file.Nodes;
            Dictionary<int, int> parents = file.Parents;

            // A node stretched, scaled more along some axes than others, which OpenCASCADE reads scaled the same in every
            // direction: its reference takes the matrix of the node.
            for (int index = 0; index < all.Count; index++)
            {
                if (GltfFile.Extra(all[index], "anchor") is null && Matrix(all[index]) is var matrix && IsStretch(matrix) &&
                    nodes.ReferenceOf(index) is { } stretched)
                {
                    stretched.Transform = FromGltf(matrix);
                }
            }

            new GltfVariants(file.Root, file.Binary, document).Read(all, nodes.ReferenceOf,
                node => parents.TryGetValue(node, out int parent) ? parent : null);

            var anchors = new Dictionary<int, AnchorEntity>();
            int lost = 0;
            for (int index = 0; index < all.Count; index++)
            {
                if (GltfFile.Extra(all[index], "anchor") is not { ValueKind: JsonValueKind.String } kind)
                {
                    continue;
                }
                if (!parents.TryGetValue(index, out int parent) || nodes.ReferenceOf(parent) is not { } holder)
                {
                    lost++;
                    continue;
                }
                var anchor = new AnchorEntity(FromGltf(Matrix(all[index])),
                    kind.GetString() == "pointOfView" ? AnchorKind.PointOfView : AnchorKind.Attach)
                {
                    Name = GltfFile.NameOf(all[index]),
                };
                if (GltfFile.Extra(all[index], "layer") is { ValueKind: JsonValueKind.String } anchorLayer)
                {
                    anchor.Layer = LayerNamed(document, anchorLayer.GetString()!);
                }
                holder.Block.Entities.Add(anchor);
                anchors[index] = anchor;
            }
            for (int index = 0; index < all.Count; index++)
            {
                if (GltfFile.Extra(all[index], "follows") is not { ValueKind: JsonValueKind.Number } follows ||
                    !follows.TryGetInt32(out int anchorNode))
                {
                    continue;
                }
                // A node of the scene has no node above it: the chain is then from the top of the scene.
                int top = parents.GetValueOrDefault(index, -1);
                if (nodes.ReferenceOf(index) is not { } follower || !anchors.TryGetValue(anchorNode, out AnchorEntity? anchor) ||
                    Chain(anchorNode, top) is not { } chainNodes ||
                    chainNodes.Select(nodes.ReferenceOf).ToList() is not { } chain || chain.Contains(null))
                {
                    lost++;
                    continue;
                }
                try
                {
                    BlockReference[] links = [.. chain.Select(reference => reference!)];
                    document.Attach(new Attachment(follower, links, anchor, Attachment.OffsetOf(follower, links, anchor)));
                }
                catch (ArgumentException)
                {
                    lost++;
                }
            }
            if (lost > 0)
            {
                warnings.Add(nodes.AreTagged
                    ? $"{lost} anchor(s) or attachment(s) are left out: the components they belong to are not in the model."
                    : $"{lost} anchor(s) or attachment(s) are left out: the components they belong to cannot be told apart by their names.");
            }

            // The nodes from below the one given down to the one holding the anchor; null if it is not under it.
            List<int>? Chain(int anchorNode, int top)
            {
                var chain = new List<int>();
                for (int node = parents.GetValueOrDefault(anchorNode, -1); node != top; node = parents.GetValueOrDefault(node, -1))
                {
                    if (node < 0)
                    {
                        return null;
                    }
                    chain.Insert(0, node);
                }
                return chain;
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
        }

        // Whether the axes of a transform differ in length, or are not square.
        static bool IsStretch(Transform t)
        {
            Vector3d x = t.ApplyVector(Vector3d.UnitX), y = t.ApplyVector(Vector3d.UnitY), z = t.ApplyVector(Vector3d.UnitZ);
            double length = x.Length, tolerance = 1e-6 * Math.Max(length, 1e-9);
            return Math.Abs(y.Length - length) > tolerance || Math.Abs(z.Length - length) > tolerance ||
                Math.Abs(x.Dot(y)) > tolerance * length || Math.Abs(y.Dot(z)) > tolerance * length ||
                Math.Abs(z.Dot(x)) > tolerance * length;
        }

        // The matrix of a node, by columns; the identity for none.
        static Transform Matrix(JsonElement node)
        {
            if (node.TryGetProperty("matrix", out JsonElement matrix) && matrix.ValueKind == JsonValueKind.Array &&
                matrix.GetArrayLength() == 16)
            {
                double[] m = [.. matrix.EnumerateArray().Select(value => value.GetDouble())];
                return new Transform(m[0], m[4], m[8], m[12], m[1], m[5], m[9], m[13], m[2], m[6], m[10], m[14]);
            }
            return Transform.Identity;
        }
    }

    // A transformation of glTF in the toolkit: conjugated by the rotation of the axes, in millimetres.
    private static Transform FromGltf(Transform t)
    {
        static Vector3d From(Vector3d v) => new(v.X, -v.Z, v.Y);
        static Vector3d To(Vector3d v) => new(v.X, v.Z, -v.Y);
        Vector3d[] columns = [.. new[] { Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ }
            .Select(axis => From(t.ApplyVector(To(axis))))];
        Vector3d translation = From(new Vector3d(t.M03, t.M13, t.M23)) * 1000;
        return new Transform(
            columns[0].X, columns[1].X, columns[2].X, translation.X,
            columns[0].Y, columns[1].Y, columns[2].Y, translation.Y,
            columns[0].Z, columns[1].Z, columns[2].Z, translation.Z);
    }
}
