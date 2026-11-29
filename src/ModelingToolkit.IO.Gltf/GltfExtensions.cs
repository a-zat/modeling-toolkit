using System.Text.Json;

namespace ModelingToolkit.IO.Gltf;

/// <summary>
/// Checks the glTF extensions a file lists against those the reader of OpenCASCADE supports, which skips what it cannot
/// read instead of refusing the file.
/// </summary>
internal static class GltfExtensions
{
    // The extensions RWGltf_GltfJsonParser reads. Draco and WebP need OpenCASCADE as built by native/ports/opencascade.
    private static readonly HashSet<string> Supported =
        ["EXT_texture_webp", "KHR_binary_glTF", "KHR_draco_mesh_compression", "KHR_materials_common",
         "KHR_materials_variants"]; // the last one read by GltfVariants

    /// <summary>
    /// Refuses the file when it requires an extension that is not supported, unless the extension only affects
    /// textures or materials: then, as for the unsupported extensions it only uses, a warning is added.
    /// </summary>
    /// <exception cref="InvalidDataException">The file requires extensions that would leave out geometry.</exception>
    public static void Check(GltfFile file, ICollection<string> warnings)
    {
        string[] required = Names(file.Root, "extensionsRequired");
        string[] used = Names(file.Root, "extensionsUsed");
        string path = file.Path;

        string[] missing = [.. required.Where(name => !Supported.Contains(name) && !AffectsLookOnly(name)).Order()];
        if (missing.Length > 0)
        {
            throw new InvalidDataException(
                $"File '{path}' requires glTF extensions that are not supported: {string.Join(", ", missing)}.");
        }

        foreach (string name in required.Union(used).Where(name => !Supported.Contains(name)).Order())
        {
            warnings.Add(required.Contains(name)
                ? $"Unsupported glTF extension {name}: the textures or materials that need it are left out."
                : $"Unsupported glTF extension {name}: it is ignored.");
        }
    }

    private static bool AffectsLookOnly(string name) =>
        name.StartsWith("KHR_materials_", StringComparison.Ordinal)
        || name.StartsWith("KHR_texture_", StringComparison.Ordinal)
        || name.StartsWith("EXT_texture_", StringComparison.Ordinal);

    private static string[] Names(JsonElement root, string property) =>
        root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty(property, out JsonElement names)
        && names.ValueKind == JsonValueKind.Array
            ? [.. names.EnumerateArray()
                .Where(name => name.ValueKind == JsonValueKind.String)
                .Select(name => name.GetString()!)]
            : [];
}
