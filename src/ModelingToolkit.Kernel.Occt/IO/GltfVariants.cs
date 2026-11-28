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
    public void Read(IReadOnlyList<JsonElement> nodes, Func<int, BlockReference?> referenceOf)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(referenceOf);
        for (int index = 0; index < nodes.Count; index++)
        {
            if (!nodes[index].TryGetProperty("extras", out JsonElement extras) || extras.ValueKind != JsonValueKind.Object ||
                !extras.TryGetProperty("variantSets", out JsonElement sets) || referenceOf(index) is not { } reference)
            {
                continue;
            }
            if (reference.Block.VariantSets.Count == 0)
            {
                reference.Block.VariantSets = SetsOf(sets);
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
            _document.Root.VariantSets = SetsOf(rootSets);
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

    private List<VariantSet> SetsOf(JsonElement sets) =>
    [
        .. Items(sets).Where(set => Text(set, "name") is not null).Select(set => new VariantSet(Text(set, "name")!,
        [
            .. Items(set.TryGetProperty("options", out JsonElement options) ? options : default)
                .Where(option => Text(option, "name") is not null)
                .Select(option => new VariantOption(Text(option, "name")!, Replacements(option))),
        ])),
    ];

    private Dictionary<Material, Material> Replacements(JsonElement option)
    {
        var replacements = new Dictionary<Material, Material>();
        foreach (JsonElement pair in Items(option.TryGetProperty("materials", out JsonElement materials) ? materials : default))
        {
            if (pair.ValueKind == JsonValueKind.Array && pair.GetArrayLength() == 2 &&
                Index(pair[0]) is int from && Index(pair[1]) is int to &&
                MaterialAt(from) is { } replaced && MaterialAt(to) is { } replacement)
            {
                replacements[replaced] = replacement;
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
                    MaterialAt(index) is not { } material ||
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
                        replacements[variant][material] = replacement;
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

    // The material of the file at an index: the one of the document of its name, read with the meshes, or else one made
    // from the file. Null for an index the file does not have.
    private Material? MaterialAt(int index)
    {
        if (_materials.TryGetValue(index, out Material? known))
        {
            return known;
        }
        if (!_root.TryGetProperty("materials", out JsonElement materials) || materials.ValueKind != JsonValueKind.Array ||
            index < 0 || index >= materials.GetArrayLength())
        {
            return null;
        }
        JsonElement entry = materials[index];
        string name = Text(entry, "name") ?? $"Material {index + 1}";
        Material material = _document.Materials.FirstOrDefault(each => each.Name == name) ?? Made(entry, name);
        return _materials[index] = material;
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
        if (!_root.TryGetProperty("textures", out JsonElement textures) || index < 0 ||
            index >= textures.GetArrayLength() ||
            !textures[index].TryGetProperty("source", out JsonElement source) || Index(source) is not int imageIndex ||
            !_root.TryGetProperty("images", out JsonElement images) || imageIndex < 0 ||
            imageIndex >= images.GetArrayLength())
        {
            return null;
        }
        JsonElement image = images[imageIndex];
        if (_binary is null || !image.TryGetProperty("bufferView", out JsonElement view) || Index(view) is not int viewIndex ||
            !_root.TryGetProperty("bufferViews", out JsonElement views) || viewIndex < 0 ||
            viewIndex >= views.GetArrayLength())
        {
            return null;
        }
        JsonElement bufferView = views[viewIndex];
        int offset = bufferView.TryGetProperty("byteOffset", out JsonElement o) && o.TryGetInt32(out int start) ? start : 0;
        if (!bufferView.TryGetProperty("byteLength", out JsonElement l) || !l.TryGetInt32(out int length) ||
            offset < 0 || length <= 0 || offset + length > _binary.Length)
        {
            return null;
        }
        byte[] data = _binary.AsSpan(offset, length).ToArray();
        if (_document.Textures.FirstOrDefault(texture => texture.Data.AsSpan().SequenceEqual(data)) is { } same)
        {
            return same;
        }
        var made = new Texture(Text(image, "name") ?? $"Texture {imageIndex + 1}", Text(image, "mimeType") ?? "image/png",
            data);
        _document.Textures.Add(made);
        return made;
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
