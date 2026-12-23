using Overcore.Rendering;
using OpenTK.Graphics.OpenGL4;

namespace Overcore;

public class OpenTKTexture : IBakedEnvironmentMap
{
    private readonly OpenTKTexture? _diffuseIrradiance;
    private readonly OpenTKTexture? _specularPrefiltered;
    public int Handle { get; }
    public float MaxMipmapLevel { get; }

    /// <summary>Pixel width when the creating manager knew it (0 = unknown: cubemaps, the white fallback).
    /// The Volume LUT strip check reads this; ordinary sampling does not need it.</summary>
    public int Width { get; }

    /// <summary>Pixel height when known (0 = unknown — see <see cref="Width"/>).</summary>
    public int Height { get; }
    public ITexture DiffuseIrradianceMap => _diffuseIrradiance ?? this;
    public ITexture SpecularPrefilteredMap => _specularPrefiltered ?? this;
    public float SpecularMaxLod => _specularPrefiltered?.MaxMipmapLevel ?? MaxMipmapLevel;
    private readonly TextureTarget _target;

    public OpenTKTexture(int handle, TextureTarget target = TextureTarget.Texture2D, float maxMipmapLevel = 0f,
        OpenTKTexture? diffuseIrradiance = null, OpenTKTexture? specularPrefiltered = null,
        int width = 0, int height = 0)
    {
        Handle = handle;
        _target = target;
        Width = Math.Max(0, width);
        Height = Math.Max(0, height);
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
