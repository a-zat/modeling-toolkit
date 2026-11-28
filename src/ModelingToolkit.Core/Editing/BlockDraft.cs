using ModelingToolkit.Core.Model;

namespace ModelingToolkit.Core.Editing;

/// <summary>
/// A copy of a block of a document, with the blocks it holds, to edit apart from the document until it is saved into
/// it: a document of its own, whose model is the copy, with its own undo, sharing the materials and textures of the
/// document. Saving changes the block and the blocks it holds in one step: the entities copied stay the same entities,
/// changed as their copies were, so that what refers to them, such as animations and attachments, still does; those the
/// copy added are added, those it took away are taken away. A draft can also be of a new block, which saving adds to
/// the document with a reference to it.
/// </summary>
public sealed class BlockDraft : IDisposable
{
    private readonly Dictionary<Block, Block> _originals = new(ReferenceEqualityComparer.Instance); // copy → original
    private readonly Dictionary<Entity, Entity> _entities = new(ReferenceEqualityComparer.Instance); // copy → original
    private readonly Dictionary<Layer, Layer> _layers = new(ReferenceEqualityComparer.Instance); // copy → original
    private readonly HashSet<Animation> _savedAnimations = new(ReferenceEqualityComparer.Instance); // of the copy
    // Of each block of the copy, its sets of variants and those of its original when they were last the same, the parts
    // they hide each being in the copy those of its own blocks.
    private readonly Dictionary<Block, (IReadOnlyList<VariantSet> Copy, IReadOnlyList<VariantSet> Original)> _syncedSets =
        new(ReferenceEqualityComparer.Instance);
    private readonly Block? _into; // of a new block: where saving places it

    /// <summary>A draft of a block of a document, which follows the changes of the document until disposed.</summary>
    /// <exception cref="ArgumentException">The block is not one of the blocks of the document, or is its model.</exception>
    public BlockDraft(Document document, Block block)
        : this(document, block, null, block?.Name ?? throw new ArgumentNullException(nameof(block)))
    {
        if (block.Document != document || ReferenceEquals(block, document.Root))
        {
            throw new ArgumentException("Only a block of the document, not its model, has a draft.", nameof(block));
        }
    }

    private BlockDraft(Document document, Block? block, Block? into, string name)
    {
        ArgumentNullException.ThrowIfNull(document);
        Document = document;
        Original = block;
        _into = into;
        Copy = new Document();
        Copy.Root.Name = name;
        foreach (Layer layer in document.Layers)
        {
            var copy = new Layer(layer.Name) { IsHidden = layer.IsHidden };
            Copy.AddLayer(copy);
            _layers[copy] = layer;
        }
        Copy.Materials.AddRange(document.Materials);
        Copy.Textures.AddRange(document.Textures);
        if (block is not null)
        {
            _originals[Copy.Root] = block;
            var copies = new Dictionary<Block, Block>(ReferenceEqualityComparer.Instance) { [block] = Copy.Root };
            Fill(block, Copy.Root, copies, new Dictionary<Entity, Entity>(ReferenceEqualityComparer.Instance));
        }
        Session = new EditSession(Copy);
        document.Changed += OnDocumentChanged;
    }

    /// <summary>A draft of a new block, empty, which saving adds to a document with a reference to it in a block, at its origin.</summary>
    /// <param name="into">The block, the model or another, that the reference goes into.</param>
    /// <exception cref="ArgumentException">The block to go into is not one of the document.</exception>
    public static BlockDraft ForNew(Document document, Block into, string name)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(into);
        ArgumentNullException.ThrowIfNull(name);
        if (into.Document != document)
        {
            throw new ArgumentException("The block to go into is not one of the document.", nameof(into));
        }
        return new BlockDraft(document, null, into, name);
    }

    /// <summary>The document the block is in, which saving changes.</summary>
    public Document Document { get; }

    /// <summary>The block of the document the draft is of; null for a new block not yet saved.</summary>
    public Block? Original { get; private set; }

    /// <summary>The copy, edited apart: a document whose model is the block, whose blocks are those it holds.</summary>
    public Document Copy { get; }

    /// <summary>Runs the edits of the copy and undoes them.</summary>
    public EditSession Session { get; }

    /// <summary>Whether the copy changed since it was made or saved; a new block always has something to save.</summary>
    public bool IsModified => Session.IsModified || Original is null;

    /// <summary>
    /// Whether the document changed the block, or a block it holds, since the copy was made or saved: saving replaces
    /// those changes with the copy.
    /// </summary>
    public bool IsOriginalChanged { get; private set; }

    /// <summary>Raised when the document takes the block away, as by the undo of what added it: the draft has nowhere to go.</summary>
    public event EventHandler? OriginalRemoved;

    /// <summary>
    /// What saving would break in the document, in words, one line each: the parts taken away that animations move,
    /// that others follow or that are followed, the anchors and points of view taken away, the changes the document made
    /// meanwhile; empty for nothing.
    /// </summary>
    public IReadOnlyList<string> Breaks()
    {
        var breaks = new List<string>();
        if (IsOriginalChanged)
        {
            breaks.Add($"{Copy.Root.Name} was changed in the model since it was opened here: saving replaces those changes.");
        }
        HashSet<Entity> removed = Removed(Plan());
        foreach (Animation animation in Document.Animations)
        {
            if (animation.Targets.FirstOrDefault(removed.Contains) is { } moved)
            {
                breaks.Add($"The animation {animation.Name} moves {NameOf(moved)}, which is taken away.");
            }
        }
        foreach (Attachment attachment in Document.Attachments)
        {
            if (removed.Contains(attachment.Follower))
            {
                breaks.Add($"{NameOf(attachment.Follower)} follows an anchor, and is taken away.");
            }
            else if (removed.Contains(attachment.Anchor) || attachment.Chain.Any(removed.Contains))
            {
                breaks.Add($"{NameOf(attachment.Follower)} follows an anchor that is taken away.");
            }
        }
        foreach (AnchorEntity anchor in removed.OfType<AnchorEntity>())
        {
            string kind = anchor.Kind == AnchorKind.PointOfView ? "point of view" : "anchor";
            breaks.Add(anchor.Name is { } name ? $"The {kind} {name} is taken away." : $"A {kind} is taken away.");
        }
        return breaks;
    }

    /// <summary>
    /// Saves the copy into the document through its session, as one step to undo there; the draft goes on from what
    /// is saved, as unchanged.
    /// </summary>
    /// <exception cref="EditRefusedException">A change was refused; the document is as it was.</exception>
    /// <exception cref="InvalidOperationException">The block is no longer in the document.</exception>
    public void Save(EditSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!ReferenceEquals(session.Document, Document))
        {
            throw new ArgumentException("The session is not that of the document of the block.", nameof(session));
        }
        if (Original is { } original && original.Document != Document || Original is null && _into!.Document != Document)
        {
            throw new InvalidOperationException("The block is no longer in the document.");
        }

        List<(Block Original, Block Copy, List<(Entity Copy, Entity? Kept)> Entities)> plan = Plan();
        var commands = new List<IEditCommand>();
        var made = new Dictionary<Entity, Entity>(ReferenceEqualityComparer.Instance); // copy → new entity of the document
        var kept = new Dictionary<Entity, Entity>(ReferenceEqualityComparer.Instance); // copy → entity of the document kept
        var newBlocks = plan.Select(pair => pair.Original).Where(block => block.Document is null).ToList();
        var newLayers = new Dictionary<Layer, Layer>(ReferenceEqualityComparer.Instance);
        foreach (Layer layer in Copy.Layers.Where(layer => !_layers.ContainsKey(layer)))
        {
            newLayers[layer] = new Layer(layer.Name) { IsHidden = layer.IsHidden };
        }
        // Within the draft, the copies of the layers of the document as they were: the names and the visibility given
        // to them there go to theirs.
        commands.AddRange(newLayers.Values.Select(layer => new AddLayerCommand(Document, layer)));
        foreach ((Layer copy, Layer layer) in _layers)
        {
            if (copy.Document == Copy && layer.Document == Document)
            {
                if (copy.Name != layer.Name)
                {
                    commands.Add(new RenameLayerCommand(layer, copy.Name));
                }
                if (copy.IsHidden != layer.IsHidden)
                {
                    commands.Add(new SetLayerHiddenCommand(layer, copy.IsHidden));
                }
            }
        }
        commands.AddRange(Copy.Materials.Where(material => !Document.Materials.Contains(material))
            .Select(material => new AddMaterialCommand(Document, material)));
        if (newBlocks.Count > 0)
        {
            commands.Add(new AddBlocksCommand(Document, newBlocks));
        }
        Layer? LayerOf(Layer? layer) => layer is null ? null
            : _layers.TryGetValue(layer, out Layer? original) ? original
            : newLayers.GetValueOrDefault(layer);
        Block BlockOf(Block copy) => plan.First(pair => ReferenceEquals(pair.Copy, copy)).Original;

        foreach ((Block block, Block copy, List<(Entity Copy, Entity? Kept)> entities) in plan)
        {
            if (block.Name != copy.Name && block.Document is not null)
            {
                commands.Add(new RenameBlockCommand(block, copy.Name, Document));
            }
            var after = new List<Entity>();
            foreach ((Entity entity, Entity? source) in entities)
            {
                if (source is null)
                {
                    Entity added = Made(entity, BlockOf, LayerOf);
                    made[entity] = added;
                    after.Add(added);
                    continue;
                }
                commands.AddRange(Updates(entity, source, LayerOf));
                kept[entity] = source;
                after.Add(source);
            }
            commands.Add(new ArrangeCommand(block, after));
        }
        // The sets of variants changed on either side, the parts they hide being those saved.
        foreach ((Block block, Block copy, _) in plan)
        {
            bool synced = _syncedSets.TryGetValue(copy, out var last) &&
                ReferenceEquals(last.Copy, copy.VariantSets) && ReferenceEquals(last.Original, block.VariantSets);
            if (!synced && (copy.VariantSets.Count > 0 || block.VariantSets.Count > 0))
            {
                commands.Add(new SetVariantSetsCommand("Edit variants", block, WithParts(copy.VariantSets,
                    entity => made.GetValueOrDefault(entity) ?? kept.GetValueOrDefault(entity))));
            }
        }
        if (Original is null)
        {
            Block added = plan[0].Original;
            commands.Add(new AddEntityCommand("Add block", _into!, new BlockReference(added, Geometry.Transform.Identity)));
        }
        // The animations brought into the copy, as by an import, move what they moved there.
        BlockReference? TargetOf(BlockReference copy) =>
            (made.GetValueOrDefault(copy) ?? kept.GetValueOrDefault(copy)) as BlockReference;
        List<Animation> brought = [.. Copy.Animations.Where(animation => !_savedAnimations.Contains(animation))];
        var animations = new List<Animation>();
        foreach (Animation animation in brought)
        {
            List<AnimationChannel> channels = [.. animation.Channels
                .Where(channel => TargetOf(channel.Target) is not null)
                .Select(channel => new AnimationChannel(TargetOf(channel.Target)!, channel.Property,
                    channel.Interpolation, channel.Times, channel.Values))];
            if (channels.Count > 0)
            {
                animations.Add(new Animation(animation.Name, channels));
            }
        }
        if (animations.Count > 0)
        {
            commands.Add(new AddAnimationsCommand(Document, animations));
        }

        _saving = true;
        try
        {
            session.Execute(new CompositeCommand($"Save {Copy.Root.Name}", commands));
        }
        finally
        {
            _saving = false;
        }

        // The draft goes on from what is saved: the copies are now of the entities and blocks saved.
        foreach ((Entity copy, Entity entity) in made)
        {
            _entities[copy] = entity;
        }
        foreach ((Block block, Block copy, _) in plan)
        {
            _originals[copy] = block;
            _syncedSets[copy] = (copy.VariantSets, block.VariantSets);
            copy.Name = block.Name; // that of a block made, when another of the document had the name of the copy
        }
        foreach ((Layer copy, Layer layer) in newLayers)
        {
            _layers[copy] = layer;
        }
        _savedAnimations.UnionWith(brought);
        Original ??= plan[0].Original;
        IsOriginalChanged = false;
        Session.MarkSaved();
    }

    /// <summary>Stops following the changes of the document.</summary>
    public void Dispose() => Document.Changed -= OnDocumentChanged;

    // Each block of the copy, the model first then those it reaches, with its original, a new one for those the copy
    // made; and each entity of it with the original it is kept as: the entity it was copied from, when that is still
    // in the original block and the copy can be turned into it.
    private List<(Block Original, Block Copy, List<(Entity Copy, Entity? Kept)> Entities)> Plan()
    {
        var plan = new List<(Block, Block, List<(Entity, Entity?)>)>();
        var seen = new HashSet<Block>(ReferenceEqualityComparer.Instance);
        var pending = new Queue<Block>([Copy.Root]);
        var named = new HashSet<string>(); // the names of the blocks made, which the document does not have yet
        while (pending.Count > 0)
        {
            Block copy = pending.Dequeue();
            if (!seen.Add(copy))
            {
                continue;
            }
            // A block taken away from the document, as by an undo, is made again, with a name no other block has.
            Block original = _originals.TryGetValue(copy, out Block? known) && known.Document == Document
                ? known
                : new Block(Document.Blocks.UniqueName(copy.Name, named));
            named.Add(original.Name);
            var entities = new List<(Entity, Entity?)>();
            foreach (Entity entity in copy.Entities)
            {
                Entity? kept = _entities.TryGetValue(entity, out Entity? source) &&
                    ReferenceEquals(source.Owner, original) && Keeps(entity, source)
                    ? source
                    : null;
                entities.Add((entity, kept));
                if (entity is BlockReference reference)
                {
                    pending.Enqueue(reference.Block);
                }
            }
            plan.Add((original, copy, entities));
        }
        return plan;
    }

    // The entities of the original blocks that saving takes away.
    private static HashSet<Entity> Removed(List<(Block Original, Block Copy, List<(Entity Copy, Entity? Kept)> Entities)> plan)
    {
        var kept = new HashSet<Entity>(plan.SelectMany(pair => pair.Entities).Select(entry => entry.Kept).OfType<Entity>(),
            ReferenceEqualityComparer.Instance);
        return new HashSet<Entity>(plan.Where(pair => pair.Original.Document is not null)
            .SelectMany(pair => pair.Original.Entities).Where(entity => !kept.Contains(entity)), ReferenceEqualityComparer.Instance);
    }

    // Whether a copy can be turned into the entity it was copied from by changing what can be changed: what it
    // references, the points of a mesh and the line of a guide cannot.
    private bool Keeps(Entity copy, Entity original) => (copy, original) switch
    {
        (BlockReference reference, BlockReference source) =>
            _originals.TryGetValue(reference.Block, out Block? block) && ReferenceEquals(block, source.Block),
        (MeshEntity mesh, MeshEntity source) => ReferenceEquals(mesh.Vertices, source.Vertices) &&
            ReferenceEquals(mesh.Triangles, source.Triangles),
        (GuideEntity guide, GuideEntity source) => guide.Point == source.Point && guide.Direction == source.Direction,
        (AnchorEntity anchor, AnchorEntity source) => anchor.Kind == source.Kind,
        (BrepEntity shape, BrepEntity source) => ReferenceEquals(shape.Kernel, source.Kernel),
        _ => false,
    };

    // The commands that change an entity kept as its copy is.
    private IEnumerable<IEditCommand> Updates(Entity copy, Entity kept, Func<Layer?, Layer?> layerOf)
    {
        if (copy.Name != kept.Name)
        {
            yield return new RenameCommand(kept, copy.Name, Document);
        }
        if (copy.IsHidden != kept.IsHidden)
        {
            yield return new SetHiddenCommand([kept], copy.IsHidden);
        }
        if (layerOf(copy.Layer) is var layer && !ReferenceEquals(layer, kept.Layer))
        {
            yield return new SetLayerCommand([kept], layer);
        }
        switch (copy, kept)
        {
            case (BlockReference reference, BlockReference source):
                if (reference.Transform != source.Transform)
                {
                    yield return new SetTransformCommand("Move", source, reference.Transform);
                }
                foreach ((string set, string option) in reference.Variants.Where(choice =>
                             source.Variants.GetValueOrDefault(choice.Key) != choice.Value))
                {
                    yield return new ChooseVariantCommand([source], set, option);
                }
                break;
            case (AnchorEntity anchor, AnchorEntity source) when anchor.Placement != source.Placement:
                yield return new SetAnchorCommand("Move", source, anchor.Placement);
                break;
            case (MeshEntity mesh, MeshEntity source) when !ReferenceEquals(mesh.Material, source.Material):
                yield return new SetMeshMaterialCommand(source, mesh.Material);
                break;
            case (BrepEntity shape, BrepEntity source) when !ReferenceEquals(shape.Shape, source.Shape) ||
                !SameMaterials(shape.FaceMaterials, source.FaceMaterials):
                yield return new ReplaceShapeCommand("Edit", source, shape.Shape, new Dictionary<int, Material>(shape.FaceMaterials));
                break;
        }
    }

    private static bool SameMaterials(IReadOnlyDictionary<int, Material> a, IReadOnlyDictionary<int, Material> b) =>
        a.Count == b.Count && a.All(entry => b.TryGetValue(entry.Key, out Material? other) && ReferenceEquals(other, entry.Value));

    // The copies of a block and of those it reaches, as the copy of the block holds them.
    private void Fill(Block original, Block copy, Dictionary<Block, Block> copies, Dictionary<Entity, Entity> made)
    {
        Dictionary<Entity, Entity> madeEntities = made; // original → copy
        Block CopyOf(Block block)
        {
            if (!copies.TryGetValue(block, out Block? made))
            {
                made = new Block(block.Name);
                copies[block] = made;
                _originals[made] = block;
                Copy.Blocks.Add(made);
                Fill(block, made, copies, madeEntities);
            }
            return made;
        }
        Layer? LayerOf(Layer? layer) => layer is null ? null
            : _layers.FirstOrDefault(pair => ReferenceEquals(pair.Value, layer)).Key;
        foreach (Entity entity in original.Entities)
        {
            Entity entityCopy = Made(entity, CopyOf, LayerOf);
            copy.Entities.Add(entityCopy);
            _entities[entityCopy] = entity;
            madeEntities[entity] = entityCopy;
        }
        // The blocks it holds are filled by now: the parts the variants hide are their copies.
        copy.VariantSets = WithParts(original.VariantSets, madeEntities.GetValueOrDefault);
        _syncedSets[copy] = (copy.VariantSets, original.VariantSets);
    }

    // Sets of variants with the parts they hide given by a map, those it has nothing for left out; the same sets when
    // they hide nothing.
    private static IReadOnlyList<VariantSet> WithParts(IReadOnlyList<VariantSet> sets, Func<Entity, Entity?> map)
    {
        if (!sets.Any(set => set.Options.Any(option => option.Hidden.Count > 0)))
        {
            return sets;
        }
        IReadOnlyList<Entity>? Mapped(IReadOnlyList<Entity> path)
        {
            var parts = new List<Entity>(path.Count);
            foreach (Entity entity in path)
            {
                if (map(entity) is not { } part)
                {
                    return null;
                }
                parts.Add(part);
            }
            return parts;
        }
        return
        [
            .. sets.Select(set => set with
            {
                Options =
                [
                    .. set.Options.Select(option => option.Hidden.Count == 0 ? option : option with
                    {
                        Hidden = [.. option.Hidden.Select(Mapped).OfType<IReadOnlyList<Entity>>()],
                    }),
                ],
            }),
        ];
    }

    // An entity like another, with the blocks it references and its layer given by the maps.
    private static Entity Made(Entity entity, Func<Block, Block> blockOf, Func<Layer?, Layer?> layerOf)
    {
        Entity made = entity switch
        {
            BlockReference reference => new BlockReference(blockOf(reference.Block), reference.Transform)
            {
                Variants = reference.Variants,
            },
            BrepEntity shape => new BrepEntity(shape.Kernel, shape.Shape, shape.FaceMaterials),
            MeshEntity mesh => new MeshEntity(mesh.Vertices, mesh.Triangles, mesh.Normals, mesh.TextureCoordinates)
            {
                Material = mesh.Material,
            },
            GuideEntity guide => new GuideEntity(guide.Point, guide.Direction),
            AnchorEntity anchor => new AnchorEntity(anchor.Placement, anchor.Kind),
            _ => throw new ArgumentException($"An entity of type {entity.GetType().Name} cannot be copied.", nameof(entity)),
        };
        made.Name = entity.Name;
        made.IsHidden = entity.IsHidden;
        made.Layer = layerOf(entity.Layer);
        return made;
    }

    private static string NameOf(Entity entity) => entity switch
    {
        { Name: { } name } => name,
        BlockReference reference => reference.Block.Name,
        _ => "a part",
    };

    // The document changing the block, or a block it holds, or taking the block away.
    private void OnDocumentChanged(object? sender, DocumentChange change)
    {
        if (change is BlockRemoved { Block: var removed } && ReferenceEquals(removed, Original))
        {
            OriginalRemoved?.Invoke(this, EventArgs.Empty);
            return;
        }
        Block? changed = change switch
        {
            EntityAdded added => added.Block,
            EntityRemoved removedEntity => removedEntity.Block,
            EntityReplaced replaced => replaced.Block,
            ShapeReplaced shape => shape.Entity.Owner,
            PropertyChanged { Target: Entity entity } => entity.Owner,
            PropertyChanged { Target: Block block } => block,
            _ => null,
        };
        if (changed is not null && _originals.ContainsValue(changed) && !_saving)
        {
            IsOriginalChanged = true;
        }
    }

    private bool _saving;

    /// <summary>Adds blocks to a document; undoing takes them away.</summary>
    private sealed class AddBlocksCommand(Document document, IReadOnlyList<Block> blocks) : IEditCommand
    {
        public string Name => "Add blocks";

        public void Apply() => document.Blocks.AddRange(blocks);

        public void Revert()
        {
            foreach (Block block in blocks)
            {
                document.Blocks.Remove(block);
            }
        }
    }

    /// <summary>Adds animations to a document; undoing takes them away.</summary>
    private sealed class AddAnimationsCommand(Document document, IReadOnlyList<Animation> animations) : IEditCommand
    {
        public string Name => "Add animations";

        public void Apply() => document.Animations.AddRange(animations);

        public void Revert()
        {
            foreach (Animation animation in animations)
            {
                document.Animations.Remove(animation);
            }
        }
    }

    /// <summary>
    /// Makes the entities of a block those given, in their order, taking away the others and moving none that stays in
    /// place; undoing puts back those it had, in their order.
    /// </summary>
    private sealed class ArrangeCommand(Block block, IReadOnlyList<Entity> entities) : IEditCommand
    {
        private readonly Entity[] _before = [.. block.Entities];

        public string Name => "Arrange";

        public void Apply() => Arrange(entities);

        public void Revert() => Arrange(_before);

        private void Arrange(IReadOnlyList<Entity> wanted)
        {
            var keep = new HashSet<Entity>(wanted, ReferenceEqualityComparer.Instance);
            for (int i = block.Entities.Count - 1; i >= 0; i--)
            {
                if (!keep.Contains(block.Entities[i]))
                {
                    block.Entities.RemoveAt(i);
                }
            }
            for (int i = 0; i < wanted.Count; i++)
            {
                if (i < block.Entities.Count && ReferenceEquals(block.Entities[i], wanted[i]))
                {
                    continue;
                }
                block.Entities.Remove(wanted[i]);
                block.Entities.Insert(i, wanted[i]);
            }
        }
    }
}
