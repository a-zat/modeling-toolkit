using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.IO;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.IO.Native;

/// <summary>Writes documents in the native format (<see cref="NativeFormat"/>).</summary>
public sealed class NativeDocumentWriter : IDocumentWriter
{
    public string FormatName => "Modeling Toolkit";

    public IReadOnlyList<string> Extensions { get; } = [NativeFormat.Extension];

    /// <exception cref="InvalidOperationException">
    /// An entity uses a block, a material or a texture that is not part of the document.
    /// </exception>
    public void Write(Document document, string path, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default) =>
        Write(document, path, [], progress, cancellationToken);

    /// <summary>As the other overload: the native format holds the whole document, so it gives no warnings.</summary>
    public void Write(Document document, string path, ICollection<string> warnings, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(warnings);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        if (!BitConverter.IsLittleEndian)
        {
            throw new PlatformNotSupportedException("The native format is written on little-endian platforms only.");
        }

        // Written next to the destination and moved at the end, so a failure never leaves a truncated file.
        string fullPath = Path.GetFullPath(path);
        string temporaryPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (FileStream stream = File.Create(temporaryPath))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                new ArchiveWriter(document, archive, progress, cancellationToken).Write();
            }
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        catch
        {
            // Best effort: when the folder does not exist, for example, deleting fails too, and must not hide why the
            // writing failed.
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
            throw;
        }
    }

    private sealed class ArchiveWriter(
        Document document, ZipArchive archive, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        // A step for each file of the archive but the manifest.
        private readonly Steps _steps = new(
            document.Textures.Count + new[] { document.Root }.Concat(document.Blocks)
                .Sum(block => block.Entities.Count(entity => entity is MeshEntity or BrepEntity)),
            progress, cancellationToken);

        private readonly Dictionary<Texture, int> _textures = IndexOf(document.Textures);
        private readonly Dictionary<Material, int> _materials = IndexOf(document.Materials);
        private readonly Dictionary<Block, int> _blocks = IndexOf(document.Blocks);
        private readonly Dictionary<Layer, int> _layers = IndexOf(document.Layers.ToList());
        private int _meshCount;
        private int _shapeCount;

        private static SiteEntry ToEntry(Site site) => new(
            site.Latitude, site.NorthAngle, site.TimeOfDay,
            site.Date?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), site.Cloudiness,
            [site.GroundColor.R, site.GroundColor.G, site.GroundColor.B]);

        public void Write()
        {
            var manifest = new Manifest(
                NativeFormat.FormatId,
                NativeFormat.Version,
                NativeFormat.Units,
                NativeFormat.UpAxis,
                document.Textures.Select(WriteTexture).ToList(),
                document.Materials.Select(ToEntry).ToList(),
                ToEntry(document.Root),
                document.Blocks.Select(ToEntry).ToList(),
                AnimationEntries(),
                AttachmentEntries(),
                document.Layers.Count == 0
                    ? null
                    : [.. document.Layers.Select(layer => new LayerEntry(layer.Name, layer.IsHidden ? true : null))],
                ToEntry(document.Site));

            using Stream stream = archive.CreateEntry(NativeFormat.ManifestEntry, CompressionLevel.Optimal).Open();
            JsonSerializer.Serialize(stream, manifest, ManifestContext.Default.Manifest);
        }

        // The channels of block references that are no longer in the document are left out, and so are the animations
        // left without any.
        private List<AnimationEntry>? AnimationEntries()
        {
            var entries = new List<AnimationEntry>();
            foreach (Animation animation in document.Animations)
            {
                var channels = new List<ChannelEntry>();
                foreach (AnimationChannel channel in animation.Channels)
                {
                    int? block;
                    if (channel.Target.Owner is not { } owner)
                    {
                        continue;
                    }
                    if (owner == document.Root)
                    {
                        block = null;
                    }
                    else if (_blocks.TryGetValue(owner, out int index))
                    {
                        block = index;
                    }
                    else
                    {
                        continue;
                    }
                    channels.Add(new ChannelEntry(
                        block,
                        owner.Entities.IndexOf(channel.Target),
                        JsonNamingPolicy.CamelCase.ConvertName(channel.Property.ToString()),
                        JsonNamingPolicy.CamelCase.ConvertName(channel.Interpolation.ToString()),
                        [.. channel.Times],
                        [.. channel.Values]));
                }
                if (channels.Count > 0)
                {
                    entries.Add(new AnimationEntry(animation.Name, channels));
                }
            }
            return entries.Count > 0 ? entries : null;
        }

        // The attachments of references that are no longer in the document are left out.
        private List<AttachmentEntry>? AttachmentEntries()
        {
            var entries = new List<AttachmentEntry>();
            foreach (Attachment attachment in document.Attachments.Where(attachment => attachment.IsActive))
            {
                Block owner = attachment.Follower.Owner!;
                int? block = owner == document.Root ? null : _blocks.TryGetValue(owner, out int index) ? index : -1;
                if (block == -1)
                {
                    continue;
                }
                entries.Add(new AttachmentEntry(
                    block,
                    owner.Entities.IndexOf(attachment.Follower),
                    [.. attachment.Chain.Select(reference => reference.Owner!.Entities.IndexOf(reference))],
                    attachment.Anchor.Owner!.Entities.IndexOf(attachment.Anchor),
                    Values(attachment.Offset)));
            }
            return entries.Count > 0 ? entries : null;
        }

        private static double[] Values(Transform t) =>
            [t.M00, t.M01, t.M02, t.M03, t.M10, t.M11, t.M12, t.M13, t.M20, t.M21, t.M22, t.M23];

        private TextureEntry WriteTexture(Texture texture, int index)
        {
            _steps.Next();
            string path = $"textures/{index}{ExtensionOf(texture.MediaType)}";
            // Images are already compressed: storing them as they are is faster and as small.
            using Stream stream = archive.CreateEntry(path, CompressionLevel.NoCompression).Open();
            stream.Write(texture.Data);
            return new TextureEntry(texture.Name, texture.MediaType, path);
        }

        private MaterialEntry ToEntry(Material material) => new(
            material.Name,
            [material.BaseColor.R, material.BaseColor.G, material.BaseColor.B, material.BaseColor.A],
            material.Metallic,
            material.Roughness,
            material.BaseColorTexture is null ? null : Find(_textures, material.BaseColorTexture, "texture"),
            material.BaseColorTexture is null ? null : material.TextureSize);

        private BlockEntry ToEntry(Block block) => new(block.Name, block.Entities.Select(ToEntry).ToList(),
            block.VariantSets.Count == 0 ? null :
            [
                .. block.VariantSets.Select(set => new VariantSetEntry(set.Name,
                [
                    .. set.Options.Select(option => new VariantOptionEntry(option.Name,
                    [
                        .. option.Materials.Select(pair =>
                            new[] { Find(_materials, pair.Key, "material"), Find(_materials, pair.Value, "material") }),
                    ], option.Hidden.Count == 0 ? null : [.. option.Hidden.Select(path => IndicesOf(block, path)).OfType<int[]>()])),
                ])),
            ]);

        // The path of a part from a block as indices, each among the entities of the block above; null for a part no
        // longer there.
        private static int[]? IndicesOf(Block block, IReadOnlyList<Entity> path)
        {
            var indices = new int[path.Count];
            Block? holder = block;
            for (int i = 0; i < path.Count; i++)
            {
                int index = holder?.Entities.IndexOf(path[i]) ?? -1;
                if (index < 0)
                {
                    return null;
                }
                indices[i] = index;
                holder = (path[i] as BlockReference)?.Block;
            }
            return indices;
        }

        private EntityEntry ToEntry(Entity entity) =>
            ToEntryOf(entity) with
            {
                Hidden = entity.IsHidden ? true : null,
                Layer = entity.Layer is { } layer ? Find(_layers, layer, "layer") : null,
            };

        private EntityEntry ToEntryOf(Entity entity)
        {
            return entity switch
            {
                MeshEntity mesh => WriteMesh(mesh, mesh.Material is null ? null : Find(_materials, mesh.Material, "material")),
                BrepEntity brep => WriteShape(brep),
                BlockReference reference => new BlockReferenceEntry(
                    reference.Name,
                    Find(_blocks, reference.Block, "block"),
                    [
                        reference.Transform.M00, reference.Transform.M01, reference.Transform.M02, reference.Transform.M03,
                        reference.Transform.M10, reference.Transform.M11, reference.Transform.M12, reference.Transform.M13,
                        reference.Transform.M20, reference.Transform.M21, reference.Transform.M22, reference.Transform.M23,
                    ])
                {
                    Variants = reference.Variants.Count == 0 ? null : new Dictionary<string, string>(reference.Variants),
                },
                GuideEntity guide => new GuideEntry(guide.Name, [guide.Point.X, guide.Point.Y, guide.Point.Z],
                    [guide.Direction.X, guide.Direction.Y, guide.Direction.Z]),
                AnchorEntity anchor => new AnchorEntry(anchor.Name, Values(anchor.Placement),
                    JsonNamingPolicy.CamelCase.ConvertName(anchor.Kind.ToString())),
                _ => throw new NotSupportedException($"Entities of type {entity.GetType().Name} cannot be written."),
            };
        }

        private MeshEntry WriteMesh(MeshEntity mesh, int? material)
        {
            _steps.Next();
            string path = $"meshes/{_meshCount++}.bin";
            using (Stream stream = archive.CreateEntry(path, CompressionLevel.Optimal).Open())
            {
                stream.Write(MemoryMarshal.AsBytes(mesh.Vertices.AsSpan()));
                stream.Write(MemoryMarshal.AsBytes(mesh.Triangles.AsSpan()));
                if (mesh.Normals is not null)
                {
                    stream.Write(MemoryMarshal.AsBytes(mesh.Normals.AsSpan()));
                }
                if (mesh.TextureCoordinates is not null)
                {
                    stream.Write(MemoryMarshal.AsBytes(mesh.TextureCoordinates.AsSpan()));
                }
            }
            return new MeshEntry(
                mesh.Name,
                material,
                path,
                mesh.Vertices.Length,
                mesh.Triangles.Length,
                mesh.Normals is not null,
                mesh.TextureCoordinates is not null);
        }

        private BrepEntry WriteShape(BrepEntity brep)
        {
            _steps.Next();
            string path = $"shapes/{_shapeCount++}.brep";
            using (Stream stream = archive.CreateEntry(path, CompressionLevel.Optimal).Open())
            {
                stream.Write(brep.Kernel.Serialize(brep.Shape));
            }
            List<FaceMaterialEntry>? faces = brep.FaceMaterials.Count == 0
                ? null
                : [.. brep.FaceMaterials.OrderBy(pair => pair.Key)
                    .Select(pair => new FaceMaterialEntry(pair.Key, Find(_materials, pair.Value, "material")))];
            return new BrepEntry(brep.Name, path, faces);
        }

        private static Dictionary<T, int> IndexOf<T>(IList<T> items)
            where T : class
        {
            var indices = new Dictionary<T, int>(ReferenceEqualityComparer.Instance);
            for (int index = 0; index < items.Count; index++)
            {
                indices.TryAdd(items[index], index);
            }
            return indices;
        }

        private static int Find<T>(Dictionary<T, int> indices, T item, string kind)
            where T : notnull =>
            indices.TryGetValue(item, out int index)
                ? index
                : throw new InvalidOperationException($"A {kind} used by the document is not in its list of {kind}s.");

        private static string ExtensionOf(string mediaType) => mediaType switch
        {
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            "image/webp" => ".webp",
            _ => ".bin",
        };
    }
}
