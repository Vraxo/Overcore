using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Shadows;
using Overcore.Rendering;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Overcore.Rendering.OpenTK;

internal static class OpenGLSceneRendererMaterialBinding
{
    internal static void ResolveMaterialTextures(Material material, IResourceManager? resourceManager)
    {
        if (resourceManager is null)
            return;

        if (material.TextureData is { Length: > 0 } baseColorData)
        {
            if (material.Texture is null)
                material.Texture = resourceManager.GetTexture(baseColorData, TextureColorSpace.Srgb);
        }
        else if (!string.IsNullOrWhiteSpace(material.TextureName))
        {
            material.Texture = resourceManager.GetTexture(material.TextureName);
        }

        if (material.MetallicRoughnessTextureData is { Length: > 0 } metallicRoughnessData)
        {
            if (material.MetallicRoughnessTexture is null)
                material.MetallicRoughnessTexture = resourceManager.GetTexture(metallicRoughnessData, TextureColorSpace.Linear);
        }
        else if (!string.IsNullOrWhiteSpace(material.MetallicRoughnessTextureName))
            material.MetallicRoughnessTexture = resourceManager.GetTexture(material.MetallicRoughnessTextureName, TextureColorSpace.Linear);

        if (material.NormalTextureData is { Length: > 0 } normalData)
        {
            if (material.NormalTexture is null)
                material.NormalTexture = resourceManager.GetTexture(normalData, TextureColorSpace.Linear);
        }
        else if (!string.IsNullOrWhiteSpace(material.NormalTextureName))
            material.NormalTexture = resourceManager.GetTexture(material.NormalTextureName, TextureColorSpace.Linear);

        if (material.OcclusionTextureData is { Length: > 0 } occlusionData)
        {
            if (material.OcclusionTexture is null)
                material.OcclusionTexture = resourceManager.GetTexture(occlusionData, TextureColorSpace.Linear);
        }
        else if (!string.IsNullOrWhiteSpace(material.OcclusionTextureName))
            material.OcclusionTexture = resourceManager.GetTexture(material.OcclusionTextureName, TextureColorSpace.Linear);

        if (material.EmissiveTextureData is { Length: > 0 } emissiveData)
        {
            if (material.EmissiveTexture is null)
                material.EmissiveTexture = resourceManager.GetTexture(emissiveData, TextureColorSpace.Srgb);
        }
        else if (!string.IsNullOrWhiteSpace(material.EmissiveTextureName))
            material.EmissiveTexture = resourceManager.GetTexture(material.EmissiveTextureName, TextureColorSpace.Srgb);
    }

    /// <param name="fallback">What a material without this texture samples; nothing bound reads as black.</param>
    internal static void BindMaterialTexture(ITexture? texture, TextureUnit unit, int fallback = 0)
    {
        if (texture is OpenTKTexture glTexture)
            glTexture.Bind(unit);
        else
        {
            GL.ActiveTexture(unit);
            GL.BindTexture(TextureTarget.Texture2D, fallback);
        }
    }
}
