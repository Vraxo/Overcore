using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Shadows;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Veldrid;
using Veldrid.SPIRV;

namespace Overcore;

public partial class SceneRenderer : IDisposable
{
    private static Texture CreateFallbackEnvironment(GraphicsDevice gd)
    {
        Veldrid.Texture cube = gd.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            1, 1, 1, 6, PixelFormat.R8_G8_B8_A8_UNorm_SRgb, TextureUsage.Cubemap | TextureUsage.Sampled));
        byte[] white = [255, 255, 255, 255];
        for (uint face = 0; face < 6; face++)
            gd.UpdateTexture(cube, white, 0, 0, 0, 1, 1, 1, 0, face);
        TextureView view = gd.ResourceFactory.CreateTextureView(new TextureViewDescription(cube));
        return new Texture(cube, view);
    }

    private void EnsureEnvironment(ITexture? localEnvironment, ITexture? secondaryEnvironment,
        ITexture? globalEnvironment, Sampler sampler)
    {
        Texture globalTexture = globalEnvironment?.GetBackendHandle() as Texture ?? _fallbackEnvironment;
        Texture localTexture = localEnvironment?.GetBackendHandle() as Texture ?? globalTexture;
        Texture secondaryTexture = secondaryEnvironment?.GetBackendHandle() as Texture ?? localTexture;
        IBakedEnvironmentMap localBaked = localTexture;
        IBakedEnvironmentMap secondaryBaked = secondaryTexture;
        IBakedEnvironmentMap globalBaked = globalTexture;
        Texture localIrradiance = localBaked.DiffuseIrradianceMap.GetBackendHandle() as Texture ?? localTexture;
        Texture localPrefiltered = localBaked.SpecularPrefilteredMap.GetBackendHandle() as Texture ?? localTexture;
        Texture secondaryIrradiance = secondaryBaked.DiffuseIrradianceMap.GetBackendHandle() as Texture ?? secondaryTexture;
        Texture secondaryPrefiltered = secondaryBaked.SpecularPrefilteredMap.GetBackendHandle() as Texture ?? secondaryTexture;
        Texture globalIrradiance = globalBaked.DiffuseIrradianceMap.GetBackendHandle() as Texture ?? globalTexture;
        Texture globalPrefiltered = globalBaked.SpecularPrefilteredMap.GetBackendHandle() as Texture ?? globalTexture;
        object localHandle = localTexture.GetBackendHandle();
        object secondaryHandle = secondaryTexture.GetBackendHandle();
        object globalHandle = globalTexture.GetBackendHandle();
        (object Local, object Secondary, object Global) key = (localHandle, secondaryHandle, globalHandle);
        if (!_environmentSets.TryGetValue(key, out ResourceSet? environmentSet))
        {
            environmentSet = _graphicsDevice.ResourceFactory.CreateResourceSet(new ResourceSetDescription(
                _environmentLayout,
                localIrradiance.VeldridTextureView, sampler,
                localPrefiltered.VeldridTextureView, sampler,
                _brdfLutView, sampler,
                secondaryIrradiance.VeldridTextureView, sampler,
                secondaryPrefiltered.VeldridTextureView, sampler,
                globalIrradiance.VeldridTextureView, sampler,
                globalPrefiltered.VeldridTextureView, sampler));
            _environmentSets.Add(key, environmentSet);
        }
        _environmentSet = environmentSet;
    }

    private static EnvironmentProbeBinding GetEnvironmentBinding(IEnumerable<GameObject> scene, Vector3 worldPosition,
        ITexture? globalEnvironment, IResourceManager resources) =>
        ReflectionProbe.Resolve(scene, worldPosition, globalEnvironment, resources);

    private void EnsureShadowSet(TextureView? shadowView, TextureView? localShadowView)
    {
        TextureView view = shadowView ?? _fallbackShadowView;
        TextureView localView = localShadowView ?? _fallbackLocalShadowView;
        if (_shadowSet is null || !ReferenceEquals(view, _shadowHandle) || !ReferenceEquals(localView, _localShadowHandle))
        {
            _shadowSet?.Dispose();
            _shadowSet = _graphicsDevice.ResourceFactory.CreateResourceSet(
                new ResourceSetDescription(_shadowLayout, view, _shadowSampler, localView, _shadowSampler));
            _shadowHandle = view;
            _localShadowHandle = localView;
        }
    }
}
