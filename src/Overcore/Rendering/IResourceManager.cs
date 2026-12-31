using Overcore.Components;
using Overcore.Core;
using StbImageSharp;

namespace Overcore.Rendering;

public enum TextureColorSpace
{
    Srgb,
    Linear
}

public interface IResourceManager : IDisposable
{
    void LoadInitialAssets();
    Mesh GetMesh(string name);
    ITexture GetTexture(string name);

    /// <summary>Loads a texture in the requested sampling color space. Legacy backends may use their normal loader.</summary>
    ITexture GetTexture(string name, TextureColorSpace colorSpace) => GetTexture(name);

    /// <summary>Loads an encoded image payload, used for images embedded in glTF/GLB files.</summary>
    ITexture GetTexture(ReadOnlyMemory<byte> encodedImage, TextureColorSpace colorSpace) => GetTexture("White");
    Skybox GetSkybox(string name);

    /// <summary>
    /// Builds (and caches under <paramref name="name"/>) a skybox cubemap — with its baked lighting
    /// maps — from six already-decoded faces in skybox order. This is the door a procedural sky
    /// walks through to become image-based lighting. Backends that cannot upload a cubemap return
    /// null, which callers treat as "no environment".
    /// </summary>
    Skybox? GetSkybox(ImageResult[] faces, string name) => null;
    AudioClip GetAudioClip(string name);
}