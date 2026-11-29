using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModelingToolkit.IO.Gltf;

/// <summary>
/// The copy of a glTF file that the geometry kernel reads in its place: each node tagged with its index in its extras
/// (<c>mtkNode</c>), which the kernel gives back with what it reads from the node, so that the nodes are told apart
/// whatever their names; and the scales of 0, which OpenCASCADE refuses, raised to one too small to be seen. Files hide
/// parts so at rest, to grow them by an animation, such as the leaves of a table that extends: relative to the scale at
/// rest, the animation grows them all the same.
/// </summary>
internal static class GltfPreparation
{
    /// <summary>The name of the tag of a node in its extras.</summary>
    public const string NodeTag = "mtkNode";

    public const double MinimumScale = 1e-6;

    private const uint GlbMagic = 0x46546C67;
    private const uint JsonChunk = 0x4E4F534A;
    private const uint BinaryChunk = 0x004E4942;

    public static double AtLeastMinimum(double scale) =>
        Math.Abs(scale) >= MinimumScale ? scale : scale < 0 ? -MinimumScale : MinimumScale;

    /// <summary>
    /// Writes the copy, to read in place of the file and delete after: that of a .glb file in the temporary folder, that
    /// of a .gltf file in its folder, for the files it refers to. Null when the copy cannot be written there: the file
    /// is then read as it is.
    /// </summary>
    public static string? WriteCopy(GltfFile file)
    {
        try
        {
            if (JsonNode.Parse(file.Json) is not JsonObject root || root["nodes"] is not JsonArray nodes)
            {
                return null;
            }
            for (int index = 0; index < nodes.Count; index++)
            {
                if (nodes[index] is not JsonObject node)
                {
                    continue;
                }
                if (node["extras"] is null)
                {
                    node["extras"] = new JsonObject();
                }
                if (node["extras"] is JsonObject extras)
                {
                    extras[NodeTag] = index;
                }
                if (node["scale"] is JsonArray scale)
                {
                    Raise(scale);
                }
            }
            byte[] json = Encoding.UTF8.GetBytes(root.ToJsonString());
            string copy = file.IsBinary
                ? Path.Combine(Path.GetTempPath(), $"mtk-{Guid.NewGuid():N}.glb")
                : Path.Combine(file.Folder, $".mtk-{Guid.NewGuid():N}.gltf");
            File.WriteAllBytes(copy, file.IsBinary ? Glb(json, file.Binary) : json);
            return copy;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException
                                              or InvalidOperationException)
        {
            return null;
        }
    }

    private static void Raise(JsonArray scale)
    {
        for (int i = 0; i < scale.Count; i++)
        {
            if (scale[i] is JsonValue value && value.TryGetValue(out double s) && AtLeastMinimum(s) != s)
            {
                scale[i] = AtLeastMinimum(s);
            }
        }
    }

    // A .glb file of a JSON chunk, padded with spaces to 4 bytes, and a binary chunk, padded with zeros.
    private static byte[] Glb(byte[] json, byte[]? binary)
    {
        int jsonLength = (json.Length + 3) & ~3;
        int binaryLength = binary is null ? 0 : (binary.Length + 3) & ~3;
        int total = 12 + 8 + jsonLength + (binary is null ? 0 : 8 + binaryLength);
        byte[] bytes = new byte[total];
        Span<byte> span = bytes;
        BinaryPrimitives.WriteUInt32LittleEndian(span, GlbMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)total);
        BinaryPrimitives.WriteUInt32LittleEndian(span[12..], (uint)jsonLength);
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], JsonChunk);
        json.CopyTo(span[20..]);
        span.Slice(20 + json.Length, jsonLength - json.Length).Fill((byte)' ');
        if (binary is not null)
        {
            int at = 20 + jsonLength;
            BinaryPrimitives.WriteUInt32LittleEndian(span[at..], (uint)binaryLength);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(at + 4)..], BinaryChunk);
            binary.CopyTo(span[(at + 8)..]);
        }
        return bytes;
    }
}
