using ModelingToolkit.Core.Model;

namespace ModelingToolkit.IO.Gltf;

/// <summary>
/// Reads the geometry of a glTF file: its scene as a document of blocks, meshes, materials and textures. The rest of what
/// the file holds, its animations, variants and extras, is read by <see cref="GltfReader"/> from the JSON.
/// </summary>
public interface IGltfSceneReader
{
    /// <param name="path">The file to read, whose nodes may be tagged with an integer <c>mtkNode</c> in their extras.</param>
    /// <param name="warnings">Receives a message for each part of the file that cannot be read and is left out.</param>
    /// <exception cref="InvalidDataException">The file is not valid, or needs what is not supported.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    GltfScene Read(string path, ICollection<string> warnings, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>The scene of a glTF file, and the entity read from each node tagged in the file, by its tag.</summary>
public sealed record GltfScene(Document Document, IReadOnlyDictionary<int, Entity> Nodes);
