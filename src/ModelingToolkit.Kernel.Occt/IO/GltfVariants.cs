using System.Text.Json;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Kernel.Occt.IO;

/// <summary>
/// Reads the variants of a glTF file into a document that OpenCASCADE read: the sets of variants of blocks and the
/// options chosen, from the extras that <see cref="GltfWriter"/> writes; in files of other programs, the variants of
/// KHR_materials_variants, as a set of the model. The materials that only variants use, which OpenCASCADE leaves out as
/// no mesh shows them, are made from the file.
/// </summary>
internal sealed class GltfVariants
{
    private const string Generator = "Modeling Toolkit";

    private readonly JsonElement _root;
    private readonly byte[]? _binary;
    private readonly Document _document;
    private readonly Dictionary<int, Material> _materials = [];

    public GltfVariants(JsonElement root, byte[]? binary, Document document)
    {
        _root = root;
        _binary = binary;
        _document = document;
    }

    /// <summary>
    /// Gives the references of the nodes their sets of variants and choices, and the model those of the scene or of
    /// KHR_materials_variants.
    /// </summary>
    /// <param name="referenceOf">The reference that a node was read as; null for none.</param>
    /// <param name="parentOf">The node above a node; null for a node of the scene.</param>
    public void Read(IReadOnlyList<JsonElement> nodes, Func<int, BlockReference?> referenceOf, Func<int, int?> parentOf)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(referenceOf);
        ArgumentNullException.ThrowIfNull(parentOf);
        // The part a node is, by its path from the block of a node above it, or from the model for none: the references
        // of the nodes down to it; null for a node not under that one, or not read as a reference.
        IReadOnlyList<Entity>? PartOf(int node, int? holder, Block block)
        {
            var path = new List<Entity>();
            int? current = node;
            for (int steps = 0; current is { } at && current != holder && steps < nodes.Count; steps++)
            {
                if (at < 0 || at >= nodes.Count || referenceOf(at) is not { } reference)
                {
                    return null;
                }
                path.Insert(0, reference);
                current = parentOf(at);
            }
            return current == holder && path.Count > 0 && block.Entities.Contains(path[0]) ? path : null;
        }
        for (int index = 0; index < nodes.Count; index++)
        {
            if (!nodes[index].TryGetProperty("extras", out JsonElement extras) || extras.ValueKind != JsonValueKind.Object ||
                !extras.TryGetProperty("variantSets", out JsonElement sets) || referenceOf(index) is not { } reference)
            {
                continue;
            }
            if (reference.Block.VariantSets.Count == 0)
            {
                int holder = index;
                reference.Block.VariantSets = SetsOf(sets, reference.Block, node => PartOf(node, holder, reference.Block));
            }
            if (extras.TryGetProperty("variants", out JsonElement chosen) && chosen.ValueKind == JsonValueKind.Object)
            {
                reference.Variants = chosen.EnumerateObject().Where(pair => pair.Value.ValueKind == JsonValueKind.String)
                    .ToDictionary(pair => pair.Name, pair => pair.Value.GetString()!);
            }
        }
        if (Scene() is { } scene && scene.TryGetProperty("extras", out JsonElement sceneExtras) &&
            sceneExtras.ValueKind == JsonValueKind.Object && sceneExtras.TryGetProperty("variantSets", out JsonElement rootSets))
        {
            _document.Root.VariantSets = SetsOf(rootSets, _document.Root, node => PartOf(node, null, _document.Root));
        }
        else if (!IsOurs() && OfOtherPrograms() is { } set)
        {
            _document.Root.VariantSets = [set];
        }
    }

    private JsonElement? Scene() =>
        _root.TryGetProperty("scenes", out JsonElement scenes) && scenes.ValueKind == JsonValueKind.Array &&
        scenes.GetArrayLength() > 0 ? scenes[_root.TryGetProperty("scene", out JsonElement s) && s.TryGetInt32(out int i) &&
            i >= 0 && i < scenes.GetArrayLength() ? i : 0] : null;

    private bool IsOurs() => _root.TryGetProperty("asset", out JsonElement asset) &&
        asset.TryGetProperty("generator", out JsonElement generator) && generator.ValueKind == JsonValueKind.String &&
        generator.GetString() == Generator;

    // The sets of variants of a block, the parts the options hide given by their nodes.
    private List<VariantSet> SetsOf(JsonElement sets, Block block, Func<int, IReadOnlyList<Entity>?> partOf) =>
    [
        .. Items(sets).Where(set => Text(set, "name") is not null).Select(set => new VariantSet(Text(set, "name")!,
        [
            .. Items(set.TryGetProperty("options", out JsonElement options) ? options : default)
                .Where(option => Text(option, "name") is not null)
                .Select(option => new VariantOption(Text(option, "name")!, Replacements(option, block))
                {
                    Hidden = [.. Items(option.TryGetProperty("hidden", out JsonElement hidden) ? hidden : default)
                        .Select(Index).OfType<int>().Select(partOf).OfType<IReadOnlyList<Entity>>()],
                }),
        ])),
    ];

    // The materials an option replaces: each material of the file, as the materials of the block like it.
    private Dictionary<Material, Material> Replacements(JsonElement option, Block block)
    {
        HashSet<Material> used = [.. UsedBy(block)];
        var replacements = new Dictionary<Material, Material>();
        foreach (JsonElement pair in Items(option.TryGetProperty("materials", out JsonElement materials) ? materials : default))
        {
            if (pair.ValueKind == JsonValueKind.Array && pair.GetArrayLength() == 2 &&
                Index(pair[0]) is int from && Index(pair[1]) is int to &&
                MaterialAt(to) is { } replacement)
            {
                List<Material> like = Like(from);
                foreach (Material replaced in like.Where(used.Contains).DefaultIfEmpty(MaterialAt(from)).OfType<Material>())
                {
                    replacements[replaced] = replacement;
                }
            }
        }
        return replacements;
    }

    // The variants of KHR_materials_variants as one set, each an option after one that shows the materials as they are.
    private VariantSet? OfOtherPrograms()
    {
        if (!_root.TryGetProperty("extensions", out JsonElement extensions) ||
            !extensions.TryGetProperty("KHR_materials_variants", out JsonElement khr) ||
            !khr.TryGetProperty("variants", out JsonElement variants))
        {
            return null;
        }
        string[] names = [.. Items(variants).Select((variant, i) => Text(variant, "name") ?? $"Variant {i + 1}")];
        if (names.Length == 0)
        {
            return null;
        }
        var replacements = names.Select(_ => new Dictionary<Material, Material>()).ToArray();
        foreach (JsonElement mesh in Items(_root.TryGetProperty("meshes", out JsonElement meshes) ? meshes : default))
        {
            foreach (JsonElement primitive in Items(mesh.TryGetProperty("primitives", out JsonElement p) ? p : default))
            {
                if (!primitive.TryGetProperty("material", out JsonElement m) || Index(m) is not int index ||
                    MaterialAt(index) is null ||
                    !primitive.TryGetProperty("extensions", out JsonElement own) ||
                    !own.TryGetProperty("KHR_materials_variants", out JsonElement mapped) ||
                    !mapped.TryGetProperty("mappings", out JsonElement mappings))
                {
                    continue;
                }
                foreach (JsonElement mapping in Items(mappings))
                {
                    if (!mapping.TryGetProperty("material", out JsonElement to) || Index(to) is not int shown ||
                        MaterialAt(shown) is not { } replacement ||
                        !mapping.TryGetProperty("variants", out JsonElement of))
                    {
                        continue;
                    }
                    foreach (int variant in Items(of).Select(Index).OfType<int>().Where(v => v >= 0 && v < names.Length))
                    {
                        foreach (Material material in Like(index))
                        {
                            replacements[variant][material] = replacement;
                        }
                    }
                }
            }
        }
        // Each name once: the options of a set are chosen by name.
        var options = new List<VariantOption> { VariantOption.AsItIs("As it is") };
        for (int i = 0; i < names.Length; i++)
        {
            string name = names[i];
            for (int n = 2; options.Any(option => option.Name == name); n++)
            {
                name = $"{names[i]} {n}";
            }
            options.Add(new VariantOption(name, replacements[i]));
        }
        return new VariantSet("Variants", options);
    }

    // The material of the file at an index: one of the document like it, read with the meshes, or else one made from the
    // file. Null for an index the file does not have.
    private Material? MaterialAt(int index)
    {
        if (_materials.TryGetValue(index, out Material? known))
        {
            return known;
        }
        if (Entry(index) is not { } entry)
        {
            return null;
        }
        Material material = Like(index).FirstOrDefault() ?? Made(entry, Text(entry, "name") ?? $"Material {index + 1}");
        return _materials[index] = material;
    }

    private JsonElement? Entry(int index) =>
        _root.TryGetProperty("materials", out JsonElement materials) && materials.ValueKind == JsonValueKind.Array &&
        index >= 0 && index < materials.GetArrayLength() ? materials[index] : null;

    // The materials of the document like the material of the file at an index, as OpenCASCADE read it for the meshes:
    // of its name, its colour and the image of its texture. Files often give several materials the same name; those
    // that are alike in all of this look the same.
    private List<Material> Like(int index)
    {
        if (Entry(index) is not { } entry)
        {
            return [];
        }
        string? name = Text(entry, "name");
        float[] color = [1, 1, 1, 1];
        int? texture = null;
        if (entry.TryGetProperty("pbrMetallicRoughness", out JsonElement pbr) && pbr.ValueKind == JsonValueKind.Object)
        {
            if (pbr.TryGetProperty("baseColorFactor", out JsonElement factor) && factor.ValueKind == JsonValueKind.Array &&
                factor.GetArrayLength() == 4)
            {
                color = [.. factor.EnumerateArray().Select(value => (float)value.GetDouble())];
            }
            if (pbr.TryGetProperty("baseColorTexture", out JsonElement t) && t.TryGetProperty("index", out JsonElement i))
            {
                texture = Index(i);
            }
        }
        byte[]? image = texture is int textureIndex ? ImageOf(textureIndex) : null;
        return
        [
            .. _document.Materials.Where(material => (name is null || material.Name == name) &&
                Math.Abs(material.BaseColor.R - color[0]) < 1e-3 && Math.Abs(material.BaseColor.G - color[1]) < 1e-3 &&
                Math.Abs(material.BaseColor.B - color[2]) < 1e-3 && Math.Abs(material.BaseColor.A - color[3]) < 1e-3 &&
                (material.BaseColorTexture is null) == (texture is null) &&
                (image is null || material.BaseColorTexture is null ||
                    material.BaseColorTexture.Data.AsSpan().SequenceEqual(image))),
        ];
    }

    // The materials that the meshes and the faces of a block show, itself or through the blocks it places.
    private static IEnumerable<Material> UsedBy(Block block)
    {
        var seen = new HashSet<Block>();
        var pending = new Stack<Block>([block]);
        while (pending.TryPop(out Block? each))
        {
            if (!seen.Add(each))
            {
                continue;
            }
            foreach (Entity entity in each.Entities)
            {
                switch (entity)
                {
                    case BlockReference placed:
                        pending.Push(placed.Block);
                        break;
                    case MeshEntity { Material: { } material }:
                        yield return material;
                        break;
                    case BrepEntity shape:
                        foreach (Material material in shape.FaceMaterials.Values)
                        {
                            yield return material;
                        }
                        break;
                }
            }
        }
    }

    private Material Made(JsonElement entry, string name)
    {
        var material = new Material(name);
        if (entry.TryGetProperty("pbrMetallicRoughness", out JsonElement pbr) && pbr.ValueKind == JsonValueKind.Object)
        {
            if (pbr.TryGetProperty("baseColorFactor", out JsonElement color) && color.ValueKind == JsonValueKind.Array &&
                color.GetArrayLength() == 4)
            {
                material.BaseColor = new Color((float)color[0].GetDouble(), (float)color[1].GetDouble(),
                    (float)color[2].GetDouble(), (float)color[3].GetDouble());
            }
            material.Metallic = pbr.TryGetProperty("metallicFactor", out JsonElement metallic) ? (float)metallic.GetDouble() : 1f;
            material.Roughness = pbr.TryGetProperty("roughnessFactor", out JsonElement rough) ? (float)rough.GetDouble() : 1f;
            if (pbr.TryGetProperty("baseColorTexture", out JsonElement texture) &&
                texture.TryGetProperty("index", out JsonElement t) && Index(t) is int textureIndex)
            {
                material.BaseColorTexture = TextureAt(textureIndex);
            }
        }
        if (entry.TryGetProperty("extras", out JsonElement extras) && extras.ValueKind == JsonValueKind.Object &&
            extras.TryGetProperty("textureSize", out JsonElement size) && size.ValueKind == JsonValueKind.Number &&
            size.GetDouble() > 0)
        {
            material.TextureSize = (float)size.GetDouble();
        }
        _document.Materials.Add(material);
        return material;
    }

    // The image of a texture of the file, as the document has it already, or else added to it; null for one that is not
    // in the binary chunk.
    private Texture? TextureAt(int index)
    {
        if (ImageOf(index) is not { } data || ImageEntry(index) is not ({ } image, int imageIndex))
        {
            return null;
        }
        if (_document.Textures.FirstOrDefault(texture => texture.Data.AsSpan().SequenceEqual(data)) is { } same)
        {
            return same;
        }
        var made = new Texture(Text(image, "name") ?? $"Texture {imageIndex + 1}", Text(image, "mimeType") ?? "image/png",
            data);
        _document.Textures.Add(made);
        return made;
    }

    // The image of a texture, WebP ones too, with its index.
    private (JsonElement Image, int Index)? ImageEntry(int texture)
    {
        if (!_root.TryGetProperty("textures", out JsonElement textures) || textures.ValueKind != JsonValueKind.Array ||
            texture < 0 || texture >= textures.GetArrayLength() ||
            !_root.TryGetProperty("images", out JsonElement images) || images.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        JsonElement entry = textures[texture];
        int? source = entry.TryGetProperty("source", out JsonElement s) ? Index(s)
            : entry.TryGetProperty("extensions", out JsonElement extensions) &&
              extensions.TryGetProperty("EXT_texture_webp", out JsonElement webp) &&
              webp.TryGetProperty("source", out JsonElement w) ? Index(w) : null;
        return source is int index && index < images.GetArrayLength() ? (images[index], index) : null;
    }

    // The bytes of the image of a texture of the file, from the binary chunk; null for one that is not there.
    private byte[]? ImageOf(int texture)
    {
        if (_binary is null || ImageEntry(texture) is not ({ } image, _) ||
            !image.TryGetProperty("bufferView", out JsonElement view) || Index(view) is not int viewIndex ||
            !_root.TryGetProperty("bufferViews", out JsonElement views) || viewIndex >= views.GetArrayLength())
        {
            return null;
        }
        JsonElement bufferView = views[viewIndex];
        int offset = bufferView.TryGetProperty("byteOffset", out JsonElement o) && o.TryGetInt32(out int start) ? start : 0;
        return bufferView.TryGetProperty("byteLength", out JsonElement l) && l.TryGetInt32(out int length) &&
            offset >= 0 && length > 0 && offset + length <= _binary.Length
            ? _binary.AsSpan(offset, length).ToArray()
            : null;
    }

    private static IEnumerable<JsonElement> Items(JsonElement array) =>
        array.ValueKind == JsonValueKind.Array ? array.EnumerateArray() : Enumerable.Empty<JsonElement>();

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Index(JsonElement element) =>
        element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out double value) && value >= 0 &&
        value == Math.Floor(value) && value <= int.MaxValue ? (int)value : null;
}
