using AwesomeAssertions;
using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using SharpGLTF.Schema2;
using System.Numerics;
using System.Text;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// Morph targets and blend shapes through the importer (<c>docs/animation.md</c> §3.5): glTF <c>targets</c>,
/// <c>weights</c> and <c>extras.targetNames</c> land on the mesh and its <see cref="SkinnedMesh"/>, and a
/// <c>weights</c> channel becomes blend-shape curves instead of a warning.
/// </summary>
public class ModelImporterMorphTests
{
    [Fact]
    public void Import_ReadsTargetsNamesAndWeights_AndAnimatesThem()
    {
        ImportedModel imported = ModelImporter.Import(ModelRoot.ParseGLB(new ArraySegment<byte>(BuildMorphGlb())), "Face.glb");

        imported.Warnings.Should().BeEmpty("morph targets are supported now — the old warning is gone");

        Components.Mesh mesh = imported.Meshes["Face"];
        mesh.MorphTargets.Should().HaveCount(1);
        mesh.MorphTargets[0].Name.Should().Be("Smile", "extras.targetNames names the target");
        mesh.MorphTargets[0].PositionDeltas.Should().HaveCount(3);
        mesh.MorphTargets[0].PositionDeltas[0].Should().Be(new Vector3(0f, 0f, 1f));
        mesh.MorphTargets[0].PositionDeltas[2].Should().Be(new Vector3(0f, 0f, 2f));

        GameObject head = imported.Roots[0];
        SkinnedMesh skinned = head.GetComponent<SkinnedMesh>()!;
        skinned.Should().NotBeNull("a morph-only mesh is a SkinnedMesh with no skeleton");
        skinned.Skeleton.Should().BeNull();
        skinned.GetBlendShapeWeight(0).Should().Be(0.25f, "the file's initial weights are honored");

        AnimationClip grin = imported.Clips["Grin"];
        grin.Curves.Should().HaveCount(1);
        AnimationCurve curve = grin.Curves[0];
        curve.Property.Should().Be(AnimationProperty.BlendShape);
        curve.BonePath.Should().Be("Head");
        curve.Target.Should().Be("Smile");
        curve.Keys.Should().HaveCount(2);
        curve.Keys[0].Value.Should().Be(0f);
        curve.Keys[1].Value.Should().Be(1f);
    }

    [Fact]
    public void Import_WarnsWhenAMorphTargetHasNormalDeltas()
    {
        ImportedModel imported = ModelImporter.Import(
            ModelRoot.ParseGLB(new ArraySegment<byte>(BuildMorphGlb(withNormals: true))),
            "Face.glb");

        imported.Warnings.Should().ContainSingle()
            .Which.Should().Contain("Smile").And.Contain("NORMAL");
        imported.Meshes["Face"].MorphTargets.Should().HaveCount(1, "the position deltas still land");
    }

    [Fact]
    public void Import_FallsBackToOrdinalNames_ForUnnamedTargets()
    {
        ImportedModel imported = ModelImporter.Import(
            ModelRoot.ParseGLB(new ArraySegment<byte>(BuildMorphGlb(withNames: false))),
            "Face.glb");

        imported.Meshes["Face"].MorphTargets[0].Name.Should().Be("Target 0");
    }

    /// <summary>
    /// A valid binary glTF: one triangle with a single morph target, a starting weight, and a clip that animates
    /// the weight — the smallest file that exercises the whole blend-shape import path.
    /// </summary>
    private static byte[] BuildMorphGlb(bool withNormals = false, bool withNames = true)
    {
        // Positions (36), deltas (36), indices (12), animation times (8), animation weights (8).
        const int positionOffset = 0;
        const int deltaOffset = 36;
        const int indicesOffset = 72;
        const int timesOffset = 84;
        const int weightsOffset = 92;

        byte[] binary = new byte[100];

        WriteVector3Array(binary, positionOffset,
        [
            new Vector3(0f, 0f, 0f),
            new Vector3(1f, 0f, 0f),
            new Vector3(0f, 1f, 0f),
        ]);

        WriteVector3Array(binary, deltaOffset,
        [
            new Vector3(0f, 0f, 1f),
            new Vector3(0f, 0f, 1f),
            new Vector3(0f, 0f, 2f),
        ]);

        WriteUInt32(binary, indicesOffset, 0);
        WriteUInt32(binary, indicesOffset + 4, 1);
        WriteUInt32(binary, indicesOffset + 8, 2);

        WriteSingle(binary, timesOffset, 0f);
        WriteSingle(binary, timesOffset + 4, 1f);
        WriteSingle(binary, weightsOffset, 0f);
        WriteSingle(binary, weightsOffset + 4, 1f);

        string normalExtras = withNormals ? ", \"NORMAL\": 5" : string.Empty;
        string names = withNames ? "\"extras\": { \"targetNames\": [\"Smile\"] }, " : string.Empty;

        // The normal accessor is listed last so the animation's input/output indices (3 and 4) do not move.
        string views = withNormals
            ? ", { \"buffer\": 0, \"byteOffset\": 100, \"byteLength\": 36 }"
            : string.Empty;
        string normalAccessor = withNormals
            ? ", { \"bufferView\": 5, \"componentType\": 5126, \"count\": 3, \"type\": \"VEC3\" }"
            : string.Empty;
        int binaryLength = withNormals ? 136 : 100;

        if (withNormals)
        {
            Array.Resize(ref binary, binaryLength);
            WriteVector3Array(binary, 100, [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY]);
        }

        string json = $$"""
        {
          "asset": { "version": "2.0" },
          "scene": 0,
          "scenes": [ { "nodes": [0] } ],
          "nodes": [ { "name": "Head", "mesh": 0 } ],
          "meshes": [
            {
              "name": "Face",
              {{names}}
              "weights": [0.25],
              "primitives": [
                { "attributes": { "POSITION": 0 }, "indices": 2, "targets": [ { "POSITION": 1{{normalExtras}} } ] }
              ]
            }
          ],
          "animations": [
            {
              "name": "Grin",
              "samplers": [ { "input": 3, "output": 4, "interpolation": "LINEAR" } ],
              "channels": [ { "sampler": 0, "target": { "node": 0, "path": "weights" } } ]
            }
          ],
          "accessors": [
            { "bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3", "min": [0, 0, 0], "max": [1, 1, 0] },
            { "bufferView": 1, "componentType": 5126, "count": 3, "type": "VEC3" },
            { "bufferView": 2, "componentType": 5125, "count": 3, "type": "SCALAR" },
            { "bufferView": 3, "componentType": 5126, "count": 2, "type": "SCALAR" },
            { "bufferView": 4, "componentType": 5126, "count": 2, "type": "SCALAR" }{{normalAccessor}}
          ],
          "bufferViews": [
            { "buffer": 0, "byteOffset": 0, "byteLength": 36 },
            { "buffer": 0, "byteOffset": 36, "byteLength": 36 },
            { "buffer": 0, "byteOffset": 72, "byteLength": 12 },
            { "buffer": 0, "byteOffset": 84, "byteLength": 8 },
            { "buffer": 0, "byteOffset": 92, "byteLength": 8 }{{views}}
          ],
          "buffers": [ { "byteLength": {{binaryLength}} } ]
        }
        """;

        return Glb(json, binary);
    }

    private static void WriteVector3Array(byte[] binary, int offset, IReadOnlyList<Vector3> values)
    {
        for (int index = 0; index < values.Count; index++)
        {
            WriteSingle(binary, offset + (index * 12), values[index].X);
            WriteSingle(binary, offset + (index * 12) + 4, values[index].Y);
            WriteSingle(binary, offset + (index * 12) + 8, values[index].Z);
        }
    }

    private static void WriteSingle(byte[] binary, int offset, float value) =>
        BitConverter.TryWriteBytes(binary.AsSpan(offset), value);

    private static void WriteUInt32(byte[] binary, int offset, uint value) =>
        BitConverter.TryWriteBytes(binary.AsSpan(offset), value);

    /// <summary>Wraps a JSON document and a binary chunk in the GLB container the specification defines.</summary>
    private static byte[] Glb(string json, byte[] binary)
    {
        byte[] jsonBytes = Encoding.UTF8.GetBytes(json);
        int jsonPadded = (jsonBytes.Length + 3) & ~3;
        int binaryPadded = (binary.Length + 3) & ~3;

        int total = 12 + 8 + jsonPadded + 8 + binaryPadded;

        using MemoryStream stream = new(total);
        using BinaryWriter writer = new(stream);

        writer.Write(0x46546C67u);          // "glTF"
        writer.Write(2u);                   // version
        writer.Write((uint)total);

        writer.Write((uint)jsonPadded);
        writer.Write(0x4E4F534Au);          // "JSON"
        writer.Write(jsonBytes);
        writer.Write(new byte[jsonPadded - jsonBytes.Length]);

        writer.Write((uint)binaryPadded);
        writer.Write(0x004E4942u);          // "BIN\0"
        writer.Write(binary);
        writer.Write(new byte[binaryPadded - binary.Length]);

        return stream.ToArray();
    }
}
