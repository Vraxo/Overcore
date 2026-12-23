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
    private readonly GtaoRenderer _gtaoRenderer;
    private readonly DofRenderer _dofRenderer;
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
    public void RenderFrame(Camera mainCamera, Skybox skybox, SceneFog? fog, IEnumerable<GameObject> gameObjects, IEnumerable<Light> lights, GameObject selectedObject, float windowWidth, float windowHeight, float exposure)
    {
        List<GameObject> sceneObjects = [.. gameObjects];
        List<Light> frameLights = [.. lights];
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

        float aspect = windowWidth / Math.Max(1f, windowHeight);
        Matrix4x4 view = mainCamera.GetViewMatrix();
        Matrix4x4 projection = mainCamera.GetProjectionMatrix(aspect);

        // The same policy the OpenGL backend builds: one culler per frame, shared by the depth pass and the colour
        // pass, so the two backends drop exactly the same objects for exactly the same reasons.
        ViewCuller culler = ViewCuller.FromCamera(mainCamera, aspect);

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
                Logger.Warn($"[VeldridRenderer] Volume LUT '{uber.LutTextureName}' is not a strip LUT (width must equal height^2); ignoring it.");
            }
        }

        CommandList cl = _graphicsManager.CommandList;
        _graphExecutor.CommandList = cl;
        TextureView? shadowMap = null;
        TextureView? localShadowMap = null;

        // The §4.5 source chain, as locals the handlers rewire: bloom extracts from the GTAO output when
        // it ran, composite samples the DOF output when it ran — the graph's rewiring, mirrored here
        // because handlers own the concrete framebuffers.
        TextureView bloomSourceView = _graphicsManager.FinalColorView;
        TextureView compositeSourceView = _graphicsManager.FinalColorView;
        bool prepassDrawn = false;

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
            cl.SetFramebuffer(_graphicsManager.PrepassFramebuffer);
            cl.SetViewport(0, new Viewport(0, 0, windowWidth, windowHeight, 0, 1));
            cl.ClearColorTarget(0, new RgbaFloat(0.5f, 0.5f, 0.5f, 1f));
            cl.ClearDepthStencil(1f, 0);
            prepassDrawn = _sceneRenderer.RenderPrepass(cl, view, projection, sceneObjects, GetOrCreateBackendData, culler);
        });
        _graphExecutor.Register<ScenePassData>((pass, frame) =>
        {
            cl.SetFramebuffer(_graphicsManager.MsaaFramebuffer);
            cl.SetViewport(0, new Viewport(0, 0, windowWidth, windowHeight, 0, 1));
            cl.ClearColorTarget(0, RgbaFloat.Black);
            cl.ClearDepthStencil(1f, 0);
            if (skybox is not null)
            {
                _skyboxRenderer.Render(cl, skybox, view, projection);
            }

            _sceneRenderer.Render(cl, view, projection, sceneObjects, GetOrCreateBackendData, frameLights,
                mainCamera.Transform.WorldPosition, mainCamera.Transform.Forward, _resourceManager, _sampler, skybox, fog,
                shadowFrame, shadowMap, localShadowMap, culler);
            if (selectedObject?.GetComponent<MeshRenderer>() is not null)
            {
                _sceneRenderer.RenderOutline(cl, view, projection, selectedObject, GetOrCreateBackendData(selectedObject.GetComponent<MeshRenderer>()));
            }
        });
        _graphExecutor.Register<ResolvePassData>((pass, frame) =>
        {
            cl.SetFramebuffer(_graphicsManager.FinalFramebuffer);
            cl.SetViewport(0, new Viewport(0, 0, windowWidth, windowHeight, 0, 1));
            _resolveRenderer.Render(cl, _graphicsManager.MsaaColorView);
        });
        _graphExecutor.Register<GtaoPassData>((pass, frame) =>
        {
            if (prepassDrawn)
            {
                cl.SetFramebuffer(_graphicsManager.GtaoFramebuffer);
                cl.SetViewport(0, new Viewport(0, 0, windowWidth, windowHeight, 0, 1));
                _gtaoRenderer.Render(cl, _graphicsManager.FinalColorView, _graphicsManager.PrepassNormalView, _graphicsManager.PrepassDepthView, view, projection, frame.Uber.AmbientOcclusion);
                bloomSourceView = _graphicsManager.GtaoColorView;
            }
        });
        _graphExecutor.Register<BloomPassData>((pass, frame) =>
        {
            var bloomViewport = new Viewport(0, 0, _graphicsManager.BloomColorTarget.Width, _graphicsManager.BloomColorTarget.Height, 0, 1);
            cl.SetViewport(0, bloomViewport);
            cl.SetFramebuffer(_graphicsManager.BloomFramebuffer);
            _bloomRenderer.RenderBrightPass(cl, bloomSourceView, frame.Uber.BloomThreshold);
            _bloomRenderer.RenderBlur(cl, _graphicsManager.BloomColorView, _graphicsManager.BloomFramebuffer, _graphicsManager.BloomTempColorView, _graphicsManager.BloomTempFramebuffer);
        });
        _graphExecutor.Register<DofPassData>((pass, frame) =>
        {
            if (prepassDrawn)
            {
                cl.SetFramebuffer(_graphicsManager.DofFramebuffer);
                cl.SetViewport(0, new Viewport(0, 0, windowWidth, windowHeight, 0, 1));
                _dofRenderer.Render(cl, bloomSourceView, _graphicsManager.PrepassDepthView, projection, frame.Uber.FocusDistance, frame.Uber.Aperture);
                compositeSourceView = _graphicsManager.DofColorView;
            }
        });
        _graphExecutor.Register<CompositePassData>((pass, frame) =>
        {
            cl.SetFramebuffer(_graphicsManager.SwapchainFramebuffer);
            cl.SetViewport(0, new Viewport(0, 0, windowWidth, windowHeight, 0, 1));
            _finalPassRenderer.Render(cl, _graphicsManager.FinalColorView, frame.Uber, lutView);
            _finalPassRenderer.RenderBloom(cl, _graphicsManager.BloomColorView, lutView);
        });
        _graphExecutor.Register<UiPassData>((pass, frame) =>
        {
            _uiRenderer.Render(cl, sceneObjects, (int)windowWidth, (int)windowHeight);
        });

        FrameGraphResult frameGraph = FrameGraph.Build(new FrameGraphOptions
        {
            Width = (int)windowWidth,
            Height = (int)windowHeight,
            HasScene = true,
            RuntimeMode = false,
            MsaaSamples = 4,
            ShadowResolution = shadowFrame.Resolution,
            LocalShadowResolution = shadowFrame.LocalResolution,
            CascadeLayers = Math.Max(1, shadowFrame.Cascades.Count),
            EnableGtao = uber.AmbientOcclusion > 0f,
            EnableDof = uber.DepthOfField,
        });
        _graphExecutor.SetImportedTarget(frameGraph.Composite, _graphicsManager.SwapchainFramebuffer);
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
        frameGraph.Graph.Execute(_graphExecutor, context);
        if (_snapshotRequested && _snapshotter is not null)
        {
            _snapshotter.RecordCopyCommand(cl, _graphicsManager.FinalColorTarget);
            _snapshotRequested = false;
        }
        cl.End();
        _graphicsDevice.SubmitCommands(cl);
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