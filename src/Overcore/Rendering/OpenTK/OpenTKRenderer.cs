using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Rendering;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Pipeline;
using Overcore.Rendering.Shadows;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace Overcore.Rendering.OpenTK;

public class OpenTKRenderer : IRenderer, IDisposable
{
    private readonly ImGuiController? _imGuiController;
    // Sub-renderers
    private readonly OpenGLSceneRenderer _sceneRenderer;
    private readonly OpenGLSkyboxRenderer _skyboxRenderer;
    private readonly OpenGLPostProcessor _postProcessor;
    private readonly OpenGLGpuTimer _gpuTimer;
    private readonly OpenGLDebugRenderer _debugRenderer;
    private readonly OpenGLGizmoRenderer _gizmoRenderer;
    private readonly OpenGLGridRenderer _gridRenderer;
    private readonly OpenGLShadowRenderer _shadowRenderer;
    private readonly OpenGLParticleRenderer _particleRenderer;
    private readonly OpenGLUIRenderer _uiRenderer;
    private readonly OpenGLRenderGraphExecutor _graphExecutor = new();
    private readonly IResourceManager? _resourceManager;

    // Framebuffers behind RenderTexture assets (§4.6), keyed by asset; recreated when a descriptor changes.
    private readonly Dictionary<RenderTexture, RenderTextureTarget> _renderTextureTargets = [];

    // One-shot guard for the LUT shape warning: a bad LUT asset must not spam the log every frame.
    private bool _lutWarned;

    // A capture asked for on one frame and completed at the end of it: null unless a snapshot is pending.
    private string? _snapshotPath;
    private readonly bool _renderImGui;
    private Vector2i _viewportSize = new(1, 1);
    private bool _viewportConfiguredThisFrame;
    private System.Numerics.Vector2 _viewportScreenOrigin;

    /// <summary>Whether pointer events should reach UI controls in a non-standalone editor preview.</summary>
    public bool UIInputEnabled { get; set; }

    public bool ShowGrid { get; set; } = true;
    public bool ShowPhysicsColliders { get; set; } = true;
    /// <param name="imGuiController">
    /// Controller for the font atlas and optional in-engine ImGui UI. Pass a controller with
    /// <paramref name="renderImGui"/> false when an off-screen host needs the shared UI text renderer only.
    /// </param>
    public OpenTKRenderer(ImGuiController? imGuiController = null, IResourceManager? resourceManager = null,
        bool renderImGui = true)
    {
        _imGuiController = imGuiController;
        _renderImGui = renderImGui;
        _resourceManager = resourceManager;
        _sceneRenderer = new OpenGLSceneRenderer();
        _skyboxRenderer = new OpenGLSkyboxRenderer();
        _postProcessor = new OpenGLPostProcessor();
        _gpuTimer = new OpenGLGpuTimer();
        // The graph's executor is where a frame's passes are known by name, so that is where they are timed.
        _graphExecutor.Timings = _gpuTimer;
        _debugRenderer = new OpenGLDebugRenderer();
        _gizmoRenderer = new OpenGLGizmoRenderer(_debugRenderer);
        _gridRenderer = new OpenGLGridRenderer();
        _shadowRenderer = new OpenGLShadowRenderer();
        _particleRenderer = new OpenGLParticleRenderer();
        _uiRenderer = new OpenGLUIRenderer(_imGuiController, resourceManager);
        GL.FrontFace(FrontFaceDirection.Cw);
    }
    public IntPtr GetSceneTextureHandle()
    {
        return _postProcessor.FinalSceneTexture;
    }
    public void SetViewportSize(System.Numerics.Vector2 size)
    {
        var newSize = new Vector2i((int)Math.Max(size.X, 1), (int)Math.Max(size.Y, 1));
        if (newSize != _viewportSize)
        {
            _viewportSize = newSize;
            _postProcessor.OnResize(_viewportSize.X, _viewportSize.Y);
        }
        _viewportConfiguredThisFrame = true;
        _viewportScreenOrigin = System.Numerics.Vector2.Zero;
    }

    /// <summary>Sets the viewport's top-left point in window coordinates for local UI pointer mapping.</summary>
    public void SetViewportPosition(System.Numerics.Vector2 screenOrigin) => _viewportScreenOrigin = screenOrigin;

    /// <summary>The scene's procedural sky and storm volume (first enabled wins, as the scene pass resolves them).</summary>
    private static (ProceduralSky? Sky, SceneStorm? Storm) ResolveSkyAndStorm(IEnumerable<GameObject> objects)
    {
        ProceduralSky? sky = null;
        SceneStorm? storm = null;
        foreach (GameObject gameObject in objects)
        {
            if (!gameObject.ActiveInHierarchy)
            {
                continue;
            }

            sky ??= gameObject.GetComponents<ProceduralSky>().FirstOrDefault(candidate => candidate.Enabled);
            storm ??= gameObject.GetComponents<SceneStorm>().FirstOrDefault(candidate => candidate.Enabled);
            if (sky is not null && storm is not null)
            {
                break;
            }
        }

        return (sky, storm);
    }

    [Obsolete]
    public void RenderFrame(Camera mainCamera, Skybox skybox, SceneFog? fog, IEnumerable<GameObject> gameObjects, IEnumerable<Light> lights, GameObject selectedObject, float windowWidth, float windowHeight, float exposure, SceneStorm? storm = null, ProceduralSky? proceduralSky = null)
    {
        OpenGLSceneRendererUtilities.CheckGLError("PHASE frame-entry");
        bool isRuntimeMode = !_viewportConfiguredThisFrame;
        if (isRuntimeMode)
        {
            var newSize = new Vector2i((int)Math.Max(windowWidth, 1), (int)Math.Max(windowHeight, 1));
            if (_viewportSize != newSize)
            {
                _viewportSize = newSize;
                _postProcessor.OnResize(_viewportSize.X, _viewportSize.Y);
            }
        }

        // The scene renders at RenderQuality.Scale and the composite stretches it back to the window. At full scale
        // every number below is the one it would have been: the graph builds at the window's size, the scene passes
        // draw at it, and the composite's upscale is a no-op the GPU does for free.
        (int renderWidth, int renderHeight) = RenderQuality.RenderSize(_viewportSize.X, _viewportSize.Y);
        _postProcessor.SetRenderSize(renderWidth, renderHeight);

        bool sceneRendered = mainCamera is not null;
        List<GameObject> sceneObjects = DrawList.WithDescendants(gameObjects);
        List<Light> frameLights = [.. lights];
        // The unfiltered originals: building the main camera's state replaces frameLights with its own
        // layer-filtered copy, while extra cameras (§4.6) filter from this list by their own layers.
        List<Light> allLights = frameLights;

        // A model imported directly into a scene may still carry material asset paths rather than GPU handles. Resolve
        // base color before the depth pass so cutout shadows match the very first color frame too.
        if (sceneRendered && _resourceManager is not null)
        {
            foreach (GameObject gameObject in sceneObjects)
            {
                if (gameObject.GetComponent<MeshRenderer>() is not { } meshRenderer)
                    continue;

                IEnumerable<Material> materialSlots = meshRenderer.Materials.Count > 0
                    ? meshRenderer.Materials
                    : new[] { meshRenderer.Material };
                foreach (Material material in materialSlots)
                {
                    if (material.TextureData is { Length: > 0 } embedded)
                        material.Texture ??= _resourceManager.GetTexture(embedded, TextureColorSpace.Srgb);
                    else if (!string.IsNullOrWhiteSpace(material.TextureName))
                        material.Texture = _resourceManager.GetTexture(material.TextureName);
                }
            }
        }

        // The frame's primary camera pass (§8 increment 6): the same locals the imperative sequence built by
        // hand — one culling policy, lights filtered to the camera's layers, shadow frames fitted to its
        // wedge — now computed by a reusable helper so the whole camera pass can render into a
        // RenderTexture too (extra target-bound cameras render before the main one, graph-less).
        CameraPassState cameraPass = new CameraPassState();
        if (!sceneRendered)
        {
            cameraPass.Culler = ViewCuller.Everything;
            cameraPass.ShadowFrame = ShadowFrame.None;
        }
        else
        {
            cameraPass = BuildCameraState(mainCamera, sceneObjects, ref frameLights, (float)renderWidth / MathF.Max(1f, renderHeight));
        }

        ViewCuller culler = cameraPass.Culler;
        ShadowFrame shadows = cameraPass.ShadowFrame;
        System.Numerics.Vector3 eyePosition = cameraPass.EyePosition;
        Matrix4 view = cameraPass.View;
        Matrix4 projection = cameraPass.Projection;
        System.Numerics.Matrix4x4 viewNumerics = cameraPass.ViewNumerics;
        System.Numerics.Matrix4x4 projectionNumerics = cameraPass.ProjectionNumerics;
        OcclusionGrid? occlusionGrid = cameraPass.Occlusion;

        // Composite UI into the post-processed scene texture before it is shown or captured. This keeps the same
        // image in the standalone runtime, native editor viewport and headless/web editor viewport paths.
        System.Numerics.Vector2 pointerPosition = Input.MousePosition;
        if (!isRuntimeMode && _renderImGui && _imGuiController is not null)
        {
            pointerPosition -= _viewportScreenOrigin;
        }

        // The frame's uber settings (§4.5): the scene's Volume evaluated against this frame's exposure, or
        // today's constants when the scene has none. Grain time is a wall-clock stand-in — this driver has
        // no frame clock of its own and only the grain hash consumes the value.
        float grainTime = (Environment.TickCount64 / 1000f) % 3600f;
        UberSettings uber = VolumeStack.ResolveForScene(sceneObjects, exposure, grainTime);
        int lutTexture = 0;
        if (uber.HasLut && _resourceManager is not null)
        {
            ITexture lut = _resourceManager.GetTexture(uber.LutTextureName!);
            if (lut is OpenTKTexture lutGl && lutGl.Height >= 2 && lutGl.Width == lutGl.Height * lutGl.Height)
            {
                lutTexture = lutGl.Handle;
                uber = uber with { LutSize = lutGl.Height };
            }
            else if (!_lutWarned)
            {
                _lutWarned = true;
                Logger.Warning($"[OpenTKRenderer] Volume LUT '{uber.LutTextureName}' is not a strip LUT (width must equal height^2); ignoring it.");
            }
        }

        _postProcessor.SetUberSettings(uber, lutTexture);

        // The frame as a graph (docs/render-pipeline.md §1/§4.1): handlers close over this frame's locals and
        // call the same sub-renderers the imperative sequence did, in the same order. Target ownership stays
        // with the sub-renderers this step — the post-processor's framebuffers are not yet the executor pool's —
        // so the graph owns structure (order, culling, declared dependencies) while handlers adopt pooled
        // targets pass by pass. The depth pass's old "never share the MSAA target" caution is now structural:
        // the shadow targets' lifetimes overlap the scene pass, so pooling cannot alias them.
        _graphExecutor.Register<ShadowDepthPassData>((pass, frame) =>
        {
            _shadowRenderer.Render(
                shadows,
                sceneObjects,
                _sceneRenderer.GetOrCreateBackendData,
                _sceneRenderer.GetOrCreateSkinnedData,
                _resourceManager,
                eyePosition);
        });
        bool prepassDrawn = false;
        // Increment 4 adoption (prepass/GTAO/DOF): handles resolved from the pooled targets as the
        // handlers run; frameGraph is assigned after registration below and read only during Execute.
        FrameGraphResult? frameGraph = null;
        int prepassNormalTexture = 0;
        int prepassDepthTexture = 0;
        int sceneSourceTexture = 0;
        int compositeSourceTexture = 0;
        int bloomTexture = 0;
        _graphExecutor.Register<PrepassPassData>((pass, frame) =>
        {
            // Adopted (increment 4): the prepass target is the executor pool's. Same clear the
            // post-processor's BeginPrepass did — mid-grey colour (the encoded zero normal GTAO reads
            // as "no surface") and far depth.
            RenderTargetHandle prepass = frameGraph!.PrepassDepthNormal!.Value;
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _graphExecutor.GetFramebuffer(prepass));
            GL.Viewport(0, 0, renderWidth, renderHeight);
            GL.ClearColor(0.5f, 0.5f, 0.5f, 1.0f);
            GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
            GL.Enable(EnableCap.DepthTest);
            prepassDrawn = _sceneRenderer.RenderPrepass(sceneObjects, view, projection, culler, occlusionGrid);
            prepassNormalTexture = _graphExecutor.GetColorTexture(prepass);
            prepassDepthTexture = _graphExecutor.GetDepthTexture(prepass);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        });
        _graphExecutor.Register<ScenePassData>((pass, frame) =>
        {
            // Adopted (increment 4): the scene pass draws into the pooled MSAA target; the clear is
            // the one the post-processor's BeginFrame did, bound here.
            GL.Enable(EnableCap.FramebufferSrgb);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _graphExecutor.GetFramebuffer(frameGraph!.SceneHdrMsaa));
            GL.Viewport(0, 0, renderWidth, renderHeight);
            GL.ClearColor(0.0f, 0.0f, 0.0f, 1.0f);
            GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
            GL.Enable(EnableCap.DepthTest);
            GL.Enable(EnableCap.CullFace);
            GL.CullFace(CullFaceMode.Back);
            GL.Disable(EnableCap.Blend);
            // Drawn whether or not the scene brought a skybox: without this the background is a cleared buffer, and an
            // empty scene reads as a black void with a grid floating in it, in the editor and at runtime alike.
            OpenGLSceneRendererUtilities.CheckGLError("PHASE pre-skybox");
            {
                (ProceduralSky? proceduralSky, SceneStorm? storm) = ResolveSkyAndStorm(sceneObjects);
                float skyTime = (Environment.TickCount64 / 1000f) % 3600f;
                var eye = view.Inverted().Row3.Xyz;
                _skyboxRenderer.Render(skybox, proceduralSky, storm, _resourceManager, view, projection, skyTime,
                    new System.Numerics.Vector3(eye.X, eye.Y, eye.Z));
                OpenGLSceneRendererUtilities.CheckGLError("PHASE skybox");
            }
            if (!isRuntimeMode && ShowGrid)
            {
                var cameraPos = view.Inverted().Row3.Xyz;
                _gridRenderer.Render(view, projection, cameraPos);
            }

            _sceneRenderer.Render(sceneObjects, frameLights, view, projection, shadows,
                _shadowRenderer.Texture, _shadowRenderer.LocalTexture, _resourceManager, culler, fog, occlusionGrid);
            _particleRenderer.Render(sceneObjects, view, projection, _resourceManager, culler);
            if (!isRuntimeMode)
            {
                _gizmoRenderer.Render(gameObjects, selectedObject, ShowPhysicsColliders);
                _debugRenderer.Render(view, projection);
            }
        });
        // No Resolve handler (increment 4 adoption): the executor's generic pass blits the pooled
        // SceneHdrMsaa into SceneHdr — that blit is all the post-processor's ResolveMsaa did.
        _graphExecutor.Register<GtaoPassData>((pass, frame) =>
        {
            if (prepassDrawn)
            {
                // Adopted (increment 4): pooled GTAO target; source is the imported resolved HDR.
                RenderTargetHandle gtao = frameGraph!.GtaoOut!.Value;
                sceneSourceTexture = _graphExecutor.GetColorTexture(frameGraph.SceneHdr);
                _postProcessor.ApplyGtao(
                    _graphExecutor.GetFramebuffer(gtao),
                    sceneSourceTexture, prepassNormalTexture, prepassDepthTexture,
                    frame.Uber.AmbientOcclusion, view, projection);
                // Bloom extracts from the GTAO output now (the graph's rewiring, mirrored here).
                sceneSourceTexture = _graphExecutor.GetColorTexture(gtao);
            }
        });
        _graphExecutor.Register<BloomPassData>((pass, frame) =>
        {
            if (sceneSourceTexture == 0)
            {
                sceneSourceTexture = _graphExecutor.GetColorTexture(frameGraph!.SceneHdr);
            }

            // Adopted (increment 4): brightpass+blur write the pooled bloom target; the blur's temp
            // half-target stays the post-processor's scratch.
            RenderTargetHandle bloom = frameGraph!.Bloom;
            _postProcessor.RenderBloom(
                _graphExecutor.GetFramebuffer(bloom), _graphExecutor.GetColorTexture(bloom), sceneSourceTexture);
            bloomTexture = _graphExecutor.GetColorTexture(bloom);
        });
        _graphExecutor.Register<DofPassData>((pass, frame) =>
        {
            if (prepassDrawn)
            {
                // Adopted (increment 4): pooled DOF target over the chain head (GTAO output when it
                // ran — the bloom handler above guarantees sceneSourceTexture is set by now — else
                // the resolved HDR); the composite samples this output next.
                RenderTargetHandle dof = frameGraph!.DofOut!.Value;
                int dofSource = sceneSourceTexture != 0 ? sceneSourceTexture : _graphExecutor.GetColorTexture(frameGraph.SceneHdr);
                _postProcessor.ApplyDof(
                    _graphExecutor.GetFramebuffer(dof), dofSource, prepassDepthTexture,
                    frame.Uber.FocusDistance, frame.Uber.Aperture, projection);
                compositeSourceTexture = _graphExecutor.GetColorTexture(dof);
            }
        });
        _graphExecutor.Register<CompositePassData>((pass, frame) =>
        {
            int compositeSource = compositeSourceTexture != 0 ? compositeSourceTexture
                : sceneSourceTexture != 0 ? sceneSourceTexture
                : _graphExecutor.GetColorTexture(frameGraph!.SceneHdr);
            _postProcessor.Composite(frame.Uber, compositeSource, bloomTexture);
            GL.Disable(EnableCap.FramebufferSrgb);
        });
        _graphExecutor.Register<UiPassData>((pass, frame) =>
        {
            _uiRenderer.Render(gameObjects, _viewportSize.X, _viewportSize.Y,
                _postProcessor.CompositeFramebuffer, clearTarget: !sceneRendered,
                pointerPosition: pointerPosition, inputEnabled: isRuntimeMode || UIInputEnabled);
        });
        _graphExecutor.Register<PresentPassData>((pass, frame) => _postProcessor.BlitToScreen());

        frameGraph = FrameGraph.Build(new FrameGraphOptions
        {
            Width = renderWidth,
            Height = renderHeight,
            // The composite and the window stay at the interface's size, so a reduced render scale is one
            // upscale in the composite rather than a soft HUD (docs/adaptive-quality.md).
            OutputWidth = _viewportSize.X,
            OutputHeight = _viewportSize.Y,
            HasScene = sceneRendered,
            RuntimeMode = isRuntimeMode,
            MsaaSamples = 4,
            ShadowResolution = shadows.Resolution,
            CascadeLayers = Math.Max(1, shadows.Cascades.Count),
            EnableGtao = uber.AmbientOcclusion > 0f,
            EnableDof = uber.DepthOfField,
        });
        _graphExecutor.SetImportedTarget(frameGraph.Composite, _postProcessor.CompositeFramebuffer);
        // Increment 4 adoption complete on this backend except the composite (imported above — the
        // editor samples it): scene, resolve, prepass, GTAO, bloom and DOF all draw into pooled
        // targets now; only the bloom blur's temp half-target remains backend-internal scratch.
        var context = new FrameContext
        {
            Width = _viewportSize.X,
            Height = _viewportSize.Y,
            Objects = sceneObjects,
            Lights = frameLights,
            Camera = mainCamera,
            View = viewNumerics,
            Projection = projectionNumerics,
            Exposure = exposure,
            Uber = uber,
            RuntimeMode = isRuntimeMode,
        };
        // Extra target-bound cameras render before the main camera (§4.6): every enabled camera naming a
        // RenderTexture (other than the main camera, whose TargetTexture is ignored) renders the scene
        // into its target, graph-less. Script instances are drawn by every camera pass and cleared once,
        // after the main graph, below.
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

            RenderExtraCamera(extraCamera, targetTexture, sceneObjects, allLights, skybox, fog);
        }

        // The GPU's own view of the frame, bracketed per pass: the graph's passes and the interface, each in its own
        // query. The results are read a frame or two later, without blocking (docs/render-diagnostics.md).
        _gpuTimer.BeginFrame();
        frameGraph.Graph.Execute(_graphExecutor, context);
        Graphics.ClearPending();

        // Runtime already blitted either the scene or the cleared UI canvas to the window; editor mode clears the
        // native window behind its ImGui panels while the game view remains in the off-screen texture.
        // The interface is a pass too: it submits draw work, and leaving it inside the frame without a name of its own
        // would put its cost inside whichever pass happened to be last.
        _gpuTimer.BeginRegion("UI");
        RenderUIPass((int)windowWidth, (int)windowHeight, clearScreen: !isRuntimeMode);
        _gpuTimer.EndRegion();
        _gpuTimer.EndFrame();
        _viewportConfiguredThisFrame = false;
    }

    private void RenderUIPass(int width, int height, bool clearScreen)
    {
        // Hosts without an in-engine UI (headless backends) render the scene pass only; there is no
        // window to present into and nothing to clear.
        if (!_renderImGui || _imGuiController is null)
        {
            return;
        }

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.Viewport(0, 0, width, height);
        if (clearScreen)
        {
            GL.ClearColor(0.1f, 0.105f, 0.11f, 1.00f);
            GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        }
        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.CullFace);
        _imGuiController.Render();
        // Defensive: reset clear color to prevent leakage to next frame
        // ImGui or other external code may have modified GL state
        GL.ClearColor(0.0f, 0.0f, 0.0f, 1.0f);
    }
    public void OnWindowResized() { }
    /// <summary>Asks for the frame that is about to render to be saved to <paramref name="path"/>.</summary>
    /// <param name="path">Where to write. The extension is replaced with <c>.png</c>.</param>
    /// <remarks>
    /// The request is taken now and served at the end of the frame, because the pixels do not exist until then. A
    /// second request before the first is served replaces it rather than queueing: a capture is a request for the
    /// next frame, and two captures a frame apart are two different frames, not one.
    /// </remarks>
    public void RequestSnapshot(string path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            _snapshotPath = path;
        }
    }

    /// <summary>Writes the frame the renderer has just finished drawing, if one was requested.</summary>
    /// <remarks>
    /// The capture is the composite — the scene after tone mapping and every pass, before the UI is drawn over it —
    /// so a snapshot is the image and not the editor around it, at interface resolution rather than window
    /// resolution. That is what makes it comparable with a screenshot taken by a build that has no editor at all.
    /// <para>
    /// A failure is logged and dropped: a broken capture must not take down the frame it was measuring.
    /// </para>
    /// </remarks>
    public void ProcessSnapshot()
    {
        if (_snapshotPath is not { } path)
        {
            return;
        }

        _snapshotPath = null;

        int width = _viewportSize.X;
        int height = _viewportSize.Y;
        int composite = _postProcessor.CompositeFramebuffer;
        if (width <= 0 || height <= 0 || composite == 0)
        {
            return;
        }

        try
        {
            byte[] rgba = new byte[checked(width * height * 4)];

            // The composite is the image; framebuffer zero is the window, which would also capture the UI.
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, composite);
            GL.ReadPixels(0, 0, width, height, PixelFormat.Rgba, PixelType.UnsignedByte, rgba);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);

            // OpenGL's first row is the bottom of the image; the encoder wants the top.
            _ = SnapshotWriter.Save(path, rgba, width, height, rowsBottomUp: true);
        }
        catch (Exception e)
        {
            Logger.Error($"[Snapshot] Could not capture the frame: {e.Message}");
        }
    }
    /// <summary>Mutable holder for one camera's pass state: the locals the imperative frame sequence built by
    /// hand, now computed once per camera so extra target-bound cameras can run the same pass into a
    /// <see cref="RenderTexture"/>.</summary>
    private struct CameraPassState
    {
        public ViewCuller Culler;
        public ShadowFrame ShadowFrame;
        public System.Numerics.Vector3 EyePosition;
        public Matrix4 View;
        public Matrix4 Projection;
        public System.Numerics.Matrix4x4 ViewNumerics;
        public System.Numerics.Matrix4x4 ProjectionNumerics;
        public float AspectRatio;
        public OcclusionGrid? Occlusion;
    }

    /// <summary>Renders one target-bound extra camera into its <see cref="RenderTexture"/> (§4.6): no graph, no
    /// post — the scene pass only, into the driver's per-asset framebuffers. Extra cameras render before the
    /// main camera (the main camera's TargetTexture is ignored; camera stacking is out of scope).</summary>
    private void RenderExtraCamera(
        Camera camera,
        RenderTexture texture,
        List<GameObject> sceneObjects,
        List<Light> allLights,
        Skybox skybox,
        SceneFog? fog)
    {
        RenderTextureTarget target = GetOrCreateRenderTextureTarget(texture);

        List<Light> extraLights = allLights;
        float aspectRatio = (float)texture.Width / MathF.Max(1f, texture.Height);
        CameraPassState state = BuildCameraState(camera, sceneObjects, ref extraLights, aspectRatio);

        // The extra camera renders its own shadow maps into the shared shadow targets; the main graph's
        // shadow pass re-renders its own afterwards (its handlers run after this loop), so overwriting
        // the maps here is safe within the frame.
        _shadowRenderer.Render(
            state.ShadowFrame,
            sceneObjects,
            _sceneRenderer.GetOrCreateBackendData,
            _sceneRenderer.GetOrCreateSkinnedData,
            _resourceManager,
            state.EyePosition);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, target.RenderFramebuffer.Handle);
        GL.Viewport(0, 0, texture.Width, texture.Height);
        GL.ClearColor(0.0f, 0.0f, 0.0f, 1.0f);
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        GL.Enable(EnableCap.FramebufferSrgb);
        GL.Enable(EnableCap.DepthTest);
        GL.Enable(EnableCap.CullFace);
        GL.CullFace(CullFaceMode.Back);
        GL.Disable(EnableCap.Blend);
        {
            (ProceduralSky? proceduralSky, SceneStorm? storm) = ResolveSkyAndStorm(sceneObjects);
            float skyTime = (Environment.TickCount64 / 1000f) % 3600f;
            _skyboxRenderer.Render(skybox, proceduralSky, storm, _resourceManager, state.View, state.Projection, skyTime, state.EyePosition);
        }
        _sceneRenderer.Render(sceneObjects, extraLights, state.View, state.Projection, state.ShadowFrame,
            _shadowRenderer.Texture, _shadowRenderer.LocalTexture, _resourceManager, state.Culler, fog, state.Occlusion);
        _particleRenderer.Render(sceneObjects, state.View, state.Projection, _resourceManager, state.Culler);

        if (target.ResolvedFramebuffer is not null)
        {
            GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, target.RenderFramebuffer.Handle);
            GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, target.ResolvedFramebuffer.Handle);
            GL.BlitFramebuffer(0, 0, texture.Width, texture.Height, 0, 0, texture.Width, texture.Height,
                ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
        }

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.Disable(EnableCap.FramebufferSrgb);

        // The sampleable colour texture (the resolved one for multisampled assets) is what scripts sample.
        texture.SetBackendHandle(target.SampleableTexture);
    }

    /// <summary>Computes <paramref name="camera"/>'s culler, filtered lights, shadow frame and matrices — the
    /// original RenderFrame preamble verbatim, so an extra camera renders the scene exactly as the main one
    /// does, differing only in target (and aspect, when the target is a RenderTexture).</summary>
    private CameraPassState BuildCameraState(Camera camera, List<GameObject> sceneObjects, ref List<Light> frameLights, float aspectRatio)
    {
        // One culling policy for the frame: the camera's mask, its per-layer distances and its frustum, applied by the
        // depth pass, the colour pass and the particle pass alike. Built here rather than inside each pass so a
        // layer's distance can never mean one thing to the shadows and another to the picture.
        ViewCuller culler = ViewCuller.FromCamera(camera, aspectRatio);

        // A light whose mask reaches no layer the camera draws is dropped before anything uploads it: it could only
        // contribute to geometry that is not being drawn. The rest keep their place in the frame's fixed light slots,
        // which is what the shadow pass's light indices are aligned against.
        frameLights = frameLights.Where(culler.ReachesDrawnLayers).ToList();

        ShadowFrame shadows = ShadowFrame.Build(sceneObjects, camera, aspectRatio, lights: frameLights, viewCuller: culler);

        System.Numerics.Vector3 eyePosition = default;
        System.Numerics.Matrix4x4 viewNumerics = camera.GetViewMatrix();
        _ = System.Numerics.Matrix4x4.Invert(viewNumerics, out System.Numerics.Matrix4x4 eye);
        eyePosition = eye.Translation;
        Matrix4 view = ToOpenTKMatrix(viewNumerics);

        // The camera keeps its own values inside what a perspective projection accepts — a near plane of -0.02
        // used to throw here and take the render loop with it — and the aspect is floored, so a viewport that
        // has not been measured yet cannot divide by zero either. The same aspect the cascades were fitted for, so
        // the receiver's cascades and the map's slices cover the same wedge of the world.
        Matrix4 projection = Matrix4.CreatePerspectiveFieldOfView(
            camera.FieldOfViewRadians,
            aspectRatio,
            camera.NearClipPlane,
            camera.FarClipPlane);
        System.Numerics.Matrix4x4 projectionNumerics = camera.GetProjectionMatrix(aspectRatio);

        return new CameraPassState
        {
            Culler = culler,
            ShadowFrame = shadows,
            EyePosition = eyePosition,
            View = view,
            Projection = projection,
            ViewNumerics = viewNumerics,
            ProjectionNumerics = projectionNumerics,
            AspectRatio = aspectRatio,
            Occlusion = camera.OcclusionCulling ? OcclusionGrid.FromCamera(camera, aspectRatio) : null,
        };
    }

    /// <summary>Returns the driver's framebuffers for <paramref name="texture"/>, recreating them when the
    /// asset's descriptor changes (size, formats, samples — the same equality the graph pools by).</summary>
    private RenderTextureTarget GetOrCreateRenderTextureTarget(RenderTexture texture)
    {
        RenderTargetDescriptor descriptor = texture.Descriptor;
        if (_renderTextureTargets.TryGetValue(texture, out RenderTextureTarget? existing)
            && existing.Descriptor == descriptor)
        {
            return existing;
        }

        existing?.Dispose();
        var target = new RenderTextureTarget(descriptor);
        _renderTextureTargets[texture] = target;
        return target;
    }

    /// <summary>The OpenGL framebuffers behind one <see cref="RenderTexture"/> asset: the FBO the extra
    /// camera draws into (multisampled when the asset asks for it) and, for multisampled assets, the resolved
    /// FBO whose colour texture is the sampleable one published on the asset.</summary>
    private sealed class RenderTextureTarget : IDisposable
    {
        public RenderTextureTarget(RenderTargetDescriptor descriptor)
        {
            Descriptor = descriptor;

            var renderBuilder = new FramebufferBuilder(descriptor.Width, descriptor.Height);
            if (descriptor.Samples > 1)
            {
                renderBuilder.WithMultisampling(descriptor.Samples);
            }

            if (descriptor.Color == TargetColorFormat.Rgba16Float)
            {
                renderBuilder.WithColorFormat(PixelInternalFormat.Rgba16f, PixelType.HalfFloat);
            }

            // A depth attachment always exists (a colour-only FBO would make the scene pass's depth test an
            // error on strict drivers); DepthFormat::None only means the depth is never exposed/sampled.
            if (descriptor.Depth == TargetDepthFormat.Depth32Float)
            {
                renderBuilder.WithDepthTexture();
            }
            else
            {
                renderBuilder.WithDepthStencil();
            }

            RenderFramebuffer = renderBuilder.Build("RenderTexture");

            if (descriptor.Samples > 1)
            {
                var resolvedBuilder = new FramebufferBuilder(descriptor.Width, descriptor.Height);
                if (descriptor.Color == TargetColorFormat.Rgba16Float)
                {
                    resolvedBuilder.WithColorFormat(PixelInternalFormat.Rgba16f, PixelType.HalfFloat);
                }

                ResolvedFramebuffer = resolvedBuilder.Build("RenderTextureResolved");
            }
        }

        public RenderTargetDescriptor Descriptor { get; }
        public Framebuffer RenderFramebuffer { get; }
        public Framebuffer? ResolvedFramebuffer { get; }
        public int SampleableTexture => ResolvedFramebuffer?.ColorTexture ?? RenderFramebuffer.ColorTexture;

        public void Dispose()
        {
            RenderFramebuffer.Dispose();
            ResolvedFramebuffer?.Dispose();
        }
    }

    public void Dispose()
    {
        foreach (RenderTextureTarget target in _renderTextureTargets.Values)
        {
            target.Dispose();
        }

        _renderTextureTargets.Clear();
        _sceneRenderer.Dispose();
        _shadowRenderer.Dispose();
        _particleRenderer.Dispose();
        _skyboxRenderer.Dispose();
        _postProcessor.Dispose();
        _debugRenderer.Dispose();
        _gridRenderer.Dispose();
        _uiRenderer.Dispose();
        _gpuTimer.Dispose();
        _graphExecutor.Dispose();
    }
    private static Matrix4 ToOpenTKMatrix(System.Numerics.Matrix4x4 m)
    {
        return new Matrix4(
            m.M11, m.M12, m.M13, m.M14,
            m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34,
            m.M41, m.M42, m.M43, m.M44
        );
    }
}