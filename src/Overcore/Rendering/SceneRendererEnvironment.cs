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

internal sealed class SceneRendererEnvironment
{
    private readonly SceneRenderer _renderer;
    internal SceneRendererEnvironment(SceneRenderer renderer) { _renderer = renderer; }

    internal static Texture CreateFallbackEnvironment(GraphicsDevice gd)
    {
        Veldrid.Texture cube = gd.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            1, 1, 1, 6, PixelFormat.R8_G8_B8_A8_UNorm_SRgb, TextureUsage.Cubemap | TextureUsage.Sampled));
        byte[] white = [255, 255, 255, 255];
        for (uint face = 0; face < 6; face++)
            gd.UpdateTexture(cube, white, 0, 0, 0, 1, 1, 1, 0, face);
        TextureView view = gd.ResourceFactory.CreateTextureView(new TextureViewDescription(cube));
        return new Texture(cube, view);
    }

    internal void EnsureEnvironment(ITexture? localEnvironment, ITexture? secondaryEnvironment,
        ITexture? globalEnvironment, Sampler sampler)
    {
        Texture globalTexture = globalEnvironment?.GetBackendHandle() as Texture ?? _renderer._fallbackEnvironment;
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
        if (!_renderer._environmentSets.TryGetValue(key, out ResourceSet? environmentSet))
        {
            environmentSet = _renderer._graphicsDevice.ResourceFactory.CreateResourceSet(new ResourceSetDescription(
                _renderer._environmentLayout,
                localIrradiance.VeldridTextureView, sampler,
                localPrefiltered.VeldridTextureView, sampler,
                _renderer._brdfLutView, sampler,
                secondaryIrradiance.VeldridTextureView, sampler,
                secondaryPrefiltered.VeldridTextureView, sampler,
                globalIrradiance.VeldridTextureView, sampler,
                globalPrefiltered.VeldridTextureView, sampler));
            _renderer._environmentSets.Add(key, environmentSet);
        }
        _renderer._environmentSet = environmentSet;
    }

    internal static EnvironmentProbeBinding GetEnvironmentBinding(IEnumerable<GameObject> scene, Vector3 worldPosition,
        ITexture? globalEnvironment, IResourceManager resources) =>
        ReflectionProbe.Resolve(scene, worldPosition, globalEnvironment, resources);

    internal void EnsureShadowSet(TextureView? shadowView, TextureView? localShadowView)
    {
        TextureView view = shadowView ?? _renderer._fallbackShadowView;
        TextureView localView = localShadowView ?? _renderer._fallbackLocalShadowView;
        if (_renderer._shadowSet is null || !ReferenceEquals(view, _renderer._shadowHandle) || !ReferenceEquals(localView, _renderer._localShadowHandle))
        {
            _renderer._shadowSet?.Dispose();
            _renderer._shadowSet = _renderer._graphicsDevice.ResourceFactory.CreateResourceSet(
                new ResourceSetDescription(_renderer._shadowLayout, view, _renderer._shadowSampler, localView, _renderer._shadowSampler));
            _renderer._shadowHandle = view;
            _renderer._localShadowHandle = localView;
        }
    }
}
