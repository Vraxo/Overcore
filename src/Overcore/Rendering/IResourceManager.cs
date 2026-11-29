using Overcore.Components;
using Overcore.Core;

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
    AudioClip GetAudioClip(string name);
}