using Overcore.Rendering;
using OpenTK.Graphics.OpenGL4;

namespace Overcore;

public class OpenTKTexture : IBakedEnvironmentMap
{
    private readonly OpenTKTexture? _diffuseIrradiance;
    private readonly OpenTKTexture? _specularPrefiltered;
    public int Handle { get; }
    public float MaxMipmapLevel { get; }
    public ITexture DiffuseIrradianceMap => _diffuseIrradiance ?? this;
    public ITexture SpecularPrefilteredMap => _specularPrefiltered ?? this;
    public float SpecularMaxLod => _specularPrefiltered?.MaxMipmapLevel ?? MaxMipmapLevel;
    private readonly TextureTarget _target;

    public OpenTKTexture(int handle, TextureTarget target = TextureTarget.Texture2D, float maxMipmapLevel = 0f,
        OpenTKTexture? diffuseIrradiance = null, OpenTKTexture? specularPrefiltered = null)
    {
        Handle = handle;
        _target = target;
        MaxMipmapLevel = Math.Max(0f, maxMipmapLevel);
        _diffuseIrradiance = diffuseIrradiance;
        _specularPrefiltered = specularPrefiltered;
    }

    public void Bind(TextureUnit unit = TextureUnit.Texture0)
    {
        GL.ActiveTexture(unit);
        GL.BindTexture(_target, Handle);
    }

    public object GetBackendHandle() => Handle;

    public void Dispose()
    {
        GL.DeleteTexture(Handle);
        _diffuseIrradiance?.Dispose();
        _specularPrefiltered?.Dispose();
    }
}
