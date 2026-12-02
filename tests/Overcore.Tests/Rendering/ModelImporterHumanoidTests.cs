using AwesomeAssertions;
using Overcore.Animation;
using Overcore.Rendering;
using SharpGLTF.Schema2;
using System.Numerics;
using System.Text;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// Import auto-mapping (docs/avatar.md §6): a skinned rig comes back from the importer with a human description
/// proposed from its joints' names — the T-pose rows named by node path, ready for the inspector's mapping editor
/// to correct. The fixture is a hand-written GLB with a fifteen-joint Mixamo-style skeleton.
/// </summary>
public class ModelImporterHumanoidTests
{
    [Fact]
    public void Import_ProposesAMappedHumanoid_ForAMixamoNamedRig()
    {
        ImportedModel imported = ModelImporter.Import(ReadHumanoid(), "Hero.glb");

        imported.HumanoidProposals.Should().HaveCount(1);

        ImportedHumanoid proposal = imported.HumanoidProposals[0];
        proposal.SkeletonName.Should().Be("Rig");

        // The rows are named by node path — the addressing the avatar resolves bones by.
        proposal.TPose.Should().HaveCount(15);
        proposal.TPose[0].Name.Should().Be("Armature/mixamorig:Hips");
        proposal.TPose[1].Name.Should().Be("Armature/mixamorig:Hips/mixamorig:Spine");

        // The names map the whole required set, so the proposal builds without a correction.
        foreach (HumanBodyBones bone in new[]
        {
            HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Head,
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot,
            HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot,
            HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand,
            HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand,
        })
        {
            proposal.Description.Human.Should().Contain(human => human.HumanName == bone,
                $"{HumanTrait.GetBoneName(bone)} is what the names say");
        }

        proposal.Description.Human.Should().Contain(human =>
            human.HumanName == HumanBodyBones.LeftUpperLeg
            && human.BoneName == "Armature/mixamorig:Hips/mixamorig:LeftUpLeg");

        AvatarBuildResult result = proposal.BuildAvatar("Hero");
        result.IsHuman.Should().BeTrue(string.Join("; ", result.Errors));
        result.Avatar.Should().NotBeNull();
    }

    [Fact]
    public void Import_ProposesTheHonestPartialMapping_ForGibberishNames()
    {
        ImportedModel imported = ModelImporter.Import(ReadHumanoid(humanoidNames: false), "Widget.glb");

        imported.HumanoidProposals.Should().HaveCount(1);

        ImportedHumanoid proposal = imported.HumanoidProposals[0];
        proposal.Description.Human.Should().BeEmpty("Widget N names map to no human bone");

        // The proposal lands anyway — the mapping editor opens on it, errors and all.
        AvatarBuildResult result = proposal.BuildAvatar("Widget");
        result.IsHuman.Should().BeFalse();
        result.Errors.Should().NotBeEmpty();
    }

    [Fact]
    public void Import_ProposesNothing_WhenTheFileHasNoSkin()
    {
        ImportedModel imported = ModelImporter.Import(ReadNoSkin(), "Rock.glb");

        imported.HumanoidProposals.Should().BeEmpty();
    }

    private static ModelRoot ReadHumanoid(bool humanoidNames = true) =>
        ModelRoot.ParseGLB(new ArraySegment<byte>(BuildHumanoidGlb(humanoidNames)));

    private static ModelRoot ReadNoSkin() =>
        ModelRoot.ParseGLB(new ArraySegment<byte>(BuildNoSkinGlb()));

    /// <summary>
    /// A valid binary glTF: an armature with fifteen joints named the Mixamo way, a skinned triangle, and the
    /// identity bind pose. With <paramref name="humanoidNames"/> off the joints are <c>Widget N</c> instead —
    /// the same file, saying nothing about being a person.
    /// </summary>
    private static byte[] BuildHumanoidGlb(bool humanoidNames = true)
    {
        string[] joints =
        [
            "mixamorig:Hips", "mixamorig:Spine", "mixamorig:Head",
            "mixamorig:LeftArm", "mixamorig:LeftForeArm", "mixamorig:LeftHand",
            "mixamorig:RightArm", "mixamorig:RightForeArm", "mixamorig:RightHand",
            "mixamorig:LeftUpLeg", "mixamorig:LeftLeg", "mixamorig:LeftFoot",
            "mixamorig:RightUpLeg", "mixamorig:RightLeg", "mixamorig:RightFoot",
        ];

        if (!humanoidNames)
        {
            for (int index = 0; index < joints.Length; index++)
            {
                joints[index] = $"Widget{index + 1}";
            }
        }

        // Offsets are laid out in the order the JSON below refers to them: three vertices weighted fully to the
        // hips, a triangle's indices, and one identity inverse bind matrix per joint.
        const int positionOffset = 0;
        const int positionLength = 3 * 12;
        const int jointsOffset = positionOffset + positionLength;
        const int jointsLength = 3 * 4;
        const int weightsOffset = jointsOffset + jointsLength;
        const int weightsLength = 3 * 4;
        const int indicesOffset = weightsOffset + weightsLength;
        const int indicesLength = 3 * 4;
        const int bindOffset = indicesOffset + indicesLength;
        const int bindLength = 15 * 64;
        const int binaryLength = bindOffset + bindLength;

        byte[] binary = new byte[binaryLength];

        WriteVector3Array(binary, positionOffset,
        [
            new Vector3(0f, 0f, 0f),
            new Vector3(1f, 0f, 0f),
            new Vector3(0f, 1f, 0f),
        ]);

        for (int vertex = 0; vertex < 3; vertex++)
        {
            binary[jointsOffset + (vertex * 4)] = 0;
            binary[weightsOffset + (vertex * 4)] = 255;
        }

        WriteUInt32(binary, indicesOffset, 0);
        WriteUInt32(binary, indicesOffset + 4, 1);
        WriteUInt32(binary, indicesOffset + 8, 2);

        for (int joint = 0; joint < 15; joint++)
        {
            WriteIdentityMatrix(binary, bindOffset + (joint * 64));
        }

        StringBuilder nodes = new();
        nodes.Append("{ \"name\": \"Armature\", \"children\": [1, 16] },");
        nodes.Append($"{{ \"name\": \"{joints[0]}\", \"children\": [2, 10, 13], \"translation\": [0, 1, 0] }},");

        // One entry per remaining joint, in hierarchy order: spine and head first, then the arm chains, then the
        // legs. Joint i is node i + 1.
        int[][] children =
        [
            [2, 10, 13], [3, 4, 7], [], [5], [6], [], [8], [9], [], [11], [12], [], [14], [15], [],
        ];

        for (int joint = 1; joint < 15; joint++)
        {
            string kids = children[joint].Length == 0
                ? string.Empty
                : $", \"children\": [{string.Join(", ", children[joint])}]";

            nodes.Append($"{{ \"name\": \"{joints[joint]}\"{kids} }},");
        }

        nodes.Append("{ \"name\": \"Mesh\", \"mesh\": 0, \"skin\": 0 }");

        string json = $$"""
        {
          "asset": { "version": "2.0" },
          "scene": 0,
          "scenes": [ { "nodes": [0] } ],
          "nodes": [ {{nodes}} ],
          "meshes": [
            {
              "name": "Tri",
              "primitives": [
                { "attributes": { "POSITION": 0, "JOINTS_0": 1, "WEIGHTS_0": 2 }, "indices": 3 }
              ]
            }
          ],
          "skins": [
            {
              "name": "Rig",
              "skeleton": 1,
              "joints": [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15],
              "inverseBindMatrices": 4
            }
          ],
          "accessors": [
            { "bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3", "min": [0, 0, 0], "max": [1, 1, 0] },
            { "bufferView": 1, "componentType": 5121, "count": 3, "type": "VEC4" },
            { "bufferView": 2, "componentType": 5121, "normalized": true, "count": 3, "type": "VEC4" },
            { "bufferView": 3, "componentType": 5125, "count": 3, "type": "SCALAR" },
            { "bufferView": 4, "componentType": 5126, "count": 15, "type": "MAT4" }
          ],
          "bufferViews": [
            { "buffer": 0, "byteOffset": 0, "byteLength": 36 },
            { "buffer": 0, "byteOffset": 36, "byteLength": 12 },
            { "buffer": 0, "byteOffset": 48, "byteLength": 12 },
            { "buffer": 0, "byteOffset": 60, "byteLength": 12 },
            { "buffer": 0, "byteOffset": 72, "byteLength": 960 }
          ],
          "buffers": [ { "byteLength": 1032 } ]
        }
        """;

        return Glb(json, binary);
    }

    /// <summary>The smallest valid glTF: one unskinned triangle. Nothing here is a person.</summary>
    private static byte[] BuildNoSkinGlb()
    {
        const int binaryLength = 36 + 12;

        byte[] binary = new byte[binaryLength];

        WriteVector3Array(binary, 0,
        [
            new Vector3(0f, 0f, 0f),
            new Vector3(1f, 0f, 0f),
            new Vector3(0f, 1f, 0f),
        ]);

        WriteUInt32(binary, 36, 0);
        WriteUInt32(binary, 40, 1);
        WriteUInt32(binary, 44, 2);

        string json = """
        {
          "asset": { "version": "2.0" },
          "scene": 0,
          "scenes": [ { "nodes": [0] } ],
          "nodes": [ { "name": "Rock", "mesh": 0 } ],
          "meshes": [
            {
              "name": "Tri",
              "primitives": [ { "attributes": { "POSITION": 0 }, "indices": 1 } ]
            }
          ],
          "accessors": [
            { "bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3", "min": [0, 0, 0], "max": [1, 1, 0] },
            { "bufferView": 1, "componentType": 5125, "count": 3, "type": "SCALAR" }
          ],
          "bufferViews": [
            { "buffer": 0, "byteOffset": 0, "byteLength": 36 },
            { "buffer": 0, "byteOffset": 36, "byteLength": 12 }
          ],
          "buffers": [ { "byteLength": 48 } ]
        }
        """;

        return Glb(json, binary);
    }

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

        writer.Flush();

        return stream.ToArray();
    }

    private static void WriteVector3Array(byte[] target, int offset, Vector3[] values)
    {
        foreach (Vector3 value in values)
        {
            WriteFloat(target, offset, value.X);
            WriteFloat(target, offset + 4, value.Y);
            WriteFloat(target, offset + 8, value.Z);
            offset += 12;
        }
    }

    private static void WriteUInt32(byte[] target, int offset, uint value)
    {
        BitConverter.TryWriteBytes(target.AsSpan(offset, 4), value);

        if (!BitConverter.IsLittleEndian)
        {
            Array.Reverse(target, offset, 4);
        }
    }

    private static void WriteFloat(byte[] target, int offset, float value)
    {
        BitConverter.TryWriteBytes(target.AsSpan(offset, 4), value);

        if (!BitConverter.IsLittleEndian)
        {
            Array.Reverse(target, offset, 4);
        }
    }

    private static void WriteIdentityMatrix(byte[] target, int offset)
    {
        for (int row = 0; row < 4; row++)
        {
            for (int column = 0; column < 4; column++)
            {
                WriteFloat(target, offset + (((row * 4) + column) * 4), row == column ? 1f : 0f);
            }
        }
    }
}
