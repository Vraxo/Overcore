using Overcore.Rendering;
using Veldrid;

namespace Overcore;

public class Texture : IBakedEnvironmentMap
{
    private readonly Texture? _diffuseIrradiance;
    private readonly Texture? _specularPrefiltered;
    public Veldrid.Texture VeldridTexture { get; }
    public TextureView VeldridTextureView { get; }
    public ITexture DiffuseIrradianceMap => _diffuseIrradiance ?? this;
    public ITexture SpecularPrefilteredMap => _specularPrefiltered ?? this;
    public float SpecularMaxLod => _specularPrefiltered is null ? Math.Max(0f, VeldridTexture.MipLevels - 1f) : Math.Max(0f, _specularPrefiltered.VeldridTexture.MipLevels - 1f);

    public Texture(Veldrid.Texture texture, TextureView textureView, Texture? diffuseIrradiance = null, Texture? specularPrefiltered = null)
    {
        VeldridTexture = texture;
        VeldridTextureView = textureView;
        _diffuseIrradiance = diffuseIrradiance;
        _specularPrefiltered = specularPrefiltered;
    }

    public void Dispose()
    {
        VeldridTextureView.Dispose();
        VeldridTexture.Dispose();
        _diffuseIrradiance?.Dispose();
        _specularPrefiltered?.Dispose();
    }

    public object GetBackendHandle() => this;
}