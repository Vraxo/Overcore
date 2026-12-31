using Overcore.Components;
using Overcore.Core.Logging;
using Overcore.Rendering;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Pipeline;
using Overcore.Rendering.Shadows;
using System.Numerics;
using Veldrid;
namespace Overcore.Core;
// This class now acts as the Veldrid implementation of IRenderer
public partial class VeldridRenderer : IRenderer
{
    private readonly VeldridGraphicsManager _graphicsManager;
    private readonly GraphicsDevice _graphicsDevice;
    private SceneRenderer _sceneRenderer;
    private VeldridShadowRenderer _shadowRenderer;
    private SkyboxRenderer _skyboxRenderer;
    private ResolveRenderer _resolveRenderer;
    private FinalPassRenderer _finalPassRenderer;
    private GtaoRenderer _gtaoRenderer;
    private DofRenderer _dofRenderer;
    private BloomRenderer _bloomRenderer;
    private VeldridUIRenderer _uiRenderer;
    private readonly IResourceManager _resourceManager;

    // One-shot guard for the LUT shape warning: a bad LUT asset must not spam the log every frame.
    private bool _lutWarned;
    private Sampler _sampler;
    private readonly Snapshotter _snapshotter;
    private readonly VeldridRenderGraphExecutor _graphExecutor;
    private bool _snapshotRequested;
    private string _snapshotPath;

    // Framebuffers behind RenderTexture assets (§4.6), keyed by asset; recreated when a descriptor changes.
    private readonly Dictionary<RenderTexture, ExtraRenderTextureTarget> _extraRenderTextures = [];
    // A dedicated resolve renderer for 8-bit extra targets: the shared one's pipeline is built for the
    // main Final target's signature (half-float), which is exactly what Rgba16Float extras resolve with.
    private ResolveRenderer? _extraResolveRendererRgba8;

    // Bloom's blur ping-pongs between the pooled bloom target and a scratch of matching shape. That scratch was the
    // manager's, built at the window's half size; under a reduced render scale the scene side is smaller, so the
    // renderer keeps its own, rebuilt when the scene size changes — the OpenGL backend's SetRenderSize, in this
    // backend's idiom. At full scale the manager's is used and nothing is allocated.
    private Framebuffer? _bloomScratchFramebuffer;
    private TextureView? _bloomScratchView;
    private Veldrid.Texture? _bloomScratchTexture;
    private int _bloomScratchWidth;
    private int _bloomScratchHeight;
    public bool ShowGrid { get; set; }
    public bool ShowPhysicsColliders { get; set; }
    public VeldridRenderer(VeldridGraphicsManager graphicsManager, GraphicsDevice graphicsDevice, IResourceManager resourceManager)
    {
        _graphicsManager = graphicsManager;
        _graphicsDevice = graphicsDevice;
        _resourceManager = resourceManager;
        _snapshotter = new Snapshotter(_graphicsDevice);
        _graphExecutor = new VeldridRenderGraphExecutor(_graphicsDevice);
        CreateResources();
    }
    public void RequestSnapshot(string path)
    {
        _snapshotRequested = true;
        _snapshotPath = path;
    }
    public void ProcessSnapshot()
    {
        _snapshotter?.SaveCopiedData(_snapshotPath);
    }
    private void CreateResources()
    {
        ResourceFactory factory = _graphicsDevice.ResourceFactory;
        // Field order, not size: Veldrid walks the elements against the struct as laid out, so a missing element
        // shifts every one after it and the mesh draws with garbage vertex data.
        VertexLayoutDescription vertexLayout = new(
            new VertexElementDescription("Position", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3),
            new VertexElementDescription("Normal", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3),
            new VertexElementDescription("Color", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4),
            new VertexElementDescription("TexCoord", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2),
            new VertexElementDescription("TexCoord1", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2),
            new VertexElementDescription("BoneIndices", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4),
            new VertexElementDescription("BoneWeights", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4));
        _sampler = factory.CreateSampler(new SamplerDescription
        {
            AddressModeU = SamplerAddressMode.Wrap,
            AddressModeV = SamplerAddressMode.Wrap,
            AddressModeW = SamplerAddressMode.Wrap,
            Filter = SamplerFilter.Anisotropic,
            MaximumAnisotropy = 16,
            LodBias = 0,
            MinimumLod = 0,
            MaximumLod = uint.MaxValue
        });
        _sceneRenderer = new SceneRenderer(_graphicsDevice, vertexLayout);
        _shadowRenderer = new VeldridShadowRenderer(_graphicsDevice, vertexLayout,
            _sceneRenderer.TextureLayout, _sceneRenderer.MaterialLayout);
        _skyboxRenderer = new SkyboxRenderer(_graphicsDevice, _sampler, vertexLayout);
        _resolveRenderer = new ResolveRenderer(_graphicsDevice);
        _finalPassRenderer = new FinalPassRenderer(_graphicsDevice);
        _gtaoRenderer = new GtaoRenderer(_graphicsDevice);
        _dofRenderer = new DofRenderer(_graphicsDevice);
        _bloomRenderer = new BloomRenderer(_graphicsDevice);
        _uiRenderer = new VeldridUIRenderer(_graphicsDevice, _resourceManager);
        OnWindowResized();
    }
    private VeldridMeshRendererData GetOrCreateBackendData(MeshRenderer mr)
    {
        if (mr.BackendData is VeldridMeshRendererData data)
            return data;

        var newData = new VeldridMeshRendererData(_graphicsDevice, mr.Mesh);
        mr.BackendData = newData;
        return newData;
    }
    public void RenderFrame(Camera mainCamera, Skybox skybox, SceneFog? fog, IEnumerable<GameObject> gameObjects, IEnumerable<Light> lights, GameObject selectedObject, float windowWidth, float windowHeight, float exposure, SceneStorm? storm = null, ProceduralSky? proceduralSky = null)
    {
        // No authored cubemap? The procedural sky bakes its six faces once (cached by parameter hash) and
        // the cubemap upload bakes the IBL from them — the same fallback the OpenGL backend resolves.
        Skybox? effectiveSkybox = skybox;
        if (effectiveSkybox is null && proceduralSky is { Enabled: true })
        {
            effectiveSkybox = _resourceManager.GetSkybox(proceduralSky.BakeFaces(), proceduralSky.CacheName);
        }

        List<GameObject> sceneObjects = DrawList.WithDescendants(gameObjects);
        List<Light> frameLights = [.. lights];
        // The unfiltered originals: the main camera's layer filter below replaces frameLights, while
        // extra cameras (§4.6) filter from this list by their own layers.
        List<Light> allLights = frameLights;
        _uiRenderer.Prepare(sceneObjects, (int)windowWidth, (int)windowHeight);
        if (mainCamera is null)
        {
            CommandList uiOnly = _graphicsManager.CommandList;
            uiOnly.Begin();
            uiOnly.SetFramebuffer(_graphicsManager.SwapchainFramebuffer);
            uiOnly.SetViewport(0, new Viewport(0, 0, windowWidth, windowHeight, 0, 1));
            uiOnly.ClearColorTarget(0, RgbaFloat.Black);
            _uiRenderer.Render(uiOnly, sceneObjects, (int)windowWidth, (int)windowHeight);
            uiOnly.End();
            _graphicsDevice.SubmitCommands(uiOnly);
            return;
        }

        // The scene renders at RenderQuality.Scale and the composite stretches it back to the window, exactly as the
        // OpenGL driver does: every scene-space pass draws at the render size, and the swapchain — where the final
        // pass writes and the UI draws — stays the window's size (docs/adaptive-quality.md).
        (int renderWidth, int renderHeight) = RenderQuality.RenderSize((int)windowWidth, (int)windowHeight);
        float aspect = (float)renderWidth / Math.Max(1f, renderHeight);
        Matrix4x4 view = mainCamera.GetViewMatrix();
        Matrix4x4 projection = mainCamera.GetProjectionMatrix(aspect);

        // The same policy the OpenGL backend builds: one culler per frame, shared by the depth pass and the colour
        // pass, so the two backends drop exactly the same objects for exactly the same reasons.
        ViewCuller culler = ViewCuller.FromCamera(mainCamera, aspect);
        OcclusionGrid? occlusionGrid = mainCamera.OcclusionCulling ? OcclusionGrid.FromCamera(mainCamera, aspect) : null;

        // Mirrors the OpenGL backend: a light that reaches no layer this camera draws is dropped before its uniforms
        // are uploaded, and the shadow frame is built from the same list so the local-shadow light indices agree.
        frameLights = frameLights.Where(culler.ReachesDrawnLayers).ToList();

        ShadowFrame shadowFrame = ShadowFrame.Build(sceneObjects, mainCamera, aspect, lights: frameLights,
            viewCuller: culler);

        // The frame's uber settings (§4.5): the scene's Volume evaluated against this frame's exposure, or
        // today's constants when the scene has none. Grain time is a wall-clock stand-in — this driver has
        // no frame clock of its own and only the grain hash consumes the value.
        float grainTime = (Environment.TickCount64 / 1000f) % 3600f;
        UberSettings uber = VolumeStack.ResolveForScene(sceneObjects, exposure, grainTime);
        TextureView? lutView = null;
        if (uber.HasLut)
        {
            ITexture lut = _resourceManager.GetTexture(uber.LutTextureName!);
            if (lut is Overcore.Texture lutTex
                && lutTex.VeldridTexture.Height >= 2
                && lutTex.VeldridTexture.Width == lutTex.VeldridTexture.Height * lutTex.VeldridTexture.Height)
            {
                lutView = lutTex.VeldridTextureView;
                uber = uber with { LutSize = lutTex.VeldridTexture.Height };
            }
            else if (!_lutWarned)
            {
                _lutWarned = true;
                Logger.Warning($"[VeldridRenderer] Volume LUT '{uber.LutTextureName}' is not a strip LUT (width must equal height^2); ignoring it.");
            }
        }

        CommandList cl = _graphicsManager.CommandList;
        _graphExecutor.CommandList = cl;
        TextureView? shadowMap = null;
        TextureView? localShadowMap = null;

        // The §4.5 source chain, as locals the handlers rewire: bloom extracts from the GTAO output when
        // it ran, composite samples the DOF output when it ran — the graph's rewiring, mirrored here
        // because handlers own the concrete framebuffers.
        // Null until a handler resolves it: the pooled GTAO/DOF outputs when they ran, else the
        // imported resolved HDR (increment 4 adoption resolves these from graph handles).
        TextureView? bloomSourceView = null;
        TextureView? compositeSourceView = null;
        TextureView? bloomView = null;
        bool prepassDrawn = false;
        // Increment 4 adoption (prepass/GTAO/DOF): frameGraph is assigned after registration below
        // and read only during Execute, when handlers resolve pooled handles from it.
        FrameGraphResult? frameGraph = null;

        // The frame as a graph (docs/render-pipeline.md §1/§4.1), the same description the OpenGL backend
        // executes: handlers close over this frame's locals and call the same sub-renderers in the same
        // order. Target ownership stays with the graphics manager this step; handlers adopt pooled targets
        // pass by pass. There is no present pass here — composite already draws to the swapchain on this
        // backend, so RuntimeMode stays false and the graph's composite target is the swapchain.
        _graphExecutor.Register<ShadowDepthPassData>((pass, frame) =>
        {
            shadowMap = _shadowRenderer.Render(cl, shadowFrame, sceneObjects, GetOrCreateBackendData, _resourceManager);
            localShadowMap = _shadowRenderer.LocalShadowMapView;
        });
        _graphExecutor.Register<PrepassPassData>((pass, frame) =>
        {
            // Adopted (increment 4): the pooled prepass target (same attachment signature as the
            // manager's prepass framebuffer, so its pipelines bind unchanged).
            cl.SetFramebuffer(_graphExecutor.GetFramebuffer(frameGraph!.PrepassDepthNormal!.Value));
            cl.SetViewport(0, new Viewport(0, 0, renderWidth, renderHeight, 0, 1));
            cl.ClearColorTarget(0, new RgbaFloat(0.5f, 0.5f, 0.5f, 1f));
            cl.ClearDepthStencil(1f, 0);
            prepassDrawn = _sceneRenderer.RenderPrepass(cl, view, projection, sceneObjects, GetOrCreateBackendData, culler, occlusionGrid);
        });
        _graphExecutor.Register<ScenePassData>((pass, frame) =>
        {
            // Adopted (increment 4): the pooled MSAA target — identical signature to the manager's,
            // so the scene/skybox pipelines built for it bind unchanged.
            cl.SetFramebuffer(_graphExecutor.GetFramebuffer(frameGraph!.SceneHdrMsaa));
            cl.SetViewport(0, new Viewport(0, 0, renderWidth, renderHeight, 0, 1));
            cl.ClearColorTarget(0, RgbaFloat.Black);
            cl.ClearDepthStencil(1f, 0);
            if (effectiveSkybox is not null)
            {
                _skyboxRenderer.Render(cl, effectiveSkybox, view, projection);
            }

            _sceneRenderer.Render(cl, view, projection, sceneObjects, GetOrCreateBackendData, frameLights,
                mainCamera.Transform.WorldPosition, mainCamera.Transform.Forward, _resourceManager, _sampler, effectiveSkybox, fog,
                shadowFrame, shadowMap, localShadowMap, culler, occlusionGrid, storm, Time.ElapsedTime);
            if (selectedObject?.GetComponent<MeshRenderer>() is not null)
            {
                _sceneRenderer.RenderOutline(cl, view, projection, selectedObject, GetOrCreateBackendData(selectedObject.GetComponent<MeshRenderer>()));
            }
        });
        _graphExecutor.Register<ResolvePassData>((pass, frame) =>
        {
            // Adopted (increment 4): pooled resolve (signature-identical to the manager's Final
            // target, so the resolve pipeline binds unchanged).
            cl.SetFramebuffer(_graphExecutor.GetFramebuffer(frameGraph!.SceneHdr));
            cl.SetViewport(0, new Viewport(0, 0, renderWidth, renderHeight, 0, 1));
            _resolveRenderer.Render(cl, _graphExecutor.GetColorView(frameGraph.SceneHdrMsaa)!);
        });
        _graphExecutor.Register<GtaoPassData>((pass, frame) =>
        {
            if (prepassDrawn)
            {
                // Adopted (increment 4): pooled GTAO target and prepass views; the colour source is
                // the imported resolved HDR. Pooled views are non-null here (the prepass wrote them).
                RenderTargetHandle gtao = frameGraph!.GtaoOut!.Value;
                RenderTargetHandle prepass = frameGraph.PrepassDepthNormal!.Value;
                cl.SetFramebuffer(_graphExecutor.GetFramebuffer(gtao));
                cl.SetViewport(0, new Viewport(0, 0, renderWidth, renderHeight, 0, 1));
                _gtaoRenderer.Render(cl,
                    _graphExecutor.GetColorView(frameGraph.SceneHdr)!,
                    _graphExecutor.GetColorView(prepass)!,
                    _graphExecutor.GetDepthView(prepass)!,
                    view, projection, frame.Uber.AmbientOcclusion);
                bloomSourceView = _graphExecutor.GetColorView(gtao);
            }
        });
        _graphExecutor.Register<BloomPassData>((pass, frame) =>
        {
            bloomSourceView ??= _graphExecutor.GetColorView(frameGraph!.SceneHdr);
            // Half the *scene's* size, not the window's: the pooled bloom target is built from the graph's
            // descriptor, so a window-sized viewport here would draw into a corner of it.
            int bloomWidth = Math.Max(1, renderWidth / 2);
            int bloomHeight = Math.Max(1, renderHeight / 2);
            cl.SetViewport(0, new Viewport(0, 0, bloomWidth, bloomHeight, 0, 1));
            // Adopted (increment 4): brightpass+blur write the pooled bloom target (signature-
            // identical to the manager's Bloom target); the blur's temp is the manager's at full
            // scale and this renderer's own when the scene is scaled down.
            RenderTargetHandle bloom = frameGraph!.Bloom;
            Framebuffer bloomFramebuffer = _graphExecutor.GetFramebuffer(bloom);
            (Framebuffer scratchFramebuffer, TextureView scratchView) = BloomBlurScratch(bloomWidth, bloomHeight);
            cl.SetFramebuffer(bloomFramebuffer);
            _bloomRenderer.RenderBrightPass(cl, bloomSourceView!, frame.Uber.BloomThreshold);
            bloomView = _graphExecutor.GetColorView(bloom);
            cl.SetViewport(0, new Viewport(0, 0, bloomWidth, bloomHeight, 0, 1));
            _bloomRenderer.RenderBlur(cl, bloomView!, bloomFramebuffer, scratchView, scratchFramebuffer);
        });
        _graphExecutor.Register<DofPassData>((pass, frame) =>
        {
            if (prepassDrawn)
            {
                // Adopted (increment 4): pooled DOF target over the chain head (the bloom handler
                // above guarantees bloomSourceView is set by now); composite samples this next.
                RenderTargetHandle dof = frameGraph!.DofOut!.Value;
                RenderTargetHandle prepass = frameGraph.PrepassDepthNormal!.Value;
                cl.SetFramebuffer(_graphExecutor.GetFramebuffer(dof));
                cl.SetViewport(0, new Viewport(0, 0, renderWidth, renderHeight, 0, 1));
                _dofRenderer.Render(cl,
                    (bloomSourceView ?? _graphExecutor.GetColorView(frameGraph.SceneHdr))!,
                    _graphExecutor.GetDepthView(prepass)!,
                    projection, frame.Uber.FocusDistance, frame.Uber.Aperture);
                compositeSourceView = _graphExecutor.GetColorView(dof);
            }
        });
        _graphExecutor.Register<CompositePassData>((pass, frame) =>
        {
            cl.SetFramebuffer(_graphicsManager.SwapchainFramebuffer);
            cl.SetViewport(0, new Viewport(0, 0, windowWidth, windowHeight, 0, 1));
            // The composite samples the chain head: DOF output when it ran, else GTAO's, else the
            // resolved HDR. (This read _graphicsManager.FinalColorView unconditionally until
            // adoption, so the DOF output never reached the screen on this backend.)
            _finalPassRenderer.Render(cl,
                (compositeSourceView ?? bloomSourceView ?? _graphExecutor.GetColorView(frameGraph!.SceneHdr))!,
                frame.Uber, lutView);
            _finalPassRenderer.RenderBloom(cl, bloomView!, lutView);
        });
        _graphExecutor.Register<UiPassData>((pass, frame) =>
        {
            _uiRenderer.Render(cl, sceneObjects, (int)windowWidth, (int)windowHeight);
        });

        frameGraph = FrameGraph.Build(new FrameGraphOptions
        {
            Width = renderWidth,
            Height = renderHeight,
            // The composite is the swapchain, at the interface's size: one upscale here, and the UI pass after it
            // draws at the resolution the player is looking at.
            OutputWidth = (int)windowWidth,
            OutputHeight = (int)windowHeight,
            HasScene = true,
            RuntimeMode = false,
            MsaaSamples = 4,
            ShadowResolution = shadowFrame.Resolution,
            CascadeLayers = Math.Max(1, shadowFrame.Cascades.Count),
            EnableGtao = uber.AmbientOcclusion > 0f,
            EnableDof = uber.DepthOfField,
        });
        _graphExecutor.SetImportedTarget(frameGraph.Composite, _graphicsManager.SwapchainFramebuffer);
        // Increment 4 adoption complete here except the composite (imported above — it presents to
        // the swapchain): scene, resolve, prepass, GTAO, bloom and DOF draw into pooled targets;
        // only the bloom blur's temp stays manager-owned scratch. (The manager's MSAA/Final/Bloom
        // targets remain as the pipelines' signature donors from resize-time builds.)
        var context = new FrameContext
        {
            Width = (int)windowWidth,
            Height = (int)windowHeight,
            Objects = sceneObjects,
            Lights = frameLights,
            Camera = mainCamera,
            View = view,
            Projection = projection,
            Exposure = exposure,
            Uber = uber,
            RuntimeMode = false,
        };
        cl.Begin();

        // Extra target-bound cameras render before the main camera (§4.6): every enabled camera naming a
        // RenderTexture (other than the main camera, whose TargetTexture is ignored) renders the scene
        // into its target, graph-less, on this command list. Script instances are drawn by every camera
        // pass and cleared once, after the main graph executes below.
        foreach (GameObject gameObject in sceneObjects)
        {
            if (gameObject.GetComponent<Camera>() is not { } extraCamera
                || !extraCamera.Enabled
                || !gameObject.ActiveInHierarchy
                || ReferenceEquals(extraCamera, mainCamera)
                || extraCamera.TargetTexture is not { } targetTexture)
            {
                continue;
            }

            RenderExtraCamera(cl, extraCamera, targetTexture, sceneObjects, allLights, effectiveSkybox, fog, storm, Time.ElapsedTime);
        }

        frameGraph.Graph.Execute(_graphExecutor, context);
        Graphics.ClearPending();
        if (_snapshotRequested && _snapshotter is not null)
        {
            _snapshotter.RecordCopyCommand(cl, _graphicsManager.FinalColorTarget);
            _snapshotRequested = false;
        }
        cl.End();
        _graphicsDevice.SubmitCommands(cl);
    }

    /// <summary>
    /// The blur's second target: the manager's own at full scale, otherwise a scratch built at the scene's half size
    /// and rebuilt when that size changes. Format and sample count match the manager's so the blur pipeline — built
    /// for its attachments — binds unchanged.
    /// </summary>
    private (Framebuffer Framebuffer, TextureView View) BloomBlurScratch(int width, int height)
    {
        if (width == (int)_graphicsManager.BloomTempColorTarget.Width
            && height == (int)_graphicsManager.BloomTempColorTarget.Height)
        {
            return (_graphicsManager.BloomTempFramebuffer, _graphicsManager.BloomTempColorView);
        }

        if (_bloomScratchFramebuffer is not null && width == _bloomScratchWidth && height == _bloomScratchHeight)
        {
            return (_bloomScratchFramebuffer, _bloomScratchView!);
        }

        _bloomScratchView?.Dispose();
        _bloomScratchFramebuffer?.Dispose();
        _bloomScratchTexture?.Dispose();

        _bloomScratchTexture = _graphicsDevice.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            (uint)width, (uint)height, 1, 1, PixelFormat.R16_G16_B16_A16_Float,
            TextureUsage.RenderTarget | TextureUsage.Sampled));
        _bloomScratchView = _graphicsDevice.ResourceFactory.CreateTextureView(_bloomScratchTexture);
        _bloomScratchFramebuffer = _graphicsDevice.ResourceFactory.CreateFramebuffer(
            new FramebufferDescription(null, _bloomScratchTexture));
        _bloomScratchWidth = width;
        _bloomScratchHeight = height;
        return (_bloomScratchFramebuffer, _bloomScratchView);
    }

    /// <summary>Renders one target-bound extra camera into its <see cref="RenderTexture"/> (§4.6): no graph,
    /// no post — the scene pass only, on the frame's command list before the main graph executes. The drawable
    /// clones the main MSAA target's shapes at the asset's size, so the scene/skybox pipelines built for the
    /// main target stay valid (Veldrid pipelines match framebuffers by attachment formats + sample count, not
    /// identity) and no SetFramebuffer pipeline rebuild is needed. Extra cameras render before the main
    /// camera (the main camera's TargetTexture is ignored; camera stacking is out of scope).</summary>
    private void RenderExtraCamera(
        CommandList cl,
        Camera camera,
        RenderTexture texture,
        List<GameObject> sceneObjects,
        List<Light> allLights,
        Skybox? skybox,
        SceneFog? fog,
        SceneStorm? storm = null,
        float stormTime = 0f)
    {
        ExtraRenderTextureTarget target = GetOrCreateExtraRenderTextureTarget(texture);
        float aspect = (float)texture.Width / Math.Max(1f, texture.Height);
        Matrix4x4 view = camera.GetViewMatrix();
        Matrix4x4 projection = camera.GetProjectionMatrix(aspect);
        ViewCuller culler = ViewCuller.FromCamera(camera, aspect);
        OcclusionGrid? occlusionGrid = camera.OcclusionCulling ? OcclusionGrid.FromCamera(camera, aspect) : null;
        List<Light> extraLights = allLights.Where(culler.ReachesDrawnLayers).ToList();
        ShadowFrame shadowFrame = ShadowFrame.Build(sceneObjects, camera, aspect, lights: extraLights, viewCuller: culler);

        // The extra camera renders its own shadow maps into the shared shadow targets; the main graph's
        // shadow pass re-renders its own afterwards (its handlers run after this loop), so overwriting
        // the maps here is safe within the frame.
        TextureView? shadowMap = _shadowRenderer.Render(cl, shadowFrame, sceneObjects, GetOrCreateBackendData, _resourceManager);
        TextureView? localShadowMap = _shadowRenderer.LocalShadowMapView;

        cl.SetFramebuffer(target.DrawableFramebuffer);
        cl.SetViewport(0, new Viewport(0, 0, texture.Width, texture.Height, 0, 1));
        cl.ClearColorTarget(0, RgbaFloat.Black);
        cl.ClearDepthStencil(1f, 0);
        if (skybox is not null)
        {
            _skyboxRenderer.Render(cl, skybox, view, projection);
        }

        _sceneRenderer.Render(cl, view, projection, sceneObjects, GetOrCreateBackendData, extraLights,
            camera.Transform.WorldPosition, camera.Transform.Forward, _resourceManager, _sampler, skybox, fog,
            shadowFrame, shadowMap, localShadowMap, culler, occlusionGrid, storm, stormTime);

        cl.SetFramebuffer(target.ResolvedFramebuffer);
        cl.SetViewport(0, new Viewport(0, 0, texture.Width, texture.Height, 0, 1));
        target.ResolveRenderer.Render(cl, target.MsaaColorView);

        texture.SetBackendHandle(target.Wrapper);
    }

    /// <summary>Returns the driver's textures/framebuffers for <paramref name="texture"/>, recreating them
    /// when the asset's descriptor changes (size, formats, samples — the same equality the graph pools by).</summary>
    private ExtraRenderTextureTarget GetOrCreateExtraRenderTextureTarget(RenderTexture texture)
    {
        RenderTargetDescriptor descriptor = texture.Descriptor;
        if (_extraRenderTextures.TryGetValue(texture, out ExtraRenderTextureTarget? existing)
            && existing.Descriptor == descriptor)
        {
            return existing;
        }

        existing?.Dispose();
        var target = new ExtraRenderTextureTarget(
            _graphicsDevice, _graphicsManager.MsaaFramebuffer, descriptor, _resolveRenderer, GetExtraResolveRendererRgba8);
        _extraRenderTextures[texture] = target;
        return target;
    }

    /// <summary>The shared resolve renderer resolves into the main Final target's signature — half-float,
    /// single-sampled, no depth — which is exactly an Rgba16Float extra's resolved shape, so those extras
    /// reuse it untouched. 8-bit extras get a dedicated renderer whose pipeline is built once (for the first
    /// 8-bit resolved framebuffer) and then stays valid for every same-signature framebuffer.</summary>
    private ResolveRenderer GetExtraResolveRendererRgba8(Framebuffer resolvedFramebuffer)
    {
        if (_extraResolveRendererRgba8 is null)
        {
            _extraResolveRendererRgba8 = new ResolveRenderer(_graphicsDevice);
            _extraResolveRendererRgba8.SetFramebuffer(resolvedFramebuffer);
        }

        return _extraResolveRendererRgba8;
    }

    /// <summary>The Veldrid textures/framebuffers behind one <see cref="RenderTexture"/> asset: a drawable
    /// cloned from the main MSAA target's shapes, the resolved texture scripts sample (wrapped and published
    /// on the asset), and the framebuffer wrapping the resolved texture for the resolve pass.</summary>
    private sealed class ExtraRenderTextureTarget : IDisposable
    {
        private readonly Veldrid.Texture _drawableColor;
        private readonly Veldrid.Texture _drawableDepth;

        public ExtraRenderTextureTarget(
            GraphicsDevice graphicsDevice,
            Framebuffer mainMsaaFramebuffer,
            RenderTargetDescriptor descriptor,
            ResolveRenderer rgba16ResolveRenderer,
            Func<Framebuffer, ResolveRenderer> rgba8ResolveRendererFactory)
        {
            Descriptor = descriptor;
            ResourceFactory factory = graphicsDevice.ResourceFactory;

            // Clone the main MSAA target's signature so the scene/skybox pipelines built for it bind here
            // unchanged (pipelines match framebuffers by attachment formats + sample count, not identity).
            Veldrid.Texture mainColor = mainMsaaFramebuffer.ColorTargets[0].Target;
            Veldrid.Texture mainDepth = mainMsaaFramebuffer.DepthTarget?.Target
                ?? throw new InvalidOperationException("The main MSAA target has no depth attachment; extra cameras need one to clone.");

            _drawableColor = factory.CreateTexture(TextureDescription.Texture2D(
                (uint)descriptor.Width, (uint)descriptor.Height, 1, 1,
                mainColor.Format, TextureUsage.RenderTarget | TextureUsage.Sampled,
                sampleCount: mainColor.SampleCount));
            _drawableDepth = factory.CreateTexture(TextureDescription.Texture2D(
                (uint)descriptor.Width, (uint)descriptor.Height, 1, 1,
                mainDepth.Format, TextureUsage.DepthStencil,
                sampleCount: mainDepth.SampleCount));
            DrawableFramebuffer = factory.CreateFramebuffer(new FramebufferDescription(_drawableDepth, _drawableColor));
            MsaaColorView = factory.CreateTextureView(_drawableColor);

            // The resolved texture honours the asset's colour format (the drawable always clones the main
            // HDR shape; only the resolve output is converted).
            PixelFormat resolvedFormat = descriptor.Color == TargetColorFormat.Rgba16Float
                ? mainColor.Format
                : PixelFormat.R8_G8_B8_A8_UNorm;
            Veldrid.Texture resolvedColor = factory.CreateTexture(TextureDescription.Texture2D(
                (uint)descriptor.Width, (uint)descriptor.Height, 1, 1,
                resolvedFormat, TextureUsage.RenderTarget | TextureUsage.Sampled));
            TextureView resolvedView = factory.CreateTextureView(resolvedColor);
            ResolvedFramebuffer = factory.CreateFramebuffer(new FramebufferDescription(null, resolvedColor));
            Wrapper = new Overcore.Texture(resolvedColor, resolvedView);
            ResolveRenderer = descriptor.Color == TargetColorFormat.Rgba16Float
                ? rgba16ResolveRenderer
                : rgba8ResolveRendererFactory(ResolvedFramebuffer);
        }

        public RenderTargetDescriptor Descriptor { get; }
        public Framebuffer DrawableFramebuffer { get; }
        public Framebuffer ResolvedFramebuffer { get; }
        public TextureView MsaaColorView { get; }
        public Overcore.Texture Wrapper { get; }
        public ResolveRenderer ResolveRenderer { get; }

        public void Dispose()
        {
            DrawableFramebuffer.Dispose();
            MsaaColorView.Dispose();
            _drawableColor.Dispose();
            _drawableDepth.Dispose();
            ResolvedFramebuffer.Dispose();
            Wrapper.Dispose(); // owns the resolved texture + view
        }
    }

    public void OnWindowResized()
    {
        _graphicsManager.Resize((int)_graphicsManager.SwapchainFramebuffer.Width, (int)_graphicsManager.SwapchainFramebuffer.Height);
        _sceneRenderer.SetFramebuffer(_graphicsManager.MsaaFramebuffer);
        _skyboxRenderer.SetFramebuffer(_graphicsManager.MsaaFramebuffer);
        _resolveRenderer.SetFramebuffer(_graphicsManager.FinalFramebuffer);
        _finalPassRenderer.SetFramebuffer(_graphicsManager.SwapchainFramebuffer);
        _uiRenderer.SetFramebuffer(_graphicsManager.SwapchainFramebuffer);
        _bloomRenderer.OnWindowResized(_graphicsManager.BloomFramebuffer, _graphicsManager.BloomTempFramebuffer);
    }
    public void Dispose()
    {
        foreach (ExtraRenderTextureTarget target in _extraRenderTextures.Values)
        {
            target.Dispose();
        }

        _extraRenderTextures.Clear();
        _extraResolveRendererRgba8?.Dispose();
        _bloomScratchView?.Dispose();
        _bloomScratchFramebuffer?.Dispose();
        _bloomScratchTexture?.Dispose();
        _shadowRenderer.Dispose();
        _sceneRenderer.Dispose();
        _skyboxRenderer.Dispose();
        _resolveRenderer.Dispose();
        _finalPassRenderer.Dispose();
        _bloomRenderer.Dispose();
        _uiRenderer.Dispose();
        _graphExecutor.Dispose();
        _sampler.Dispose();
        _snapshotter.Dispose();
        _graphicsManager.Dispose();
    }
}