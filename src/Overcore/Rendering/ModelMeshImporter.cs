using Overcore.Components;
using Overcore.Core;
using SharpGLTF.Schema2;
using System.Linq;
using System.Numerics;
using Veldrid;

namespace Overcore.Rendering;

/// <summary>
/// Converts glTF mesh primitives into engine <see cref="Mesh"/> data, including morph targets and skinning influences.
/// </summary>
public static class ModelMeshImporter
{
    /// <summary>
    /// Welds every primitive of a glTF mesh into one vertex/index pair, reading the attributes the engine's vertex
    /// carries — including the bone data the old loader dropped.
    /// </summary>
    public static Components.Mesh ImportMesh(SharpGLTF.Schema2.Mesh gltfMesh, ImportedModel? result = null)
    {
        ArgumentNullException.ThrowIfNull(gltfMesh);

        List<Vertex> vertices = [];
        List<uint> indices = [];
        List<MeshSubmesh> submeshes = [];
        int primitiveIndex = 0;

        // Morph targets weld like the vertices do: one delta list per target, appended per primitive with zero
        // padding wherever a primitive does not carry that target.
        string[] targetNames = MorphTargetNames(gltfMesh);
        List<Vector3>[] targetDeltas = new List<Vector3>[targetNames.Length];

        for (int target = 0; target < targetDeltas.Length; target++)
        {
            targetDeltas[target] = [];
        }

        foreach (MeshPrimitive primitive in gltfMesh.Primitives)
        {
            int materialIndex = primitiveIndex++;
            Accessor? positionsAccessor = primitive.GetVertexAccessor("POSITION");

            if (positionsAccessor is null)
            {
                result?.Warnings.Add($"A primitive of mesh '{gltfMesh.Name}' has no POSITION and was skipped.");
                continue;
            }

            IList<Vector3> positions = positionsAccessor.AsVector3Array();
            IList<Vector3>? normals = primitive.GetVertexAccessor("NORMAL")?.AsVector3Array();
            IList<Vector2>? texCoords = primitive.GetVertexAccessor("TEXCOORD_0")?.AsVector2Array();
            IList<Vector2>? texCoords1 = primitive.GetVertexAccessor("TEXCOORD_1")?.AsVector2Array();

            // COLOR_0 comes back as an accessor array, which exposes IReadOnlyList but not IList — the component
            // order is read through the read-only interface rather than the mutable one.
            IReadOnlyList<Vector4>? colors = primitive.GetVertexAccessor("COLOR_0")?.AsColorArray();

            IList<Vector4>? jointWeights = primitive.GetVertexAccessor("WEIGHTS_0")?.AsVector4Array();
            IList<Vector4>? jointIndices = primitive.GetVertexAccessor("JOINTS_0")?.AsVector4Array();

            // This primitive's morph deltas, in its own vertex order; appended to the welded lists below.
            List<Vector3>[] primitiveDeltas = new List<Vector3>[targetDeltas.Length];

            for (int target = 0; target < primitiveDeltas.Length; target++)
            {
                primitiveDeltas[target] = new List<Vector3>(positions.Count);

                if (target < primitive.MorphTargetsCount
                    && primitive.GetMorphTargetAccessors(target).TryGetValue("POSITION", out Accessor? deltaAccessor)
                    && deltaAccessor is not null)
                {
                    IList<Vector3> deltas = deltaAccessor.AsVector3Array();

                    for (int vertexIndex = 0; vertexIndex < positions.Count; vertexIndex++)
                    {
                        primitiveDeltas[target].Add(vertexIndex < deltas.Count ? deltas[vertexIndex] : Vector3.Zero);
                    }
                }
                else
                {
                    for (int vertexIndex = 0; vertexIndex < positions.Count; vertexIndex++)
                    {
                        primitiveDeltas[target].Add(Vector3.Zero);
                    }
                }

                if (target < primitive.MorphTargetsCount)
                {
                    IReadOnlyDictionary<string, Accessor> accessors = primitive.GetMorphTargetAccessors(target);

                    if (accessors.ContainsKey("NORMAL") || accessors.ContainsKey("TANGENT"))
                    {
                        result?.Warnings.Add(
                            $"Mesh '{gltfMesh.Name}' morph target '{targetNames[target]}' has NORMAL/TANGENT deltas; only its POSITION deltas are imported.");
                    }
                }
            }

            uint baseVertex = (uint)vertices.Count;
            int indexStart = indices.Count;

            for (int vertexIndex = 0; vertexIndex < positions.Count; vertexIndex++)
            {
                RgbaFloat color = colors is not null && vertexIndex < colors.Count
                    ? new RgbaFloat(colors[vertexIndex].X, colors[vertexIndex].Y, colors[vertexIndex].Z, colors[vertexIndex].W)
                    : RgbaFloat.White;

                Vector4 boneIndices = Vector4.Zero;
                Vector4 boneWeights = Vector4.Zero;

                if (jointWeights is not null && vertexIndex < jointWeights.Count)
                {
                    (boneIndices, boneWeights) = NormalizeInfluences(jointWeights[vertexIndex], jointIndices, vertexIndex);
                }

                vertices.Add(new Vertex(
                    positions[vertexIndex],
                    normals is not null && vertexIndex < normals.Count ? normals[vertexIndex] : Vector3.UnitY,
                    color,
                    texCoords is not null && vertexIndex < texCoords.Count ? texCoords[vertexIndex] : Vector2.Zero,
                    texCoords1 is not null && vertexIndex < texCoords1.Count ? texCoords1[vertexIndex] : Vector2.Zero,
                    boneIndices,
                    boneWeights));
            }

            IList<uint> primitiveIndices = primitive.IndexAccessor is not null
                ? primitive.IndexAccessor.AsIndicesArray()
                : Enumerable.Range(0, positions.Count).Select(index => (uint)index).ToList();

            // glTF draws counter-clockwise from the outside; the engine's pipelines are front-face clockwise, which is
            // why every hand-built mesh in Mesh.cs reverses its winding. The same reversal happens once here.
            for (int triangle = 0; triangle + 2 < primitiveIndices.Count; triangle += 3)
            {
                indices.Add(baseVertex + primitiveIndices[triangle]);
                indices.Add(baseVertex + primitiveIndices[triangle + 2]);
                indices.Add(baseVertex + primitiveIndices[triangle + 1]);
            }

            int indexCount = indices.Count - indexStart;
            if (indexCount > 0)
                submeshes.Add(new MeshSubmesh(indexStart, indexCount, materialIndex));

            for (int target = 0; target < targetDeltas.Length; target++)
            {
                targetDeltas[target].AddRange(primitiveDeltas[target]);
            }
        }

        Components.Mesh imported = new(vertices.ToArray(), indices.ToArray(), submeshes);

        for (int target = 0; target < targetNames.Length; target++)
        {
            imported.AddMorphTarget(new MorphTarget(targetNames[target], targetDeltas[target].ToArray()));
        }

        return imported;
    }

    /// <summary>
    /// Clamps a vertex to the four influences a <see cref="Vertex"/> can carry, renormalizing what is left so a
    /// dropped weight does not shrink the mesh toward the origin.
    /// </summary>
    /// <remarks>
    /// A vertex whose weights are all zero is pinned to bone zero with full weight instead of collapsing to the
    /// renderer's origin — the failure that makes an imported character vanish into a point.
    /// </remarks>
    public static (Vector4 Indices, Vector4 Weights) NormalizeInfluences(
        Vector4 weights,
        IList<Vector4>? indices,
        int vertexIndex)
    {
        Vector4 source = indices is not null && vertexIndex < indices.Count
            ? indices[vertexIndex]
            : Vector4.Zero;

        Span<float> kept = stackalloc float[4];
        Span<float> keptIndices = stackalloc float[4];

        int keptCount = 0;
        float total = 0f;

        ReadOnlySpan<float> weightComponents = [weights.X, weights.Y, weights.Z, weights.W];
        ReadOnlySpan<float> indexComponents = [source.X, source.Y, source.Z, source.W];

        for (int slot = 0; slot < 4; slot++)
        {
            float weight = weightComponents[slot];

            if (!(weight > 0f) || !float.IsFinite(weight))
            {
                continue;
            }

            kept[keptCount] = weight;
            keptIndices[keptCount] = indexComponents[slot];
            total += weight;
            keptCount++;
        }

        if (keptCount == 0 || total <= 0f)
        {
            return (Vector4.Zero, new Vector4(1f, 0f, 0f, 0f));
        }

        Vector4 resultIndices = Vector4.Zero;
        Vector4 resultWeights = Vector4.Zero;

        resultIndices.X = keptIndices[0];
        resultWeights.X = kept[0] / total;

        if (keptCount > 1)
        {
            resultIndices.Y = keptIndices[1];
            resultWeights.Y = kept[1] / total;
        }

        if (keptCount > 2)
        {
            resultIndices.Z = keptIndices[2];
            resultWeights.Z = kept[2] / total;
        }

        if (keptCount > 3)
        {
            resultIndices.W = keptIndices[3];
            resultWeights.W = kept[3] / total;
        }

        return (resultIndices, resultWeights);
    }

    /// <summary>
    /// The morph-target names a mesh declares — glTF's <c>extras.targetNames</c> convention — or <c>Target N</c>
    /// when the file named none. Names are identity for animation and the inspector, not order: the weight index
    /// is what binds a curve to a target.
    /// </summary>
    internal static string[] MorphTargetNames(SharpGLTF.Schema2.Mesh gltfMesh)
    {
        int count = 0;

        foreach (MeshPrimitive primitive in gltfMesh.Primitives)
        {
            count = Math.Max(count, primitive.MorphTargetsCount);
        }

        string[] names = new string[count];

        if (gltfMesh.Extras is System.Text.Json.Nodes.JsonObject extras
            && extras.TryGetPropertyValue("targetNames", out System.Text.Json.Nodes.JsonNode? namesNode)
            && namesNode is System.Text.Json.Nodes.JsonArray namesArray)
        {
            for (int index = 0; index < count && index < namesArray.Count; index++)
            {
                try
                {
                    names[index] = namesArray[index]?.GetValue<string>() ?? $"Target {index}";
                }
                catch (InvalidOperationException)
                {
                    names[index] = $"Target {index}";
                }
            }
        }

        for (int index = 0; index < count; index++)
        {
            names[index] ??= $"Target {index}";
        }

        return names;
    }
}
