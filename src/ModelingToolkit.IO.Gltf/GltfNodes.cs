using ModelingToolkit.Core.Model;

namespace ModelingToolkit.IO.Gltf;

/// <summary>
/// The entities of a document read from the nodes of a glTF file: by the tag each node had in the copy read by the
/// geometry kernel, or else, when the file could not be tagged, by the names of the nodes, which tells apart only the
/// nodes of names of their own.
/// </summary>
internal sealed class GltfNodes
{
    private readonly GltfFile _file;
    private readonly Document _document;
    private readonly Dictionary<int, Entity> _tagged;
    private readonly Dictionary<int, BlockReference?> _byName = [];

    public GltfNodes(GltfFile file, GltfScene scene)
    {
        _file = file;
        _document = scene.Document;
        _tagged = new Dictionary<int, Entity>(scene.Nodes);
    }

    /// <summary>Whether the nodes are known by their tags, rather than by their names.</summary>
    public bool AreTagged => _tagged.Count > 0;

    /// <summary>The entity read from a node, a reference or a mesh; null for none, or one that cannot be told apart.</summary>
    public Entity? EntityOf(int node)
    {
        if (AreTagged)
        {
            return _tagged.GetValueOrDefault(node) is { Owner: not null } entity ? entity : null;
        }
        if (GltfFile.NameOf(_file.Nodes[node]) is not { } name)
        {
            return null;
        }
        return AllEntities().Where(entity => entity.Name == name).ToList() is [Entity only] ? only : null;
    }

    /// <summary>The reference read from a node; null for none, or one that cannot be told apart.</summary>
    public BlockReference? ReferenceOf(int node) =>
        AreTagged ? EntityOf(node) as BlockReference : ReferenceByName(node);

    /// <summary>Puts an entity in the place of another one read from a node, as when the reading replaces it.</summary>
    public void Replace(Entity old, Entity made)
    {
        foreach (int node in _tagged.Where(pair => ReferenceEquals(pair.Value, old)).Select(pair => pair.Key).ToList())
        {
            _tagged[node] = made;
        }
    }

    private IEnumerable<Entity> AllEntities() => _document.Blocks.Prepend(_document.Root).SelectMany(block => block.Entities);

    // Down the nodes above it, each the one of its name among the references of the block of the one above, in the
    // order of the nodes of that name, when there are as many of each; else the one reference of that name in the model.
    private BlockReference? ReferenceByName(int node)
    {
        if (_byName.TryGetValue(node, out BlockReference? known))
        {
            return known;
        }
        _byName[node] = null; // against a cycle of nodes
        BlockReference? reference = null;
        if (GltfFile.NameOf(_file.Nodes[node]) is { } name)
        {
            Block? block = _file.Parents.TryGetValue(node, out int parent) ? ReferenceByName(parent)?.Block : _document.Root;
            if (block is not null)
            {
                BlockReference[] same = [.. block.Entities.OfType<BlockReference>()
                    .Where(candidate => (candidate.Name ?? candidate.Block.Name) == name)];
                int[] siblings = _file.Parents.TryGetValue(node, out int above)
                    ? [.. _file.ChildrenOf(above).Where(child => GltfFile.NameOf(_file.Nodes[child]) == name)]
                    : [.. Enumerable.Range(0, _file.Nodes.Count)
                        .Where(index => !_file.Parents.ContainsKey(index) && GltfFile.NameOf(_file.Nodes[index]) == name)];
                if (same.Length == siblings.Length && Array.IndexOf(siblings, node) is >= 0 and int k)
                {
                    reference = same[k];
                }
            }
            if (reference is null &&
                AllEntities().OfType<BlockReference>().Where(candidate => candidate.Name == name).ToList() is [BlockReference only])
            {
                reference = only;
            }
        }
        return _byName[node] = reference;
    }
}
