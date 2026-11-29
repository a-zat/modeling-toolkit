using System.Buffers.Binary;
using System.Text.Json;

namespace ModelingToolkit.IO.Gltf;

/// <summary>
/// A glTF file read once: its JSON, parsed, and the binary chunk of a .glb file, with the structure of its nodes, for
/// all that is read from it besides the geometry.
/// </summary>
internal sealed class GltfFile : IDisposable
{
    private const uint GlbMagic = 0x46546C67;
    private const uint JsonChunk = 0x4E4F534A;
    private const uint BinaryChunk = 0x004E4942;

    private readonly JsonDocument _document;

    private GltfFile(string path, byte[] json, byte[]? binary, bool isBinary)
    {
        Path = path;
        Folder = System.IO.Path.GetDirectoryName(path) ?? ".";
        Json = json;
        Binary = binary;
        IsBinary = isBinary;
        _document = JsonDocument.Parse(json);
        Nodes = Root.ValueKind == JsonValueKind.Object && Root.TryGetProperty("nodes", out JsonElement nodes) &&
            nodes.ValueKind == JsonValueKind.Array ? [.. nodes.EnumerateArray()] : [];
        for (int index = 0; index < Nodes.Count; index++)
        {
            foreach (int child in ChildrenOf(index))
            {
                Parents[child] = index;
            }
        }
    }

    /// <exception cref="InvalidDataException">The file is not glTF, or its JSON is not valid.</exception>
    public static GltfFile Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length < 12 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != GlbMagic)
        {
            return Parsed(path, bytes, null, isBinary: false);
        }

        byte[]? json = null, binary = null;
        int offset = 12;
        while (offset + 8 <= bytes.Length)
        {
            int length = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset)));
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4));
            if (length > bytes.Length - offset - 8)
            {
                throw new InvalidDataException("A chunk of the binary glTF file is truncated.");
            }
            byte[] data = bytes.AsSpan(offset + 8, length).ToArray();
            if (type == JsonChunk && json is null)
            {
                json = data;
            }
            else if (type == BinaryChunk && binary is null)
            {
                binary = data;
            }
            offset += 8 + length;
        }
        return Parsed(path, json ?? throw new InvalidDataException("The binary glTF file has no JSON."), binary, isBinary: true);
    }

    private static GltfFile Parsed(string path, byte[] json, byte[]? binary, bool isBinary)
    {
        try
        {
            return new GltfFile(path, json, binary, isBinary);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"The JSON of the glTF file is not valid: {exception.Message}", exception);
        }
    }

    public string Path { get; }

    /// <summary>The folder of the file, where the files it refers to are.</summary>
    public string Folder { get; }

    public byte[] Json { get; }

    /// <summary>The binary chunk of a .glb file; null for none.</summary>
    public byte[]? Binary { get; }

    /// <summary>Whether the file is a .glb file, its JSON and its binary data in chunks of one file.</summary>
    public bool IsBinary { get; }

    public JsonElement Root => _document.RootElement;

    /// <summary>The nodes, by their index.</summary>
    public IReadOnlyList<JsonElement> Nodes { get; }

    /// <summary>The node above each node that has one, by their indices.</summary>
    public Dictionary<int, int> Parents { get; } = [];

    /// <summary>The children of a node, by their indices.</summary>
    public IEnumerable<int> ChildrenOf(int node) =>
        Nodes[node].ValueKind == JsonValueKind.Object && Nodes[node].TryGetProperty("children", out JsonElement children) &&
        children.ValueKind == JsonValueKind.Array
            ? children.EnumerateArray().Where(child => child.TryGetInt32(out int index) && index >= 0 && index < Nodes.Count)
                .Select(child => child.GetInt32())
            : [];

    /// <summary>The items of an array property of an element; none when it has none.</summary>
    public static IEnumerable<JsonElement> Items(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out JsonElement array) &&
        array.ValueKind == JsonValueKind.Array ? array.EnumerateArray() : [];

    /// <summary>A value of the extras of an element; null for none.</summary>
    public static JsonElement? Extra(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty("extras", out JsonElement extras) &&
        extras.ValueKind == JsonValueKind.Object && extras.TryGetProperty(name, out JsonElement value) ? value : null;

    /// <summary>The name of an element; null for none.</summary>
    public static string? NameOf(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty("name", out JsonElement name) &&
        name.ValueKind == JsonValueKind.String ? name.GetString() : null;

    public void Dispose() => _document.Dispose();
}
