using ModelingToolkit.Core.Model;
using ModelingToolkit.IO.Gltf;
using ModelingToolkit.Kernel.Occt.Interop;

namespace ModelingToolkit.Kernel.Occt.IO;

/// <summary>
/// Reads the scene of a glTF file with the reader of OpenCASCADE, through the bridge, which builds blocks from the shapes
/// of the reader rather than from an XDE document (ADR 0010); the meshes compressed by Draco and the textures in WebP too.
/// </summary>
public sealed class OcctGltfSceneReader : IGltfSceneReader
{
    public unsafe GltfScene Read(string path, ICollection<string> warnings, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(warnings);
        SceneHandle scene;
        using (var bridge = new ProgressBridge(progress, cancellationToken))
        {
            NativeProgress native = bridge.Native;
            NativeStatus status = NativeMethods.SceneReadGltf(path, bridge.IsUsed ? &native : null, out scene);
            if (status == NativeStatus.KernelError)
            {
                throw new InvalidDataException(NativeMethods.LastErrorMessage());
            }
            bridge.ThrowIfFailed(status);
        }

        using (scene)
        {
            var converter = new SceneConverter(scene);
            Document document = converter.Convert();
            foreach (string warning in converter.Warnings.Select(WithoutFilePrefix).Distinct())
            {
                warnings.Add(warning);
            }
            return new GltfScene(document, converter.Nodes);
        }
    }

    // OpenCASCADE starts each problem of the file with "File '<path>' defines invalid glTF!" on a line of its own.
    private static string WithoutFilePrefix(string warning)
    {
        const string marker = " defines invalid glTF!\n";
        int index = warning.IndexOf(marker, StringComparison.Ordinal);
        return warning.StartsWith("File '", StringComparison.Ordinal) && index >= 0
            ? warning[(index + marker.Length)..]
            : warning;
    }
}
