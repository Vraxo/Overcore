using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using SharpGLTF.Schema2;
using SharpGLTF.Transforms;
using System.Numerics;

using Material = Overcore.Core.Material;

namespace Overcore.Rendering;

/// <summary>
/// Builds the imported scene-object hierarchy and skeletons from a glTF node graph: one <see cref="GameObject"/> per
/// node, parented to match the file, with mesh/skinning content attached.
/// </summary>
internal static class ModelHierarchyImporter
{
    /// <summary>
    /// Builds every skeleton the file declares. Bones become objects here if they were not made already, which is
    /// what lets a skin be resolved before the hierarchy walk reaches its joints.
    /// </summary>
    internal static Dictionary<Skin, Skeleton> BuildSkeletons(
        ModelRoot model,
        Dictionary<Node, GameObject> objects,
        ImportedModel result)
    {
        Dictionary<Skin, Skeleton> skeletons = [];

        for (int index = 0; index < model.LogicalSkins.Count; index++)
        {
            Skin skin = model.LogicalSkins[index];

            string name = string.IsNullOrWhiteSpace(skin.Name) ? $"Skin {index}" : skin.Name;
            Skeleton skeleton = new() { Name = name };

            // The bind inverses line up with the joints by index, and that index order is the bone index the mesh's
            // JOINTS_0 refers to. Nothing may reorder this list.
            IReadOnlyList<Matrix4x4> bindInverses = skin.InverseBindMatrices;
            IReadOnlyList<Node> joints = skin.Joints;

            for (int jointIndex = 0; jointIndex < joints.Count; jointIndex++)
            {
                Node jointNode = joints[jointIndex];

                GameObject bone = objects.TryGetValue(jointNode, out GameObject? existing)
                    ? existing
                    : CreateObject(jointNode, objects);

                Matrix4x4 bindInverse = jointIndex < bindInverses.Count
                    ? bindInverses[jointIndex]
                    : Matrix4x4.Identity;

                skeleton.AddBone(bone, bindInverse);
            }

            if (skin.Skeleton is not null)
            {
                skeleton.RootBone = objects.TryGetValue(skin.Skeleton, out GameObject? root)
                    ? root
                    : CreateObject(skin.Skeleton, objects);
            }

            if (joints.Count == 0)
            {
                result.Warnings.Add($"Skin '{name}' names no joints; its meshes keep their bind pose.");
            }

            skeletons[skin] = skeleton;
            result.Skeletons[name] = skeleton;
        }

        return skeletons;
    }

    /// <summary>Builds one node and everything under it, in the order a file lists them.</summary>
    internal static GameObject BuildHierarchy(
        Node node,
        GameObject? parent,
        string parentPath,
        Dictionary<Node, GameObject> objects,
        HashSet<Node> visited,
        Dictionary<Skin, Skeleton> skeletons,
        Dictionary<SharpGLTF.Schema2.Mesh, Components.Mesh> meshCache,
        ImportedModel result)
    {
        GameObject gameObject = objects.TryGetValue(node, out GameObject? existing)
            ? existing
            : CreateObject(node, objects);

        string path = PathOf(node, parentPath);

        result.ObjectsByPath.TryAdd(path, new ImportedObject(gameObject, node.LogicalIndex));

        if (parent is not null && gameObject.Transform.Parent is null)
        {
            gameObject.Transform.Parent = parent.Transform;
        }

        // A node reached twice — a shared child, or a cycle in a malformed file — is built once and not walked again.
        if (!visited.Add(node))
        {
            return gameObject;
        }

        AttachContent(node, gameObject, skeletons, meshCache, result);

        foreach (Node child in node.VisualChildren)
        {
            BuildHierarchy(child, gameObject, path, objects, visited, skeletons, meshCache, result);
        }

        return gameObject;
    }

    /// <summary>
    /// Creates the object for a node, with its name and its local transform, and registers it by node.
    /// </summary>
    /// <remarks>
    /// The object's *path* is registered by <see cref="BuildHierarchy"/> only, once the walk knows where the node sits.
    /// A joint reached early — from a skin, before the hierarchy gets there — is the same object as the node, so
    /// registering the path here would record it against an empty parent path and then refuse to correct it.
    /// </remarks>
    internal static GameObject CreateObject(Node node, Dictionary<Node, GameObject> objects)
    {
        string name = string.IsNullOrWhiteSpace(node.Name)
            ? $"Node {node.LogicalIndex}"
            : node.Name;

        GameObject gameObject = new(name);

        // Decomposed TRS where the file has it; a node carrying a matrix is decomposed by SharpGLTF. An animated node
        // starts at its static pose, which is why the clips can be sampled from zero without a first-frame snap.
        AffineTransform transform = node.LocalTransform;

        gameObject.Transform.Position = transform.Translation;
        gameObject.Transform.Rotation = transform.Rotation;
        gameObject.Transform.Scale = transform.Scale;

        objects[node] = gameObject;

        return gameObject;
    }

    /// <summary>Adds the mesh a node carries, as a renderer whose mesh came from this file.</summary>
    internal static void AttachContent(
        Node node,
        GameObject gameObject,
        Dictionary<Skin, Skeleton> skeletons,
        Dictionary<SharpGLTF.Schema2.Mesh, Components.Mesh> meshCache,
        ImportedModel result)
    {
        if (node.Mesh is null)
        {
            return;
        }

        string meshName = string.IsNullOrWhiteSpace(node.Mesh.Name)
            ? $"Mesh {node.Mesh.LogicalIndex}"
            : node.Mesh.Name;

        if (!meshCache.TryGetValue(node.Mesh, out Components.Mesh? mesh))
        {
            mesh = ModelMeshImporter.ImportMesh(node.Mesh, result);
            meshCache[node.Mesh] = mesh;

            // A mesh is built once however many nodes instance it, so the asset is registered here, in the same
            // place its warning is emitted: instancing the same empty mesh must not warn per node.
            if (mesh.Vertices.Length > 0)
            {
                result.Meshes.TryAdd(meshName, mesh);
            }
        }

        if (mesh.Vertices.Length == 0)
        {
            result.Warnings.Add($"Mesh '{meshName}' has no drawable primitives; node '{gameObject.Name}' renders nothing.");
            return;
        }

        List<Material> materials = ModelMaterialImporter.ImportMaterials(node.Mesh, result);
        Material material = materials.Count > 0 ? materials[0] : new Material(null, "White");

        gameObject.AddComponent(new MeshRenderer
        {
            Mesh = mesh,
            MeshName = meshName,
            Material = material,
            Materials = materials
        });

        // Skinning is recorded, not applied: the renderer keeps its skeleton so increment two can deform with it,
        // and the inspector can show which bones a mesh follows in the meantime.
        if (node.Skin is not null && skeletons.TryGetValue(node.Skin, out Skeleton? skeleton))
        {
            gameObject.AddComponent(new SkinnedMesh(skeleton));
        }

        // Blend shapes ride the same component, bones or no bones: a morph-only mesh is a SkinnedMesh with no
        // skeleton, and its weights start where the file left them (glTF `weights`).
        if (mesh.MorphTargets.Count > 0)
        {
            SkinnedMesh? skinned = gameObject.GetComponent<SkinnedMesh>();

            if (skinned is null)
            {
                skinned = new SkinnedMesh();
                gameObject.AddComponent(skinned);
            }

            IReadOnlyList<float> initialWeights = node.Mesh.MorphWeights;

            for (int index = 0; index < mesh.MorphTargets.Count; index++)
            {
                skinned.SetBlendShapeWeight(index, index < initialWeights.Count ? initialWeights[index] : 0f);
            }
        }
    }

    /// <summary>
    /// The path a hierarchy registration used for a node: its own name, preceded by every visual ancestor's. Null when
    /// the node is not in the file's visual tree at all, which a channel can reach by naming a node no scene lists.
    /// </summary>
    internal static string? PathOfNode(Node node)
    {
        List<string> segments = [];
        Node? current = node;

        while (current is not null)
        {
            segments.Add(string.IsNullOrWhiteSpace(current.Name) ? $"Node {current.LogicalIndex}" : current.Name);
            current = current.VisualParent;
        }

        // A node reached only through an orphan walk has no visual parent, so its own name is the whole path, which is
        // what the orphan registration used.
        segments.Reverse();

        return segments.Count == 0 ? null : string.Join('/', segments);
    }

    /// <summary>The hierarchy path of a node from the model's root, <c>"Armature/Hips/Arm"</c>.</summary>
    internal static string PathOf(Node node, string parentPath)
    {
        string name = string.IsNullOrWhiteSpace(node.Name) ? $"Node {node.LogicalIndex}" : node.Name;

        return string.IsNullOrEmpty(parentPath) ? name : parentPath + "/" + name;
    }

    /// <summary>The node path each imported object was built at.</summary>
    internal static Dictionary<GameObject, string> InvertPaths(ImportedModel result)
    {
        Dictionary<GameObject, string> paths = [];

        foreach ((string path, ImportedObject imported) in result.ObjectsByPath)
        {
            paths[imported.GameObject] = path;
        }

        return paths;
    }
}
