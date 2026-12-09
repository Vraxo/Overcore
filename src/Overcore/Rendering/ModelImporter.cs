using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Utils;
using SharpGLTF.Schema2;

namespace Overcore.Rendering;

/// <summary>
/// Reads a <c>.gltf</c>/<c>.glb</c> file into Overcore objects: one <see cref="GameObject"/> per glTF node, parented
/// the way the file's node graph is, with a <see cref="MeshRenderer"/> on every node that carries a mesh.
/// </summary>
/// <remarks>
/// <para>
/// This replaces the old <c>ModelLoader</c>, which flattened a file into a name → mesh dictionary and threw the node
/// graph away. The graph is the point: a skeleton is a subtree of transforms, so without the subtree there is nothing
/// to animate.
/// </para>
/// <para>
/// The importer never touches a graphics device, a scene or a window. It is pure file → objects, which is what lets
/// the tests in <c>tests/Overcore.Tests/Rendering</c> import a generated GLB and assert on the hierarchy with no
/// context at all. Only the vertex layout a renderer builds from the result is backend work.
/// </para>
/// <para>
/// Three things are deliberately not done here: skinning on the GPU (the <see cref="Skeleton"/> is built and linked,
/// but nothing deforms a vertex yet), sampling a clip into a pose, and the <c>Animator</c>. What this produces is a
/// rigged hierarchy sitting at its bind pose, with its clips in hand.
/// </para>
/// </remarks>
public static class ModelImporter
{
    /// <summary>Reads a model from disk or from the project's asset bundle.</summary>
    /// <param name="path">Project-relative or absolute path to a <c>.gltf</c> or <c>.glb</c>.</param>
    /// <returns>What the file described, or null when it could not be read at all.</returns>
    public static ImportedModel? Import(string path, bool generateColliders = false, bool convexColliders = false)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        ModelRoot? model = LoadModel(path);

        return model is null ? null : Import(model, path, generateColliders, convexColliders);
    }

    /// <summary>Reads an already-parsed model. The path is carried into the clips' <c>SourcePath</c>.</summary>
    /// <param name="generateColliders">Add a MeshCollider beside every imported MeshRenderer.</param>
    /// <param name="convexColliders">Generate convex hulls rather than concave environment surfaces.</param>
    public static ImportedModel Import(
        ModelRoot model,
        string path,
        bool generateColliders = false,
        bool convexColliders = false)
    {
        ArgumentNullException.ThrowIfNull(model);

        ImportedModel result = new() { SourcePath = path ?? string.Empty };

        Dictionary<Node, GameObject> objects = [];

        // One Mesh per glTF mesh, however many nodes instance it: a file can place the same mesh a hundred times and
        // building it a hundred times would be both slow and a hundred copies of the same vertex buffer.
        Dictionary<SharpGLTF.Schema2.Mesh, Components.Mesh> meshCache = [];

        // Guards the walk against a file whose node graph is not a tree. glTF forbids a node with two parents and
        // forbids cycles, but a malformed file must not take the importer down with a stack overflow.
        HashSet<Node> visited = [];

        // Skins first: a joint's inverse bind matrix is read from the file, and a node that is a joint of one skin
        // may be referenced by another node's mesh before the hierarchy is walked. Building the skeletons up front
        // keeps that single pass.
        Dictionary<Skin, Skeleton> skeletons = ModelHierarchyImporter.BuildSkeletons(model, objects, result);

        // The file's chosen scene, or its first one, or — for a file with no scene at all — every parentless node, so
        // a mesh-only export still imports as something.
        SharpGLTF.Schema2.Scene? scene = model.DefaultScene
            ?? (model.LogicalScenes.Count > 0 ? model.LogicalScenes[0] : null);

        IEnumerable<Node> roots = scene is not null
            ? scene.VisualChildren
            : model.LogicalNodes.Where(node => node.VisualParent is null);

        foreach (Node root in roots)
        {
            GameObject gameObject = ModelHierarchyImporter.BuildHierarchy(root, null, string.Empty, objects, visited, skeletons, meshCache, result);
            result.Roots.Add(gameObject);
        }

        // Objects the walk never reached: a skeleton the file left unparented, or a node the scene does not list but
        // a skin refers to. They are kept, and reported, rather than silently lost.
        foreach (Node node in model.LogicalNodes)
        {
            if (objects.ContainsKey(node))
            {
                continue;
            }

            GameObject orphan = ModelHierarchyImporter.BuildHierarchy(node, null, string.Empty, objects, visited, skeletons, meshCache, result);
            result.Orphans.Add(orphan);
        }

        ModelAnimationImporter.ImportClips(model, result);

        ModelHumanoidProposer.ProposeHumanoids(result);

        if (generateColliders)
        {
            ModelColliderGenerator.GenerateMeshColliders(result, convexColliders);
        }

        return result;
    }

    /// <summary>Opens the file, from the asset bundle when there is one and from disk otherwise.</summary>
    private static ModelRoot? LoadModel(string path)
    {
        try
        {
            string? realPath = ProjectFiles.Find(path);

            if (realPath is not null)
            {
                return ModelRoot.Load(realPath);
            }

            using Stream? stream = ProjectFiles.Open(path);

            if (stream is null)
            {
                Logger.Warning($"[ModelImporter] Model not found: '{path}'");
                return null;
            }

            // A loose .gltf names its .bin and textures by relative path, which a bundle cannot resolve, so only a
            // self-contained .glb is read from a stream.
            if (path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
            {
                return ModelRoot.ReadGLB(stream);
            }

            Logger.Warning($"[ModelImporter] Packed .gltf files ('{path}') are not supported. Use .glb for packed assets.");
            return null;
        }
        catch (Exception exception)
        {
            Logger.Error($"[ModelImporter] Failed to read '{path}': {exception.Message}");
            return null;
        }
    }
}
