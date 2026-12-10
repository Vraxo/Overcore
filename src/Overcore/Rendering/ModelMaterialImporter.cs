using Overcore.Core;
using SharpGLTF.Schema2;
using System.Linq;
using System.Numerics;

using Material = Overcore.Core.Material;

namespace Overcore.Rendering;

/// <summary>
/// Imports glTF material channels, textures, embedded images, and texture transforms into engine materials.
/// </summary>
internal static class ModelMaterialImporter
{
    /// <summary>Builds the ordered material table for a glTF mesh, retaining one slot per primitive.</summary>
    internal static List<Material> ImportMaterials(SharpGLTF.Schema2.Mesh gltfMesh, ImportedModel result) =>
        gltfMesh.Primitives.Select((primitive, index) => ImportMaterial(primitive, result, gltfMesh.Name, index)).ToList();

    /// <summary>Imports one primitive's glTF PBR material, or the engine's white default when it has none.</summary>
    internal static Material ImportMaterial(MeshPrimitive primitive, ImportedModel result, string meshName, int primitiveIndex)
    {
        Material material = new(null, "White");
        if (primitive.Material is null)
            return material;

        MaterialChannel? baseColor = primitive.Material.FindChannel("BaseColor")
            ?? primitive.Material.FindChannel("Diffuse");
        MaterialChannel? metallicRoughness = primitive.Material.FindChannel("MetallicRoughness");
        material.BaseColorFactor = baseColor?.Color ?? Vector4.One;
        material.MetallicFactor = metallicRoughness?.GetFactor("MetallicFactor") ?? 1f;
        material.RoughnessFactor = metallicRoughness?.GetFactor("RoughnessFactor") ?? 1f;
        material.DoubleSided = primitive.Material.GetType().GetProperty("DoubleSided")?.GetValue(primitive.Material) is true;

        // Parse schema enum names without binding this API to one SharpGLTF enum namespace/version.
        object? alphaModeValue = primitive.Material.GetType().GetProperty("Alpha")?.GetValue(primitive.Material)
            ?? primitive.Material.GetType().GetProperty("AlphaMode")?.GetValue(primitive.Material);
        if (Enum.TryParse(alphaModeValue?.ToString(), ignoreCase: true, out MaterialAlphaMode alphaMode))
        {
            material.AlphaMode = alphaMode;
            if (alphaMode == MaterialAlphaMode.Mask
                && primitive.Material.GetType().GetProperty("AlphaCutoff")?.GetValue(primitive.Material) is { } cutoffValue
                && float.TryParse(Convert.ToString(cutoffValue, System.Globalization.CultureInfo.InvariantCulture),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out float cutoff))
            {
                material.AlphaCutoff = cutoff;
            }
        }

        material.TextureName = GetTextureName(baseColor?.Texture, material.TextureName);
        material.TextureData = ReadEmbeddedImage(baseColor?.Texture);
        material.TextureCoordinate = GetTextureCoordinate(baseColor);

        ApplyTextureTransform(baseColor,
            (scale, offset, rotation) =>
            {
                material.TextureTiling = scale;
                material.TextureOffset = offset;
                material.TextureRotation = rotation;
            });

        MaterialChannel? normal = primitive.Material.FindChannel("Normal");
        MaterialChannel? occlusion = primitive.Material.FindChannel("Occlusion");
        MaterialChannel? emissive = primitive.Material.FindChannel("Emissive");
        material.MetallicRoughnessTextureCoordinate = GetTextureCoordinate(metallicRoughness);
        material.NormalTextureCoordinate = GetTextureCoordinate(normal);
        material.OcclusionTextureCoordinate = GetTextureCoordinate(occlusion);
        material.EmissiveTextureCoordinate = GetTextureCoordinate(emissive);
        WarnForUnsupportedTextureCoordinates(result, meshName, primitiveIndex, primitive.Material.Name, new[]
        {
            ("base color", material.TextureCoordinate),
            ("metallic-roughness", material.MetallicRoughnessTextureCoordinate),
            ("normal", material.NormalTextureCoordinate),
            ("occlusion", material.OcclusionTextureCoordinate),
            ("emissive", material.EmissiveTextureCoordinate)
        });
        ApplyTextureTransform(metallicRoughness, (scale, offset, rotation) =>
        {
            material.MetallicRoughnessTextureTiling = scale;
            material.MetallicRoughnessTextureOffset = offset;
            material.MetallicRoughnessTextureRotation = rotation;
        });
        ApplyTextureTransform(normal, (scale, offset, rotation) =>
        {
            material.NormalTextureTiling = scale;
            material.NormalTextureOffset = offset;
            material.NormalTextureRotation = rotation;
        });
        ApplyTextureTransform(occlusion, (scale, offset, rotation) =>
        {
            material.OcclusionTextureTiling = scale;
            material.OcclusionTextureOffset = offset;
            material.OcclusionTextureRotation = rotation;
        });
        ApplyTextureTransform(emissive, (scale, offset, rotation) =>
        {
            material.EmissiveTextureTiling = scale;
            material.EmissiveTextureOffset = offset;
            material.EmissiveTextureRotation = rotation;
        });

        material.MetallicRoughnessTextureName = GetTextureName(metallicRoughness?.Texture, string.Empty);
        material.NormalTextureName = GetTextureName(normal?.Texture, string.Empty);
        material.OcclusionTextureName = GetTextureName(occlusion?.Texture, string.Empty);
        material.EmissiveTextureName = GetTextureName(emissive?.Texture, string.Empty);
        material.MetallicRoughnessTextureData = ReadEmbeddedImage(metallicRoughness?.Texture);
        material.NormalTextureData = ReadEmbeddedImage(normal?.Texture);
        material.OcclusionTextureData = ReadEmbeddedImage(occlusion?.Texture);
        material.EmissiveTextureData = ReadEmbeddedImage(emissive?.Texture);
        material.NormalScale = normal?.GetFactor("NormalScale") ?? 1f;
        material.OcclusionStrength = occlusion?.GetFactor("OcclusionStrength") ?? 1f;
        if (emissive is not null)
        {
            Vector4 emissiveFactor = emissive.Value.Color;
            material.EmissiveColor = new Vector3(emissiveFactor.X, emissiveFactor.Y, emissiveFactor.Z);
            material.EmissiveStrength = emissive.Value.GetFactor("EmissiveStrength");
        }

        return material;
    }

    private static string GetTextureName(SharpGLTF.Schema2.Texture? texture, string fallback)
    {
        string? sourcePath = texture?.PrimaryImage?.Content.SourcePath;
        if (!string.IsNullOrWhiteSpace(sourcePath)
            && !sourcePath.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
            && File.Exists(sourcePath))
        {
            return sourcePath;
        }

        string? textureName = texture?.Name;
        return !string.IsNullOrWhiteSpace(textureName) ? textureName : fallback;
    }

    private static byte[]? ReadEmbeddedImage(SharpGLTF.Schema2.Texture? texture)
    {
        SharpGLTF.Schema2.Image? image = texture?.PrimaryImage;
        if (image is null)
            return null;

        SharpGLTF.Memory.MemoryImage content = image.Content;
        if (!content.IsValid || (!content.IsPng && !content.IsJpg))
            return null;

        string sourcePath = content.SourcePath ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(sourcePath)
            && !sourcePath.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return content.Content.ToArray();
    }

    private static void WarnForUnsupportedTextureCoordinates(
        ImportedModel result,
        string meshName,
        int primitiveIndex,
        string? materialName,
        IEnumerable<(string Channel, int Coordinate)> coordinates)
    {
        foreach ((string channel, int coordinate) in coordinates.Where(item => item.Coordinate > 1).Distinct())
        {
            string material = string.IsNullOrWhiteSpace(materialName) ? string.Empty : $" material '{materialName}'";
            result.Warnings.Add(
                $"Mesh '{meshName}' primitive {primitiveIndex}{material} selects TEXCOORD_{coordinate} for its {channel} map, " +
                "but this renderer supports only TEXCOORD_0 and TEXCOORD_1; the map will use TEXCOORD_0.");
        }
    }

    private static int GetTextureCoordinate(MaterialChannel? channel)
    {
        if (channel is null)
            return 0;

        MaterialChannel value = channel.Value;
        int? textureCoordinateOverride = value.TextureTransform?.TextureCoordinateOverride;
        return textureCoordinateOverride ?? value.TextureCoordinate;
    }

    private static void ApplyTextureTransform(MaterialChannel? channel, Action<Vector2, Vector2, float> apply)
    {
        if (channel?.TextureTransform is { } transform)
            apply(transform.Scale, transform.Offset, transform.Rotation);
    }
}
