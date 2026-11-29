namespace Overcore.Rendering;

/// <summary>A skybox texture and the static convolutions used by the PBR diffuse and specular IBL terms.</summary>
public interface IBakedEnvironmentMap : ITexture
{
    ITexture DiffuseIrradianceMap { get; }
    ITexture SpecularPrefilteredMap { get; }
    float SpecularMaxLod { get; }
}
