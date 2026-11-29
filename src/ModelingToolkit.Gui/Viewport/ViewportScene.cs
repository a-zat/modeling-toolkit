using ModelingToolkit.Core.Geometry;
using ModelingToolkit.Core.Kernel;
using ModelingToolkit.Core.Model;
using ModelingToolkit.Gui.Viewport.Interop;

namespace ModelingToolkit.Gui.Viewport;

/// <summary>
/// A mesh placed in the model space with a material, as indices into the lists of a <see cref="ViewportScene"/>, and
/// the path of the leaf of the model tree that places it: the entities from the model to its mesh.
/// </summary>
internal readonly record struct ViewportInstance(int Mesh, int Material, Transform Placement, IReadOnlyList<Entity> Path);

/// <summary>A tessellation of a B-rep entity, for one of its shapes: null when it could not be made, with a warning.</summary>
internal sealed record ShapeMesh(BrepEntity Entity, IKernelShape Shape, ShapeTessellation? Tessellation, string? Warning);

/// <summary>
/// What the 3D view shows of a document: each mesh, material and texture once, and an instance for each placement of a
/// mesh, through the block references that reach it from the model space. A mesh without a material, and a face of a
/// shape without one, take <see cref="DefaultMaterial"/>. The instances follow the order of the model tree, so that
/// those of a node are consecutive. A B-rep shape is shown as its tessellation, made once, for a deflection that is a
/// fraction of the size of the shape, with the materials of its faces.
/// </summary>
/// <remarks>
/// The scene follows the changes of the document through <see cref="Update"/>, which walks the model again, cheaply as
/// the meshes are kept, and changes in the viewer only the instances that differ: those of the same path keep their
/// index in the viewer. A shape that changed keeps its previous tessellation until the new one, made in the background
/// (see <see cref="TakeShapesToTessellate"/>), is accepted; one made for a shape that has changed again is discarded.
/// The scene is used from one thread, the background tessellations aside.
/// </remarks>
internal sealed class ViewportScene
{
    // The deflection of a shape is this part of its diagonal, but not less than the minimum, in millimetres.
    private const double RelativeDeflection = 0.001;
    private const double MinimumDeflection = 0.001;

    private readonly Block _root;

    private readonly List<MeshEntity?> _meshes = [];
    private readonly List<Polylines?> _meshEdges = [];
    private readonly List<ShapeTessellation?> _meshShapes = []; // for the meshes of shapes, picked by their elements
    private readonly List<int[]?> _meshFaceMaterials = []; // of the faces of the meshes of shapes painted, -1 for none
    private readonly List<(MeshEntity Mesh, string FaceMaterials)> _meshKeys = []; // of each mesh in _meshIndices
    private readonly List<Material> _materials = [];
    private readonly List<int> _materialTextures = [];
    private readonly List<Texture> _textures = [];
    // A mesh once for each painting of its faces: the materials of the faces, as a key, empty for none.
    private readonly Dictionary<(MeshEntity Mesh, string FaceMaterials), int> _meshIndices = [];
    private readonly Dictionary<Material, int> _materialIndices = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Texture, int> _textureIndices = new(ReferenceEqualityComparer.Instance);

    // The latest tessellation accepted for each B-rep entity, possibly of a shape it no longer has, and the shapes
    // being tessellated.
    private readonly Dictionary<BrepEntity, ShapeMesh> _tessellations = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<BrepEntity, IKernelShape> _tessellating = new(ReferenceEqualityComparer.Instance);
    private readonly List<string> _warnings = [];

    private List<ViewportInstance> _instances = [];
    // Made when first needed from the instances, and made again after they change: the instances placed through each
    // reference, and the index of the instance of each path.
    private Dictionary<BlockReference, List<int>>? _instancesUnder;
    private Dictionary<IReadOnlyList<Entity>, int>? _instanceOfPath;
    private List<BrepEntity> _reachedShapes = [];
    private IReadOnlyDictionary<BlockReference, Transform> _pose = new Dictionary<BlockReference, Transform>();

    // The viewer that shows the scene, and the index there of each mesh, texture, material and instance of the scene,
    // -1 for those it could not show.
    private IViewerScene? _viewer;
    private readonly List<int> _shownMeshes = [];
    private readonly List<int> _shownTextures = [];
    private readonly List<int> _shownMaterials = [];
    private List<int> _shownInstances = [];
    private Dictionary<int, int>? _sceneInstanceOf; // of each instance of the viewer, made when first needed

    private ViewportScene(Block root)
    {
        _root = root;
    }

    /// <summary>A light grey, rather rough plastic.</summary>
    public static Material DefaultMaterial { get; } = new("Default")
    {
        BaseColor = new Color(0.42f, 0.45f, 0.5f),
        Roughness = 0.7f,
    };

    /// <summary>
    /// The meshes with triangles, those of the shapes included; meshes without any show nothing. A mesh that no
    /// instance places any more, after an update, is null.
    /// </summary>
    public IReadOnlyList<MeshEntity?> Meshes => _meshes;

    /// <summary>
    /// For each mesh, the edges to draw in place of those of its triangles: those of the shape it is the tessellation
    /// of, or its sharp edges (<see cref="SharpEdges"/>).
    /// </summary>
    public IReadOnlyList<Polylines?> MeshEdges => _meshEdges;

    public IReadOnlyList<Material> Materials => _materials;

    /// <summary>For each material, its base colour texture as an index into <see cref="Textures"/>, or -1.</summary>
    public IReadOnlyList<int> MaterialTextures => _materialTextures;

    public IReadOnlyList<Texture> Textures => _textures;

    public IReadOnlyList<ViewportInstance> Instances => _instances;

    /// <summary>The meshes of the instances, each placed in the model space.</summary>
    public IEnumerable<(MeshEntity Mesh, Transform Placement)> PlacedMeshes() =>
        _instances.Select(instance => (Mesh: _meshes[instance.Mesh], instance.Placement))
            .Where(placed => placed.Mesh is not null)
            .Select(placed => (placed.Mesh!, placed.Placement));

    /// <summary>What the scene left out when it was made: the shapes that could not be turned into triangles, and why.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>
    /// Makes the scene of a block, the model of a document or another of its blocks, tessellating its shapes in
    /// parallel.
    /// </summary>
    public static ViewportScene Of(Block root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var scene = new ViewportScene(root);
        List<BrepEntity> shapes = scene.ReachedShapes();
        var results = new ShapeMesh[shapes.Count];
        Parallel.For(0, shapes.Count, index => results[index] = Tessellate(shapes[index], shapes[index].Shape));
        // The warnings follow the order of the model, whatever the order in which the shapes were done.
        foreach (ShapeMesh result in results)
        {
            scene._tessellations[result.Entity] = result;
            if (result.Warning is { } warning)
            {
                scene._warnings.Add(warning);
            }
        }

        scene.SetInstances(scene.Build());
        return scene;
    }

    /// <summary>
    /// Tessellates a shape of a B-rep entity; safe on any thread. A shape that cannot be turned into triangles gives a
    /// warning instead, as one that has been disposed in the meantime.
    /// </summary>
    public static ShapeMesh Tessellate(BrepEntity brep, IKernelShape shape)
    {
        try
        {
            BoundingBox box = brep.Kernel.GetBoundingBox(shape);
            if (box.IsEmpty)
            {
                return new(brep, shape, null, $"{NameOf(brep)} cannot be shown: it has no geometry.");
            }
            double diagonal = Math.Sqrt(
                Math.Pow(box.Max.X - box.Min.X, 2) + Math.Pow(box.Max.Y - box.Min.Y, 2) +
                Math.Pow(box.Max.Z - box.Min.Z, 2));
            double deflection = Math.Max(diagonal * RelativeDeflection, MinimumDeflection);
            return new(brep, shape, brep.Kernel.Tessellate(shape, deflection), null);
        }
        catch (Exception exception)
            when (exception is ArgumentException or GeometryKernelException or ObjectDisposedException)
        {
            return new(brep, shape, null, $"{NameOf(brep)} cannot be shown: {exception.Message}");
        }
    }

    /// <summary>
    /// The shapes of the model, as of the last <see cref="Update"/>, that the scene shows with an older tessellation, or
    /// not at all yet, and that are not being tessellated: they are now, until <see cref="Accept"/> receives their
    /// tessellation.
    /// </summary>
    public IReadOnlyList<(BrepEntity Entity, IKernelShape Shape)> TakeShapesToTessellate()
    {
        var shapes = new List<(BrepEntity, IKernelShape)>();
        foreach (BrepEntity brep in _reachedShapes)
        {
            IKernelShape shape = brep.Shape;
            bool current = _tessellations.TryGetValue(brep, out ShapeMesh? known) && ReferenceEquals(known.Shape, shape);
            bool pending = _tessellating.TryGetValue(brep, out IKernelShape? started) && ReferenceEquals(started, shape);
            if (!current && !pending)
            {
                _tessellating[brep] = shape;
                shapes.Add((brep, shape));
            }
        }
        return shapes;
    }

    /// <summary>
    /// Takes a tessellation made in the background, unless its entity has another shape by now. Returns whether it was
    /// taken: the scene shows it at the next <see cref="Update"/>.
    /// </summary>
    public bool Accept(ShapeMesh result)
    {
        if (_tessellating.TryGetValue(result.Entity, out IKernelShape? started) && ReferenceEquals(started, result.Shape))
        {
            _tessellating.Remove(result.Entity);
        }
        if (!ReferenceEquals(result.Entity.Shape, result.Shape))
        {
            return false;
        }

        _tessellations[result.Entity] = result;
        return true;
    }

    /// <summary>
    /// Walks the model again, after changes of the document, and changes in the viewer that shows the scene the
    /// instances that differ. The selection must be shown again afterwards: removed instances may have been part of it.
    /// </summary>
    public void Update()
    {
        List<ViewportInstance> next = Build();
        if (_viewer is { } viewer)
        {
            ShowNewResources(viewer);
            SetShown(Synchronize(viewer, next));
        }

        SetInstances(next);
        ReleaseUnusedMeshes();
    }

    /// <summary>
    /// Shows options of the sets of variants of the block at the root, as a reference to it that chose them would,
    /// from the next <see cref="Update"/>; empty shows the first option of each.
    /// </summary>
    public void SetRootVariants(IReadOnlyDictionary<string, string> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        _rootChoices = choices.Count == 0 && _root.VariantSets.Count == 0
            ? null
            : new BlockReference(_root, Transform.Identity) { Variants = choices };
    }

    // A reference to the root, not in the document, that holds the options shown of its sets of variants.
    private BlockReference? _rootChoices;

    private BlockReference RootChoices => _rootChoices ??= new BlockReference(_root, Transform.Identity);

    // The material shown in place of one of the entity a path ends with, by the options chosen along it and at the root.
    private Material? Shown(Material? material, IReadOnlyList<Entity> path)
    {
        material = BlockReference.Shown(material, path);
        return _root.VariantSets.Count > 0
            ? RootChoices.Replace(material)
            : material;
    }

    // Whether the options chosen along a path, and at the root, hide the part it ends with.
    private bool IsHiddenByVariants(List<Entity> path) =>
        BlockReference.IsHiddenByVariants(path) ||
        _root.VariantSets.Count > 0 && RootChoices.Hides(path, 0);

    /// <summary>
    /// Places block references, such as the parts moved by animations, with other transformations than their own,
    /// from the next <see cref="Update"/>: the document is left as it is.
    /// </summary>
    public void SetPose(IReadOnlyDictionary<BlockReference, Transform> pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        _pose = pose;
    }

    /// <summary>
    /// Places block references otherwise than by their transformation, as <see cref="SetPose"/>, at once: only the
    /// instances placed through the references whose placement changed are placed again, in the viewer that shows the
    /// scene too, without walking the model. Whether any instance moved.
    /// </summary>
    public bool ShowPose(IReadOnlyDictionary<BlockReference, Transform> pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        var moved = new HashSet<BlockReference>(ReferenceEqualityComparer.Instance);
        foreach ((BlockReference reference, Transform transform) in pose)
        {
            if (!_pose.TryGetValue(reference, out Transform? before) || before != transform)
            {
                moved.Add(reference);
            }
        }
        foreach (BlockReference reference in _pose.Keys)
        {
            if (!pose.ContainsKey(reference))
            {
                moved.Add(reference);
            }
        }
        _pose = pose;
        if (moved.Count == 0)
        {
            return false;
        }

        _instancesUnder ??= IndexUnder(_instances);
        var touched = new HashSet<int>();
        foreach (BlockReference reference in moved)
        {
            if (_instancesUnder.TryGetValue(reference, out List<int>? under))
            {
                touched.UnionWith(under);
            }
        }
        bool changed = false;
        foreach (int index in touched)
        {
            ViewportInstance instance = _instances[index];
            Transform placement = PlacementOf(instance.Path);
            if (placement == instance.Placement)
            {
                continue;
            }
            instance = instance with { Placement = placement };
            _instances[index] = instance;
            changed = true;
            if (_viewer is { } viewer)
            {
                int shown = _shownInstances[index];
                _shownInstances[index] = shown < 0 ? Show(viewer, instance) : Change(viewer, shown, instance);
                _sceneInstanceOf = null;
            }
        }
        return changed;
    }

    // The placement of the entity a path ends with, by the references along it as posed.
    private Transform PlacementOf(IReadOnlyList<Entity> path)
    {
        Transform placement = Transform.Identity;
        for (int index = 0; index < path.Count - 1; index++)
        {
            if (path[index] is BlockReference reference)
            {
                placement *= _pose.TryGetValue(reference, out Transform? posed) ? posed : reference.Transform;
            }
        }
        return placement;
    }

    private static Dictionary<BlockReference, List<int>> IndexUnder(List<ViewportInstance> instances)
    {
        var under = new Dictionary<BlockReference, List<int>>(ReferenceEqualityComparer.Instance);
        for (int index = 0; index < instances.Count; index++)
        {
            foreach (Entity entity in instances[index].Path)
            {
                if (entity is BlockReference reference)
                {
                    if (!under.TryGetValue(reference, out List<int>? list))
                    {
                        under[reference] = list = [];
                    }
                    list.Add(index);
                }
            }
        }
        return under;
    }

    private void SetInstances(List<ViewportInstance> instances)
    {
        _instances = instances;
        _instancesUnder = null;
        _instanceOfPath = null;
    }

    private void SetShown(List<int> shown)
    {
        _shownInstances = shown;
        _sceneInstanceOf = null;
    }

    // The index of the instance of a path; -1 for none.
    private int InstanceOf(IReadOnlyList<Entity> path)
    {
        if (_instanceOfPath is null)
        {
            _instanceOfPath = new Dictionary<IReadOnlyList<Entity>, int>(PathComparer.Instance);
            for (int index = 0; index < _instances.Count; index++)
            {
                _instanceOfPath[_instances[index].Path] = index;
            }
        }
        return _instanceOfPath.GetValueOrDefault(path, -1);
    }

    /// <summary>
    /// The instances that a node of the model tree places, given its path: the entities from the model to the node.
    /// All of them for the empty path, the model; none for a path that is not in the document.
    /// </summary>
    public Range InstancesOf(IReadOnlyList<Entity> path)
    {
        // Those of a node are consecutive, in the order of the tree.
        int first = _instances.FindIndex(instance => StartsWith(instance.Path, path));
        if (first < 0)
        {
            return default;
        }

        int end = first + 1;
        while (end < _instances.Count && StartsWith(_instances[end].Path, path))
        {
            end++;
        }
        return first..end;
    }

    /// <summary>The path of the leaf of the model tree that places an instance; null for an index out of range.</summary>
    public IReadOnlyList<Entity>? PathOf(int instance) =>
        instance >= 0 && instance < _instances.Count ? _instances[instance].Path : null;

    /// <summary>As <see cref="PathOf"/>, for an instance of the viewer that shows the scene; null for -1.</summary>
    public IReadOnlyList<Entity>? PathOfShown(int viewerInstance)
    {
        if (viewerInstance < 0)
        {
            return null;
        }
        if (_sceneInstanceOf is null)
        {
            _sceneInstanceOf = [];
            for (int index = 0; index < _shownInstances.Count; index++)
            {
                if (_shownInstances[index] >= 0)
                {
                    _sceneInstanceOf[_shownInstances[index]] = index;
                }
            }
        }
        return _sceneInstanceOf.TryGetValue(viewerInstance, out int instance) ? PathOf(instance) : null;
    }

    /// <summary>Shows the scene in a viewer, in place of what it showed, and turns the camera to it.</summary>
    /// <param name="images">The image of each texture, null for those that could not be decoded.</param>
    public void ShowIn(IViewerScene viewer, IReadOnlyList<TextureImage?> images)
    {
        viewer.Clear();
        _viewer = viewer;
        _shownMeshes.Clear();
        _shownTextures.Clear();
        _shownMaterials.Clear();
        _shownTextures.AddRange(images.Select(image => image is null ? -1 : viewer.AddTexture(image)));
        ShowNewResources(viewer);
        SetShown(_instances.Select(instance => Show(viewer, instance)).ToList());
        viewer.FitAll();
    }

    /// <summary>
    /// The element of a shape that a pick of the viewer that shows the scene finds; null when it finds no element, as
    /// on a mesh, picked as a whole, or on nothing.
    /// </summary>
    public ElementReference? ElementOf(ViewerPick pick)
    {
        ElementKind? kind = pick.Kind switch
        {
            NativeElementKind.Face => ElementKind.Face,
            NativeElementKind.Edge => ElementKind.Edge,
            NativeElementKind.Vertex => ElementKind.Vertex,
            _ => null,
        };
        return kind is { } known && PathOfShown(pick.Instance) is { } path && path[^1] is BrepEntity
            ? new ElementReference(path, known, pick.Index)
            : null;
    }

    /// <summary>
    /// The faces and edges of the shapes of the root, those that can be edited there, that a window of the view holds
    /// whole, or, when crossing, that it touches. The points are placed on the view by a projection, which gives NaN for
    /// those behind the camera.
    /// </summary>
    public List<ElementReference> ElementsIn(
        Func<Point3d[], (double X, double Y)[]> project, WindowArea window, bool crossing)
    {
        var found = new List<ElementReference>();
        foreach (ViewportInstance instance in _instances)
        {
            if (instance.Path is not [BrepEntity] || _meshShapes[instance.Mesh] is not { } shape)
            {
                continue;
            }
            (double X, double Y)[] corners = project([.. shape.Mesh.Vertices.Select(instance.Placement.Apply)]);
            Triangle[] triangles = shape.Mesh.Triangles;
            for (int face = 0; face < shape.FaceCount; face++)
            {
                Range range = shape.TrianglesOf(face);
                (int start, int length) = range.GetOffsetAndLength(triangles.Length);
                IEnumerable<((double X, double Y) A, (double X, double Y) B, (double X, double Y) C)> faceTriangles =
                    triangles.Skip(start).Take(length).Select(t => (corners[t.A], corners[t.B], corners[t.C]));
                if (length > 0 && (crossing ? faceTriangles.Any(window.Touches) : faceTriangles.All(window.Holds)))
                {
                    found.Add(new ElementReference(instance.Path, ElementKind.Face, face));
                }
            }
            for (int polyline = 0; polyline < shape.Edges.Count; polyline++)
            {
                (double X, double Y)[] points = project([.. shape.Edges[polyline].ToArray().Select(instance.Placement.Apply)]);
                bool selected = crossing
                    ? points.Zip(points.Skip(1)).Any(segment => window.Touches(segment.First, segment.Second))
                    : points.All(window.Holds);
                if (selected)
                {
                    found.Add(new ElementReference(instance.Path, ElementKind.Edge, shape.EdgeIndices[polyline]));
                }
            }
        }
        return found;
    }

    /// <summary>
    /// The components and meshes of the root that a window of the view holds whole, every placement of their meshes, or,
    /// when crossing, that it touches; the shapes of the root are taken by their faces and edges (<see cref="ElementsIn"/>).
    /// </summary>
    public List<Entity> EntitiesIn(Func<Point3d[], (double X, double Y)[]> project, WindowArea window, bool crossing)
    {
        var taken = new Dictionary<Entity, bool>(ReferenceEqualityComparer.Instance);
        foreach (ViewportInstance instance in _instances)
        {
            if (instance.Path is not [var entity, ..] || instance.Path is [BrepEntity] || _meshes[instance.Mesh] is not { } mesh ||
                crossing && taken.GetValueOrDefault(entity))
            {
                continue;
            }
            (double X, double Y)[] corners = project([.. mesh.Vertices.Select(instance.Placement.Apply)]);
            IEnumerable<((double X, double Y) A, (double X, double Y) B, (double X, double Y) C)> triangles =
                mesh.Triangles.Select(t => (corners[t.A], corners[t.B], corners[t.C]));
            bool hit = crossing ? triangles.Any(window.Touches) : triangles.All(window.Holds);
            taken[entity] = crossing ? hit : taken.GetValueOrDefault(entity, true) && hit;
        }
        return [.. taken.Where(entry => entry.Value).Select(entry => entry.Key)];
    }

    /// <summary>
    /// Highlights elements as selected in the viewer that shows the scene, in place of those highlighted before; null
    /// for none. The elements that the scene does not show, as its shapes are being tessellated or no longer have them,
    /// are left out.
    /// </summary>
    public void ShowElementsIn(IViewerScene viewer, IEnumerable<ElementReference>? elements)
    {
        var shown = new List<ViewerElement>();
        foreach (ElementReference element in elements ?? [])
        {
            int instance = InstanceOf(element.Path);
            if (instance < 0 || _shownInstances[instance] < 0 ||
                _meshShapes[_instances[instance].Mesh] is not { } shape || !Has(shape, element))
            {
                continue;
            }

            NativeElementKind kind = element.Kind switch
            {
                ElementKind.Face => NativeElementKind.Face,
                ElementKind.Edge => NativeElementKind.Edge,
                _ => NativeElementKind.Vertex,
            };
            shown.Add(new ViewerElement(_shownInstances[instance], kind, element.Index));
        }
        viewer.SetHighlightedElements(shown.ToArray());

        static bool Has(ShapeTessellation shape, ElementReference element) => element.Kind switch
        {
            ElementKind.Face => element.Index < shape.FaceCount,
            ElementKind.Edge => shape.EdgeIndices.Contains(element.Index),
            _ => element.Index < shape.Vertices.Length,
        };
    }

    /// <summary>
    /// Shows as selected the instances of nodes of the model tree, given their paths, in the viewer that shows the scene;
    /// those of the last one as selected last.
    /// </summary>
    public void ShowSelectionIn(IViewerScene viewer, IReadOnlyList<IReadOnlyList<Entity>> paths)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(paths);
        int[] Shown(IReadOnlyList<Entity> path) =>
            [.. _shownInstances.Take(InstancesOf(path)).Where(instance => instance >= 0)];
        int[] selected = [.. paths.Take(paths.Count - 1).SelectMany(Shown)];
        int[] active = paths.Count > 0 ? Shown(paths[^1]) : [];
        viewer.SetSelection(selected, active);
    }

    /// <summary>
    /// Makes the instances of what a reference places not found under the pointer, in the viewer that shows the scene,
    /// as while it follows the pointer to be moved; null makes all found.
    /// </summary>
    public void ShowUnpickableIn(IViewerScene viewer, BlockReference? moving)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (moving is not null)
        {
            _instancesUnder ??= IndexUnder(_instances);
        }
        int[] unpickable = moving is null || !_instancesUnder!.TryGetValue(moving, out List<int>? under)
            ? []
            : [.. under.Where(i => _shownInstances[i] >= 0).Select(i => _shownInstances[i])];
        viewer.SetUnpickable(unpickable);
    }

    // The instances of the model as it is now, with the meshes and the materials they need.
    private List<ViewportInstance> Build()
    {
        var instances = new List<ViewportInstance>();
        _reachedShapes = [];
        var reached = new HashSet<BrepEntity>(ReferenceEqualityComparer.Instance);
        Visit(_root, Transform.Identity, [], instances, reached);

        // The tessellations of the shapes no longer in the model are of no use.
        foreach (BrepEntity gone in _tessellations.Keys.Where(brep => !reached.Contains(brep)).ToList())
        {
            _tessellations.Remove(gone);
        }
        return instances;
    }

    /// <param name="placement">From the coordinates of the block to those of the model space.</param>
    private void Visit(
        Block block, Transform placement, List<Entity> path, List<ViewportInstance> instances, HashSet<BrepEntity> reached)
    {
        foreach (Entity entity in block.Entities)
        {
            if (entity.IsHidden || entity.Layer is { IsHidden: true })
            {
                continue;
            }
            path.Add(entity);
            if (IsHiddenByVariants(path))
            {
                path.RemoveAt(path.Count - 1);
                continue;
            }
            switch (entity)
            {
                case MeshEntity mesh when mesh.Triangles.Length > 0:
                    instances.Add(new(IndexOf(mesh, null, null), IndexOf(Shown(mesh.Material, path)), placement,
                        [.. path]));
                    break;
                case BrepEntity brep:
                    if (reached.Add(brep))
                    {
                        _reachedShapes.Add(brep);
                    }
                    if (_tessellations.GetValueOrDefault(brep) is { Tessellation: { } tessellation } shown)
                    {
                        instances.Add(new(
                            IndexOf(tessellation.Mesh, tessellation, FaceMaterialsOf(brep, shown, path)), IndexOf(DefaultMaterial),
                            placement, [.. path]));
                    }
                    break;
                case BlockReference reference:
                    Transform transform = _pose.TryGetValue(reference, out Transform? posed) ? posed : reference.Transform;
                    Visit(reference.Block, placement * transform, path, instances, reached);
                    break;
            }
            path.RemoveAt(path.Count - 1);
        }
    }

    // The shapes that the model reaches, once each however often they are placed, in the order of the model.
    private List<BrepEntity> ReachedShapes()
    {
        var shapes = new List<BrepEntity>();
        var seenShapes = new HashSet<BrepEntity>(ReferenceEqualityComparer.Instance);
        var seenBlocks = new HashSet<Block>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<Block>([_root]);
        while (pending.TryPop(out Block? block))
        {
            if (!seenBlocks.Add(block))
            {
                continue;
            }
            foreach (Entity entity in block.Entities)
            {
                if (entity is BrepEntity brep && seenShapes.Add(brep))
                {
                    shapes.Add(brep);
                }
                else if (entity is BlockReference reference)
                {
                    pending.Push(reference.Block);
                }
            }
        }
        return shapes;
    }

    // The instances of the same path keep their index in the viewer, changed if they differ; the others are added or
    // removed. Returns the index in the viewer of each instance of next.
    private List<int> Synchronize(IViewerScene viewer, List<ViewportInstance> next)
    {
        var previous = new Dictionary<IReadOnlyList<Entity>, int>(PathComparer.Instance);
        for (int index = 0; index < _instances.Count; index++)
        {
            previous[_instances[index].Path] = index;
        }

        var shown = new List<int>(next.Count);
        foreach (ViewportInstance instance in next)
        {
            if (!previous.Remove(instance.Path, out int index))
            {
                shown.Add(Show(viewer, instance));
                continue;
            }

            int viewerInstance = _shownInstances[index];
            ViewportInstance before = _instances[index];
            if (before.Mesh == instance.Mesh && before.Material == instance.Material &&
                before.Placement == instance.Placement)
            {
                shown.Add(viewerInstance);
            }
            else if (viewerInstance < 0)
            {
                shown.Add(Show(viewer, instance));
            }
            else
            {
                shown.Add(Change(viewer, viewerInstance, instance));
            }
        }

        foreach (int index in previous.Values)
        {
            if (_shownInstances[index] >= 0)
            {
                viewer.RemoveInstance(_shownInstances[index]);
            }
        }
        return shown;
    }

    // A mesh or a placement that the viewer refuses, with positions that are not finite or a placement that flattens
    // the mesh, is left out, rather than the whole document.
    private int Show(IViewerScene viewer, ViewportInstance instance)
    {
        int mesh = _shownMeshes[instance.Mesh];
        if (mesh < 0)
        {
            return -1;
        }

        try
        {
            return viewer.AddInstance(mesh, _shownMaterials[instance.Material], instance.Placement);
        }
        catch (ArgumentException)
        {
            return -1;
        }
    }

    private int Change(IViewerScene viewer, int viewerInstance, ViewportInstance instance)
    {
        int mesh = _shownMeshes[instance.Mesh];
        if (mesh >= 0)
        {
            try
            {
                viewer.SetInstance(viewerInstance, mesh, _shownMaterials[instance.Material], instance.Placement);
                return viewerInstance;
            }
            catch (ArgumentException)
            {
                // Removed below, as the viewer refuses its new mesh or placement.
            }
        }

        viewer.RemoveInstance(viewerInstance);
        return -1;
    }

    // The textures, materials and meshes added to the scene since the viewer last received them.
    private void ShowNewResources(IViewerScene viewer)
    {
        for (int index = _shownTextures.Count; index < _textures.Count; index++)
        {
            _shownTextures.Add(TextureImage.Decode(_textures[index]) is { } image ? viewer.AddTexture(image) : -1);
        }
        for (int index = _shownMaterials.Count; index < _materials.Count; index++)
        {
            int texture = _materialTextures[index];
            _shownMaterials.Add(viewer.AddMaterial(_materials[index], texture < 0 ? -1 : _shownTextures[texture]));
        }
        for (int index = _shownMeshes.Count; index < _meshes.Count; index++)
        {
            int shown = -1;
            if (_meshes[index] is { } mesh)
            {
                try
                {
                    int[]? faceMaterials = _meshFaceMaterials[index]?
                        .Select(material => material < 0 ? -1 : _shownMaterials[material]).ToArray();
                    shown = viewer.AddMesh(mesh, _meshEdges[index], _meshShapes[index], faceMaterials);
                }
                catch (ArgumentException)
                {
                    // Left out, with the instances that place it.
                }
            }
            _shownMeshes.Add(shown);
        }
    }

    // The meshes that no instance places, such as the previous tessellation of a shape, are released, in the viewer
    // too. Their indices are not given again.
    private void ReleaseUnusedMeshes()
    {
        var used = new HashSet<int>(_instances.Select(instance => instance.Mesh));
        for (int index = 0; index < _meshes.Count; index++)
        {
            if (_meshes[index] is not { } mesh || used.Contains(index))
            {
                continue;
            }

            if (_viewer is { } viewer && _shownMeshes[index] >= 0)
            {
                viewer.RemoveMesh(_shownMeshes[index]);
            }
            _meshIndices.Remove(_meshKeys[index]);
            _meshes[index] = null;
            _meshEdges[index] = null;
            _meshShapes[index] = null;
            _meshFaceMaterials[index] = null;
        }
    }

    private static bool StartsWith(IReadOnlyList<Entity> path, IReadOnlyList<Entity> prefix)
    {
        if (prefix.Count > path.Count)
        {
            return false;
        }
        for (int index = 0; index < prefix.Count; index++)
        {
            if (!ReferenceEquals(path[index], prefix[index]))
            {
                return false;
            }
        }
        return true;
    }

    private static string NameOf(BrepEntity brep) => brep.Name ?? "A shape";

    // The materials of the faces of a shape shown by a tessellation, as indices into the materials of the scene, -1
    // for the faces that have none; null for a shape without any. Those of a shape that is being tessellated anew are
    // left out: they are of the faces of the new shape.
    // The options of variants chosen along the path replace them.
    private int[]? FaceMaterialsOf(BrepEntity brep, ShapeMesh shown, IReadOnlyList<Entity> path)
    {
        if (brep.FaceMaterials.Count == 0 || !ReferenceEquals(shown.Shape, brep.Shape) || shown.Tessellation is null)
        {
            return null;
        }

        int[] materials = new int[shown.Tessellation.FaceCount];
        for (int face = 0; face < materials.Length; face++)
        {
            materials[face] = Shown(brep.MaterialOf(face), path) is { } material ? IndexOf(material) : -1;
        }
        return materials;
    }

    // The mesh of a shape whose faces have textures, with the texture coordinates of each such face, in millimetres
    // along it, divided by the size of its texture; the mesh as it is otherwise.
    private MeshEntity Textured(MeshEntity mesh, ShapeTessellation shape, int[] faceMaterials)
    {
        if (mesh.TextureCoordinates is not { } coordinates ||
            !faceMaterials.Any(material => material >= 0 && _materials[material].BaseColorTexture is not null))
        {
            return mesh;
        }

        var scaled = (System.Numerics.Vector2[])coordinates.Clone();
        var done = new bool[scaled.Length]; // the faces have vertices of their own: each is scaled once
        for (int face = 0; face < faceMaterials.Length; face++)
        {
            if (faceMaterials[face] < 0 || _materials[faceMaterials[face]] is not { BaseColorTexture: not null } material)
            {
                continue;
            }

            float scale = 1f / Math.Max(material.TextureSize, 1e-3f);
            foreach (Triangle triangle in mesh.Triangles.AsSpan()[shape.TrianglesOf(face)])
            {
                foreach (int vertex in (ReadOnlySpan<int>)[triangle.A, triangle.B, triangle.C])
                {
                    if (!done[vertex])
                    {
                        scaled[vertex] *= scale;
                        done[vertex] = true;
                    }
                }
            }
        }
        return new MeshEntity(mesh.Vertices, mesh.Triangles, mesh.Normals, scaled);
    }

    private static string Key(int[]? faceMaterials) => faceMaterials is null ? string.Empty : string.Join(',', faceMaterials);

    private int IndexOf(MeshEntity mesh, ShapeTessellation? shape, int[]? faceMaterials)
    {
        (MeshEntity, string) key = (mesh, Key(faceMaterials));
        if (!_meshIndices.TryGetValue(key, out int index))
        {
            index = _meshIndices[key] = _meshes.Count;
            _meshKeys.Add(key);
            _meshes.Add(shape is not null && faceMaterials is not null ? Textured(mesh, shape, faceMaterials) : mesh);
            // A mesh read from a file has no edges but those of its triangles: the sharp ones outline it.
            _meshEdges.Add(shape?.Edges ?? SharpEdges.Of(mesh.Vertices, mesh.Triangles, mesh.Normals));
            _meshShapes.Add(shape);
            _meshFaceMaterials.Add(faceMaterials);
        }

        return index;
    }

    private int IndexOf(Material? material)
    {
        material ??= DefaultMaterial;
        if (!_materialIndices.TryGetValue(material, out int index))
        {
            index = _materialIndices[material] = _materials.Count;
            _materials.Add(material);
            _materialTextures.Add(material.BaseColorTexture is { } texture ? IndexOf(texture) : -1);
        }

        return index;
    }

    private int IndexOf(Texture texture)
    {
        if (!_textureIndices.TryGetValue(texture, out int index))
        {
            index = _textureIndices[texture] = _textures.Count;
            _textures.Add(texture);
        }

        return index;
    }

    /// <summary>Paths are equal when they are made of the same entities.</summary>
    private sealed class PathComparer : IEqualityComparer<IReadOnlyList<Entity>>
    {
        public static PathComparer Instance { get; } = new();

        public bool Equals(IReadOnlyList<Entity>? x, IReadOnlyList<Entity>? y) =>
            ReferenceEquals(x, y) || (x is not null && y is not null && x.Count == y.Count && StartsWith(x, y));

        public int GetHashCode(IReadOnlyList<Entity> path)
        {
            var hash = new HashCode();
            foreach (Entity entity in path)
            {
                hash.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(entity));
            }
            return hash.ToHashCode();
        }
    }
}
