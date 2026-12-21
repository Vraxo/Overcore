using Overcore.Components;
using Overcore.Rendering;
using Overcore.Rendering.Culling;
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
    private BloomRenderer _bloomRenderer;
    private VeldridUIRenderer _uiRenderer;
    private readonly IResourceManager _resourceManager;
    private Sampler _sampler;
    private readonly Snapshotter _snapshotter;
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
        CommandList cl = _graphicsManager.CommandList;
        cl.Begin();
        TextureView? shadowMap = _shadowRenderer.Render(cl, shadowFrame, sceneObjects, GetOrCreateBackendData, _resourceManager);
        TextureView? localShadowMap = _shadowRenderer.LocalShadowMapView;
        // Pass 1: Render scene to MSAA framebuffer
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
        // Pass 2: Resolve MSAA
        cl.SetFramebuffer(_graphicsManager.FinalFramebuffer);
        cl.SetViewport(0, new Viewport(0, 0, windowWidth, windowHeight, 0, 1));
        _resolveRenderer.Render(cl, _graphicsManager.MsaaColorView);
        // Pass 3: Bloom
        var bloomViewport = new Viewport(0, 0, _graphicsManager.BloomColorTarget.Width, _graphicsManager.BloomColorTarget.Height, 0, 1);
        cl.SetViewport(0, bloomViewport);
        cl.SetFramebuffer(_graphicsManager.BloomFramebuffer);
        _bloomRenderer.RenderBrightPass(cl, _graphicsManager.FinalColorView);
        _bloomRenderer.RenderBlur(cl, _graphicsManager.BloomColorView, _graphicsManager.BloomFramebuffer, _graphicsManager.BloomTempColorView, _graphicsManager.BloomTempFramebuffer);
        // Pass 4: Composite and draw to screen
        cl.SetFramebuffer(_graphicsManager.SwapchainFramebuffer);
        cl.SetViewport(0, new Viewport(0, 0, windowWidth, windowHeight, 0, 1));
        _finalPassRenderer.Render(cl, _graphicsManager.FinalColorView, exposure);
        _finalPassRenderer.RenderBloom(cl, _graphicsManager.BloomColorView);
        _uiRenderer.Render(cl, sceneObjects, (int)windowWidth, (int)windowHeight);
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
        _sampler.Dispose();
        _snapshotter.Dispose();
        _graphicsManager.Dispose();
    }
}