using AwesomeAssertions;
using AwesomeAssertions.Execution;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Windowing.Desktop;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Networking;
using Overcore.Rendering;
using Overcore.Rendering.OpenTK;
using Overcore.Terrain;
using Overcore.Utils;
using System.Numerics;
using Xunit;
using TerrainComponent = Overcore.Terrain.Terrain;

namespace Overcore.Tests.Rendering;

/// <summary>A test that needs an OpenGL context. CI runs these under xvfb with Mesa; elsewhere they are skipped.</summary>
public sealed class GpuFactAttribute : FactAttribute
{
    public GpuFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("OVERCORE_GPU_TESTS") != "1")
        {
            Skip = "Needs an OpenGL context: set OVERCORE_GPU_TESTS=1 to run.";
        }
    }
}

/// <summary>
/// What only a real driver can say. A custom shader variant is composed at run time, so checking the engine's stages one
/// by one cannot tell whether it compiles, takes its values and draws; and whether a shadow falls where it should is a
/// question about the picture.
/// </summary>
public class GpuRenderTests
{
    private const int Width = 320;
    private const int Height = 180;

    private const string Paint = """
        #pragma unlit
        uniform vec3 paint = vec3(1.0, 1.0, 0.0);
        uniform sampler2D stamp;
        void surface(inout Surface s)
        {
            s.albedo = paint * texture(stamp, s.uv).rgb;
        }
        """;

    private const string Lift = """
        #pragma unlit
        uniform float lift;
        void vertex(inout Vertex v)
        {
            v.position.y += lift;
        }
        void surface(inout Surface s)
        {
            s.albedo = vec3(0.0, 1.0, 0.0);
        }
        """;

    private const string Glow = """
        void surface(inout Surface s)
        {
            s.albedo = vec3(0.0);
            s.roughness = 1.0;
            s.emission = vec3(0.0, 1.0, 1.0);
        }
        """;

    private const string Splat = """
        uniform sampler2D rock;
        void surface(inout Surface s)
        {
            vec3 high = vec3(0.8, 0.0, 0.0) * texture(rock, s.position.xz).rgb;
            s.albedo = mix(s.albedo, high, step(1.0, s.position.y));
        }
        """;

    [GpuFact]
    public void CustomShadersCompileDrawAndTakeTheirValues()
    {
        using Session session = new();
        session.Write("paint.glsl", Paint);
        session.Write("lift.glsl", Lift);
        session.Write("glow.glsl", Glow);
        session.Write("broken.glsl", "void surface(inout Surface s) { s.albedo = nothing; }");
        session.Write("splat.glsl", Splat);
        session.Write("Shaders/grass.glsl", File.ReadAllText(RepositoryFile(
            "src", "Overcore", "Resources", "ProjectTemplates", "lootopia", "Shaders", "grass.glsl")));

        // Every pipeline, the skinned ones included, which nothing below draws.
        using (OpenGLSceneProgram skinned = new("Shaders/skin.vert", "Shaders/skin.frag", "skinning"))
        using (OpenGLSceneProgram plain = new("Shaders/scene.vert", "Shaders/scene.frag", "scene"))
        {
            foreach (string code in new[] { CustomShaderSource.Template, Paint, Lift, Glow, Splat })
            {
                CustomShaderSource source = CustomShaderSource.Parse(code);
                using OpenGLSceneProgram skinnedVariant = skinned.Variant(source);
                using OpenGLSceneProgram plainVariant = plain.Variant(source);
                Depth("shadow.vert", source);
                Depth("shadow_skinned.vert", source);
            }
        }

        // --- a row of cubes, each showing one thing -----------------------------------------------------------
        Material painted = new(null, "White") { ShaderName = "paint.glsl" };
        painted.SetShaderParameter("paint", new Vector3(0f, 0f, 1f));
        Material defaulted = new(null, "White") { ShaderName = "paint.glsl" };
        Material lifted = new(null, "White") { ShaderName = "lift.glsl" };
        lifted.SetShaderParameter("lift", 2f);

        List<GameObject> cubes =
        [
            Cube(-6f, new Material(null, "White") { BaseColorFactor = new Vector4(1f, 0f, 0f, 1f) }),
            Cube(-4f, painted),
            Cube(-2f, defaulted), // after the painted one, so a value left behind in the program would show
            Cube(0f, lifted),
            Cube(2f, new Material(null, "White") { ShaderName = "glow.glsl" }),
            Cube(4f, new Material(null, "White") { ShaderName = "broken.glsl" }),
            Ground()
        ];

        GameObject eye = View(new Vector3(0f, 1.5f, 9f), pitchDegrees: -5f);
        session.Render(eye, cubes);
        Frame row = session.Render(eye, cubes);

        using (new AssertionScope())
        {
            row.Count(Blue).Should().BeGreaterThan(40, "the material sets paint to blue");
            row.Count(Yellow).Should().BeGreaterThan(40, "the other material keeps the shader's default");
            row.Count(Green).Should().BeGreaterThan(40, "the lifted cube is unlit green");
            row.MeanRow(Green).Should().BeGreaterThan(row.MeanRow(Blue) + 10, "vertex() raised it");
            row.Count(Cyan).Should().BeGreaterThan(40, "surface() gives off cyan under the standard lighting");
            row.Count(Magenta).Should().BeGreaterThan(40, "a shader that does not compile draws magenta");
            row.Count(Red).Should().BeGreaterThan(40, "a material without a shader keeps the standard one");
            session.GlErrors.Should().BeEmpty();
        }

        // --- a terrain with a custom shader, and the meadow ----------------------------------------------------
        TerrainData data = new() { WorldSize = new Vector3(16f, 3f, 16f) };
        float[] heights = data.CopyHeights();
        for (int z = 0; z < data.Length; z++)
        {
            for (int x = 0; x < data.Width; x++)
            {
                float dx = x / (float)(data.Width - 1) - 0.75f;
                float dz = z / (float)(data.Length - 1) - 0.4f;
                heights[z * data.Width + x] = MathF.Max(0f, 1f - MathF.Sqrt(dx * dx + dz * dz) * 4f);
            }
        }

        data.SetHeights(heights);

        GameObject land = new("land");
        land.Transform.Position = new Vector3(-8f, 0f, -8f);
        TerrainComponent terrain = land.AddComponent(new TerrainComponent { TerrainData = data, ChunkSize = 8f });
        terrain.BaseColorFactor = new Vector4(0.05f, 0.25f, 0.05f, 1f);
        terrain.ShaderName = "splat.glsl";
        terrain.Rebuild();

        List<GameObject> scene = [];
        terrain.AppendRenderObjects(scene);
        Material grass = new(null, "White") { ShaderName = "Shaders/grass.glsl", DoubleSided = true };
        grass.SetShaderParameter("playerPosition", new Vector3(-3f, 0f, 2f));
        foreach (Mesh patch in LootopiaGrass.Build(4173, spot => spot.X > -1f || spot.X < -8f || MathF.Abs(spot.Z) > 8f))
        {
            scene.Add(Actor(patch, grass, Vector3.Zero, ShadowCastingMode.Off));
        }

        GameObject above = View(new Vector3(0f, 9f, 13f), pitchDegrees: -34f);
        session.Render(above, scene);
        Frame meadow = session.Render(above, scene);
        GameObject.DestroyImmediate(land);

        using (new AssertionScope())
        {
            meadow.Count(Red).Should().BeGreaterThan(100, "the splat shader paints high ground red");
            meadow.Count(Leafy).Should().BeGreaterThan(1500, "grass and low ground are green");
            session.Errors.Should().NotBeEmpty().And.OnlyContain(error => error.Contains("broken.glsl"));
            session.GlErrors.Should().BeEmpty();
        }
    }

    /// <summary>
    /// Seen from straight above, with the sun 45° up towards +x, so each cube shades the floor on its -x side. The
    /// floor is in the second cascade and the raised cube only in the first; the resting cube reaches the floor beside
    /// it only when the depth bias is small.
    /// </summary>
    [GpuFact]
    public void TheSunCastsShadowsAwayFromItself()
    {
        using Session session = new();
        session.Sun.AmbientStrength = 0.05f;
        session.Sun.GameObject.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 4f)
            * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2f);

        Material blue = new(null, "White") { BaseColorFactor = new Vector4(0.2f, 0.4f, 1f, 1f) };
        GameObject raised = Cube(0f, blue);
        raised.Transform.Position = new Vector3(0f, 3f, 0f);
        GameObject resting = Cube(0f, blue);
        resting.Transform.Position = new Vector3(0f, 0.5f, 3f);
        GameObject floor = Actor(Mesh.CreatePlane(20f), new Material(null, "White"), Vector3.Zero, ShadowCastingMode.Off);
        List<GameObject> scene = [raised, resting, floor];

        GameObject eye = View(new Vector3(0f, 12f, 0f), pitchDegrees: -90f);
        session.Render(eye, scene);
        Frame top = session.Render(eye, scene);
        Camera camera = eye.GetComponent<Camera>()!;

        int lit = top.Brightness(camera, new Vector3(3f, 0f, 0f));
        using (new AssertionScope())
        {
            top.Brightness(camera, new Vector3(-3f, 0f, 0f)).Should().BeLessThan(lit * 3 / 4, "the raised cube's shadow");
            top.Brightness(camera, new Vector3(-1f, 0f, 3f)).Should().BeLessThan(lit * 3 / 4, "the resting cube's shadow");
            top.Brightness(camera, new Vector3(1f, 0f, 3f)).Should().BeGreaterThan(lit * 3 / 4, "its sunny side");
            session.GlErrors.Should().BeEmpty();
        }
    }

    private static bool Blue(byte r, byte g, byte b) => b > 140 && r < 80 && g < 80;

    private static bool Yellow(byte r, byte g, byte b) => r > 140 && g > 140 && b < 80;

    private static bool Green(byte r, byte g, byte b) => g > 140 && r < 80 && b < 80;

    private static bool Cyan(byte r, byte g, byte b) => g > 140 && b > 140 && r < 110;

    private static bool Magenta(byte r, byte g, byte b) => r > 140 && b > 140 && g < 80;

    private static bool Red(byte r, byte g, byte b) => r > 60 && r > g * 1.6f && r > b * 1.6f;

    private static bool Leafy(byte r, byte g, byte b) => g > 50 && g > r * 1.25f && g > b * 1.25f;

    private static void Depth(string vertexStage, CustomShaderSource source)
    {
        if (!source.HasVertex)
        {
            return;
        }

        string vertex = File.ReadAllText(EditorResources.Find($"Shaders/{vertexStage}")!);
        string fragment = File.ReadAllText(EditorResources.Find("Shaders/shadow.frag")!);
        using ShaderProgram program = new(source.Compose(vertex, ShaderStageKind.Vertex), fragment);
    }

    private static GameObject Actor(Mesh mesh, Material material, Vector3 position, ShadowCastingMode shadows)
    {
        GameObject gameObject = new("object");
        gameObject.Transform.Position = position;
        gameObject.AddComponent(new MeshRenderer
        {
            Mesh = mesh,
            MeshName = string.Empty,
            Material = material,
            CastShadows = shadows
        });
        return gameObject;
    }

    private static GameObject Cube(float x, Material material) =>
        Actor(Mesh.CreateCube(), material, new Vector3(x, 0.5f, 0f), ShadowCastingMode.On);

    private static GameObject Ground() => Actor(
        Mesh.CreatePlane(20f),
        new Material(null, "White") { BaseColorFactor = new Vector4(0.1f, 0.1f, 0.1f, 1f) },
        Vector3.Zero,
        ShadowCastingMode.Off);

    private static GameObject View(Vector3 position, float pitchDegrees)
    {
        GameObject gameObject = new("camera");
        gameObject.Transform.Position = position;
        gameObject.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitchDegrees * MathF.PI / 180f);
        gameObject.AddComponent(new Camera { FieldOfView = 60f });
        return gameObject;
    }

    private static string RepositoryFile(params string[] parts)
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string candidate = Path.Combine([directory.FullName, .. parts]);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"Could not find {Path.Combine(parts)} from the test binary.");
    }

    /// <summary>One picture, bottom row first as OpenGL keeps it.</summary>
    private sealed record Frame(byte[] Pixels)
    {
        public int Count(Func<byte, byte, byte, bool> matches) => Rows(matches).Count();

        public double MeanRow(Func<byte, byte, byte, bool> matches) => Rows(matches).DefaultIfEmpty(0).Average();

        /// <summary>The summed colour of the pixel a point in the world lands on.</summary>
        public int Brightness(Camera camera, Vector3 point)
        {
            Matrix4x4 viewProjection = camera.GetViewMatrix() * camera.GetProjectionMatrix((float)Width / Height);
            Vector4 clip = Vector4.Transform(new Vector4(point, 1f), viewProjection);
            int x = (int)((clip.X / clip.W * 0.5f + 0.5f) * Width);
            int y = (int)((clip.Y / clip.W * 0.5f + 0.5f) * Height);
            int i = ((y * Width) + x) * 4;

            return Pixels[i] + Pixels[i + 1] + Pixels[i + 2];
        }

        private IEnumerable<int> Rows(Func<byte, byte, byte, bool> matches)
        {
            for (int i = 0; i < Width * Height; i++)
            {
                if (matches(Pixels[i * 4], Pixels[i * 4 + 1], Pixels[i * 4 + 2]))
                {
                    yield return i / Width;
                }
            }
        }
    }

    /// <summary>A hidden window's context, a renderer on it, a throwaway project and the errors logged meanwhile.</summary>
    private sealed class Session : IDisposable
    {
        private readonly string _project = Directory.CreateTempSubdirectory().FullName;
        private readonly string? _previousProject = ProjectFiles.ProjectRoot;
        private readonly NativeWindow _window;
        private readonly OpenTKResourceManager _resources;
        private readonly OpenTKRenderer _renderer;
        private readonly Light _sun;

        public Session()
        {
            // xunit runs tests off the process' main thread, which GLFW on Linux does not mind.
            GLFWProvider.CheckForMainThread = false;
            _window = new NativeWindow(new NativeWindowSettings
            {
                ClientSize = new global::OpenTK.Mathematics.Vector2i(Width, Height),
                StartVisible = false
            });
            _window.MakeCurrent();
            _resources = new OpenTKResourceManager();
            _resources.LoadInitialAssets();
            _renderer = new OpenTKRenderer(null, _resources, renderImGui: false);

            GameObject sun = new("sun");
            sun.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f)
                * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.9f);
            _sun = sun.AddComponent(new Light { Type = LightType.Directional, Intensity = 2f, AmbientStrength = 0.4f });

            ProjectFiles.ProjectRoot = _project;
            CustomShaderLibrary.Clear();
            Logger.OnMessageLogged += Collect;
        }

        public Light Sun => _sun;

        public List<string> Errors { get; } = [];

        public List<string> GlErrors { get; } = [];

        public void Write(string path, string code)
        {
            string file = Path.Combine(_project, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, code);
        }

        public Frame Render(GameObject eye, List<GameObject> objects)
        {
            // A debug build of the renderer prints the GL error of each draw, which also clears it.
            TextWriter console = Console.Out;
            using StringWriter printed = new();
            Console.SetOut(printed);
            try
            {
#pragma warning disable CS0612 // The renderer's frame entry point is marked obsolete and is what every host calls.
                _renderer.RenderFrame(eye.GetComponent<Camera>()!, null!, null, objects, [_sun], null!, Width, Height, 1f);
#pragma warning restore CS0612
            }
            finally
            {
                Console.SetOut(console);
            }

            GlErrors.AddRange(printed.ToString()
                .Split('\n', StringSplitOptions.TrimEntries)
                .Where(line => line.Contains("[OpenGL Error]")));
            for (ErrorCode error = GL.GetError(); error != ErrorCode.NoError; error = GL.GetError())
            {
                GlErrors.Add($"After the frame: {error}");
            }

            byte[] pixels = new byte[Width * Height * 4];
            GL.BindTexture(TextureTarget.Texture2D, _renderer.GetSceneTextureHandle().ToInt32());
            GL.GetTexImage(TextureTarget.Texture2D, 0, PixelFormat.Rgba, PixelType.UnsignedByte, pixels);
            GL.BindTexture(TextureTarget.Texture2D, 0);
            return new Frame(pixels);
        }

        public void Dispose()
        {
            Logger.OnMessageLogged -= Collect;
            ProjectFiles.ProjectRoot = _previousProject;
            CustomShaderLibrary.Clear();
            _renderer.Dispose();
            _resources.Dispose();
            _window.Dispose();
            Directory.Delete(_project, recursive: true);
        }

        private void Collect(LogMessage message)
        {
            if (message.Level == LogLevel.Error)
            {
                Errors.Add(message.Message);
            }
        }
    }
}
