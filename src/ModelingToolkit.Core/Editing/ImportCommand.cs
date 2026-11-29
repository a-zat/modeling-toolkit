using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Editing;

/// <summary>
/// Brings a model read from a file into a document: its top-level entities become a block named after it, placed by a
/// reference at the origin of a block of the document, with the blocks, materials, textures, animations, layers and
/// attachments they use. Undoing takes them all away again.
/// </summary>
/// <remarks>
/// A layer of the model read takes the place of the layer of the document that has its name, if any, so that what is on
/// "Walls" in both is on one layer; the others are added to the document.
/// </remarks>
public sealed class ImportCommand : IEditCommand
{
    private readonly Document _document;
    private readonly Block _into;
    private readonly List<Block> _blocks;
    private readonly List<Material> _materials;
    private readonly List<Texture> _textures;
    private readonly List<Animation> _animations;
    private readonly List<Layer> _layers;
    private readonly List<Attachment> _attachments;

    /// <param name="imported">The model read, which the command takes apart: it must not be used afterwards.</param>
    /// <param name="name">The name of the block, such as the name of the file.</param>
    /// <exception cref="ArgumentException">
    /// The model read has nothing, or <paramref name="into"/> is not a block of the document.
    /// </exception>
    public ImportCommand(Document document, Block into, Document imported, string name)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(into);
        ArgumentNullException.ThrowIfNull(imported);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!ReferenceEquals(into.Document, document))
        {
            throw new ArgumentException("The block to import into must be one of the document.", nameof(into));
        }
        if (imported.Root.Entities.Count == 0)
        {
            throw new ArgumentException("The model has nothing to import.", nameof(imported));
        }

        _document = document;
        _into = into;

        // The attachments and the layers leave the model read before its entities, which they refer to.
        _attachments = [.. imported.Attachments];
        foreach (Attachment attachment in _attachments)
        {
            imported.Detach(attachment);
        }
        Dictionary<Layer, Layer> layers = new(ReferenceEqualityComparer.Instance);
        _layers = [];
        foreach (Layer layer in imported.Layers.ToArray())
        {
            imported.RemoveLayer(layer);
            if (document.Layers.FirstOrDefault(known => known.Name == layer.Name) is { } same)
            {
                layers[layer] = same;
            }
            else
            {
                _layers.Add(layer);
            }
        }

        // The entities and blocks leave the model read, which no longer owns them.
        // The variants of the model read are those of its block.
        var block = new Block(name) { VariantSets = imported.Root.VariantSets };
        while (imported.Root.Entities.Count > 0)
        {
            Entity entity = imported.Root.Entities[0];
            imported.Root.Entities.RemoveAt(0);
            block.Entities.Add(entity);
        }
        _blocks = [.. imported.Blocks];
        while (imported.Blocks.Count > 0)
        {
            imported.Blocks.RemoveAt(imported.Blocks.Count - 1);
        }
        _blocks.Add(block);
        // Each block takes a name that no other in the document has, as one made there would, the model first.
        var taken = new HashSet<string>();
        foreach (Block each in _blocks.Prepend(block).Distinct())
        {
            each.Name = document.Blocks.UniqueName(each.Name, taken);
            taken.Add(each.Name);
            foreach (Entity entity in each.Entities)
            {
                if (entity.Layer is { } layer && layers.TryGetValue(layer, out Layer? same))
                {
                    entity.Layer = same;
                }
            }
        }
        _materials = [.. imported.Materials.Where(material => !document.Materials.Contains(material))];
        _textures = [.. imported.Textures.Where(texture => !document.Textures.Contains(texture))];
        _animations = [.. imported.Animations];
        Reference = new BlockReference(block, Transform.Identity);
    }

    public string Name => "Import";

    /// <summary>The reference that places the model imported.</summary>
    public BlockReference Reference { get; }

    public void Apply()
    {
        _document.Textures.AddRange(_textures);
        _document.Materials.AddRange(_materials);
        foreach (Layer layer in _layers)
        {
            _document.AddLayer(layer);
        }
        _document.Blocks.AddRange(_blocks);
        _document.Animations.AddRange(_animations);
        _into.Entities.Add(Reference);
        foreach (Attachment attachment in _attachments)
        {
            _document.Attach(attachment);
        }
    }

    public void Revert()
    {
        foreach (Attachment attachment in _attachments)
        {
            _document.Detach(attachment);
        }
        _into.Entities.Remove(Reference);
        foreach (Animation animation in _animations)
        {
            _document.Animations.Remove(animation);
        }
        foreach (Block block in _blocks)
        {
            _document.Blocks.Remove(block);
        }
        foreach (Layer layer in _layers)
        {
            _document.RemoveLayer(layer);
        }
        foreach (Material material in _materials)
        {
            _document.Materials.Remove(material);
        }
        foreach (Texture texture in _textures)
        {
            _document.Textures.Remove(texture);
        }
    }
}
