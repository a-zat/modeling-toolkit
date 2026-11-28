using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;

namespace ModelingToolkit.Kernel.Occt.Tests;

/// <summary>Changes the JSON of a binary glTF file in place, as another program could have written it.</summary>
internal static class GltfFiles
{
    public static void EditJson(string path, Action<JsonObject> edit)
    {
        byte[] bytes = File.ReadAllBytes(path);
        int jsonLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12));
        JsonObject json = JsonNode.Parse(bytes.AsSpan(20, jsonLength))!.AsObject();
        byte[] rest = bytes[(20 + jsonLength)..]; // the binary chunk, header included

        edit(json);

        byte[] text = Encoding.UTF8.GetBytes(json.ToJsonString());
        int padded = (text.Length + 3) / 4 * 4;
        var output = new byte[12 + 8 + padded + rest.Length];
        bytes.AsSpan(0, 8).CopyTo(output); // magic and version
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8), (uint)output.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(12), (uint)padded);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(16), 0x4E4F534A); // JSON
        text.CopyTo(output, 20);
        output.AsSpan(20 + text.Length, padded - text.Length).Fill((byte)' ');
        rest.CopyTo(output, 20 + padded);
        File.WriteAllBytes(path, output);
    }
}
