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
using Overcore.Serialization;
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
        string grassCode = File.ReadAllText(RepositoryFile(
            "src", "Overcore", "Resources", "ProjectTemplates", "lootopia", "Shaders", "grass.glsl"));
        session.Write("Shaders/grass.glsl", grassCode);

        // Every pipeline, the skinned ones included, which nothing below draws — and the instanced twin,
        // through which script instances (the meadow below) draw.
        using (OpenGLSceneProgram skinned = new("Shaders/skin.vert", "Shaders/skin.frag", "skinning"))
        using (OpenGLSceneProgram plain = new("Shaders/scene.vert", "Shaders/scene.frag", "scene"))
        using (OpenGLSceneProgram plainInstanced = OpenGLSceneProgram.CreateInstanced("Shaders/scene.vert", "Shaders/scene.frag"))
        {
            foreach (string code in new[] { CustomShaderSource.Template, Paint, Lift, Glow, Splat, grassCode })
            {
                CustomShaderSource source = CustomShaderSource.Parse(code);
                using OpenGLSceneProgram skinnedVariant = skinned.Variant(source);
                using OpenGLSceneProgram plainVariant = plain.Variant(source);
                using OpenGLSceneProgram instancedVariant = plainInstanced.Variant(source, instanced: true);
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
            Cube(6f, new Material(null, string.Empty)), // no texture at all, as most code-built materials are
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
            row.Brightness(eye.GetComponent<Camera>()!, new Vector3(6f, 0.5f, 0.5f)).Should()
                .BeGreaterThan(450, "a material without a texture draws its colour, here white");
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
        (Mesh tuft, Matrix4x4[] placements, Vector4[] tints) =
            LootopiaGrass.Build(4173, spot => spot.X > -1f || spot.X < -8f || MathF.Abs(spot.Z) > 8f);

        GameObject above = View(new Vector3(0f, 9f, 13f), pitchDegrees: -34f);
        // Script instances are consumed by the frame that draws them, so queue the meadow before each render.
        Graphics.DrawMeshInstanced(tuft, grass, placements, tints);
        session.Render(above, scene);
        Graphics.DrawMeshInstanced(tuft, grass, placements, tints);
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
    /// The island is made by a script at run time, so only a picture says whether what it made is drawn. This loads
    /// the template and draws the scene's object list, as the editor and the runtime do.
    /// </summary>
    [GpuFact]
    public void TheLootopiaTemplateShowsItsIslandAndItsPlayer()
    {
        using Session session = new();
        ProjectFiles.ProjectRoot = RepositoryFile(
            "src", "Overcore", "Resources", "ProjectTemplates", "lootopia", "project.yaml")[..^"project.yaml".Length];
        SceneLoader loader = new(session.Resources);
        ComponentDeserializer.RegisterFactories(loader, session.Resources);
        using SceneManager scenes = new(enableAudioOutput: false) { SceneLoader = loader };
        Scene scene = new("Scenes/Main.yaml", loader.LoadScene("Scenes/Main.yaml"));
        scenes.OpenScene(scene);
        scenes.Start();
        session.Lights.Clear();
        session.Lights.AddRange(scene.Lights);
        session.Fog = scene.Fog;
        GameObject eye = View(new Vector3(0f, 3f, 7f), pitchDegrees: -18f);

        // Terrain chunks live outside the authored scene graph: like Engine, submit the roots plus the
        // runtime chunk objects, after the per-frame terrain sync that registers them.
        global::Overcore.Terrain.TerrainRuntime.SetSceneObjects(scene, scene.GameObjects);
        global::Overcore.Terrain.TerrainRuntime.SyncDirty();
        List<GameObject> frameObjects =
        [
            .. scenes.GameObjects,
            .. global::Overcore.Terrain.TerrainRuntime.RenderObjectsForFrame(),
        ];

        session.Render(eye, frameObjects);
        Frame island = session.Render(eye, frameObjects);

        // TEMPORARY diagnostic (removed once the cause is pinned).
        {
            var hist = new Dictionary<(int, int, int), int>();
            for (int i = 0; i < island.Pixels.Length; i += 4)
            {
                var k = (island.Pixels[i] / 32, island.Pixels[i + 1] / 32, island.Pixels[i + 2] / 32);
                hist[k] = hist.GetValueOrDefault(k) + 1;
            }

            string top = string.Join(", ", hist.OrderByDescending(kv => kv.Value).Take(8)
                .Select(kv => $"{kv.Key}={kv.Value}"));
            int Mid(int row) => ((row * Width) + Width / 2) * 4;
            string px = $"bottomMid=({island.Pixels[Mid(Height - 5)]},{island.Pixels[Mid(Height - 5) + 1]},{island.Pixels[Mid(Height - 5) + 2]}) " +
                $"center=({island.Pixels[Mid(Height / 2)]},{island.Pixels[Mid(Height / 2) + 1]},{island.Pixels[Mid(Height / 2) + 2]})";
            GameObject chunk0 = frameObjects[^1];
            Assert.Fail(
                $"frameObjects={frameObjects.Count} " +
                $"chunk0='{chunk0.Name}' active={chunk0.ActiveInHierarchy} pos={chunk0.Transform.WorldPosition} " +
                $"{px} errors=[{string.Join(" | ", session.Errors.Take(2))}] top=[{top}]");
        }

        // The capsule and its gun stand in until the mannequin has loaded; take them away to see the mannequin.
        GameObject player = scene.GameObjects.First(o => o.Name == "Player");
        foreach (Transform child in player.Transform.Children.Where(c => c.GameObject.Name is "Body" or "Gun"))
        {
            child.GameObject.SetActive(false);
        }

        Frame withPlayer = session.Render(eye, frameObjects);
        player.SetActive(false);
        Frame without = session.Render(eye, frameObjects);

        using (new AssertionScope())
        {
            // Paler under this sun than Leafy allows, and still greener than the grey sky above it.
            island.Count((r, g, b) => g > r + 8 && g > b + 15).Should()
                .BeGreaterThan(Width * Height / 4, "the ground fills the lower half");
            withPlayer.Differences(without).Should().BeGreaterThan(60, "the mannequin stands in front of the camera");
        }
    }

    /// <summary>
    /// macOS allows a fragment stage 16 samplers, which the lit shading fills by itself, so a lit shader that has
    /// textures gives up probe blending to link there.
    /// </summary>
    [GpuFact]
    public void ALitShaderWithTexturesFitsSixteenSamplers()
    {
        using Session session = new();
        CustomShaderSource source = CustomShaderSource.Parse(
            """
            uniform sampler2D a;
            uniform sampler2D b;
            uniform sampler2D c;
            uniform sampler2D d;
            void surface(inout Surface s)
            {
                s.albedo *= texture(a, s.uv).rgb * texture(b, s.uv).rgb * texture(c, s.uv).rgb * texture(d, s.uv).rgb;
            }
            """);

        foreach (string stage in new[] { "scene", "skin" })
        {
            using OpenGLSceneProgram standard = new($"Shaders/{stage}.vert", $"Shaders/{stage}.frag", stage);
            using OpenGLSceneProgram variant = standard.Variant(source, fragmentSamplers: 16);

            List<string> samplers = FragmentSamplers(variant.Handle);

            // The variant's own budget is the lit stage's plus its four, so the lit stage has to be inside 16 for the
            // single-probe trade to be enough: that is the number OpenGLSceneProgram.Variant compares against.
            FragmentSamplers(standard.Handle).Count.Should().BeLessThanOrEqualTo(17, "the lit stages' own sixteen samplers plus the Forward+ tiled table, which only links where a seventeenth unit exists");
            samplers.Should().Contain("a").And.Contain("d");
            samplers.Count.Should().BeLessThanOrEqualTo(16);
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

    /// <summary>
    /// The capture comparison against a real driver, both halves of it: two renders of one scene are one picture within
    /// the noise floor, and the same scene with its sun taken away is not.
    /// </summary>
    /// <remarks>
    /// The change is the light, not a transform: a renderer keeps the state it drew an object with, so a scene
    /// comparison is entitled to assume two scenes are two scenes and not that moving one object in place of another
    /// re-uploads everything. Taking the sun away changes every lit pixel, which is the coarsest change there is and the
    /// one a comparison must never miss.
    /// </remarks>
    [GpuFact]
    public void TwoRendersOfOneSceneCompareEqualAndASceneWithoutItsSunDoesNot()
    {
        using Session session = new();
        Material grey = new(null, "White") { BaseColorFactor = new Vector4(0.5f, 0.5f, 0.5f, 1f) };
        GameObject cube = Cube(0f, grey);
        cube.Transform.Position = new Vector3(0f, 1f, 0f);
        GameObject floor = Actor(Mesh.CreatePlane(20f), new Material(null, "White"), Vector3.Zero, ShadowCastingMode.Off);
        List<GameObject> scene = [cube, floor];

        // Straight down from above the cube, the view the sun-shadow test uses: the frame is floor and cube, so it is
        // the lighting that changes and not whether anything is in shot at all.
        GameObject eye = View(new Vector3(0f, 12f, 0f), pitchDegrees: -90f);

        // The first frame of a session is a warm-up (shader compiles, shadow maps, exposure); a captured reference is
        // the steady state, so the comparison is too.
        session.Render(eye, scene);
        Frame first = session.Render(eye, scene);
        Frame second = session.Render(eye, scene);

        ImageDiff same = SnapshotDiff.Compare(first.Pixels, second.Pixels, Width, Height);
        same.Same.Should().BeTrue($"two renders of one scene are one picture: {SnapshotDiff.Describe(same)}");

        session.Lights.Clear();
        session.Render(eye, scene);
        Frame unlit = session.Render(eye, scene);

        ImageDiff changed = SnapshotDiff.Compare(first.Pixels, unlit.Pixels, Width, Height);
        using (new AssertionScope())
        {
            changed.Differing.Should().BeGreaterThan(Width * Height / 4, "the sun was on every lit pixel");
            changed.WorstDelta.Should().BeGreaterThan(16f, "and not by a rounding error");
            changed.WorstX.Should().BeInRange(0, Width - 1);
            changed.WorstY.Should().BeInRange(0, Height - 1);
            SnapshotDiff.Highlight(first.Pixels, unlit.Pixels, Width, Height).Should().HaveCount(Width * Height * 4);
            session.GlErrors.Should().BeEmpty();
        }
    }

    /// <summary>
    /// A spot light 45° up towards +x, seen from straight above. The resting cube's shadow has to reach its foot, which
    /// a bias of centimetres allows and one of half a metre does not.
    /// </summary>
    [GpuFact]
    public void ASpotLightShadowsFromTheFootWithoutAcne()
    {
        using Session session = new();
        Light lamp = Lamp(LightType.Spot, new Vector3(6f, 6f, 0f), range: 20f, intensity: 8f);
        lamp.InnerConeAngle = 35f;
        lamp.OuterConeAngle = 40f;
        lamp.GameObject!.Transform.LookAt(Vector3.Zero);

        GameObject raised = Cube(0f, Dim());
        raised.Transform.Position = new Vector3(2f, 3f, -2f);
        GameObject resting = Cube(0f, Dim());

        (Frame shadowed, Frame open, Camera camera) = LampOverFloor(session, lamp, raised, resting);

        using (new AssertionScope())
        {
            Kept(shadowed, open, camera, new(-2f, 0f, -4f)).Should().BeLessThan(0.3, "the raised cube's shadow");
            Kept(shadowed, open, camera, new(-0.75f, 0f, 0f)).Should().BeLessThan(0.3, "the resting cube's, at its foot");
            Kept(shadowed, open, camera, new(0.75f, 0f, 0f)).Should().BeGreaterThan(0.95, "its lit side");
            Changed(shadowed, open, camera, new(1f, 0f, 1f), new(3f, 0f, 3f)).Should().Be(0, "no acne nearby");
            Changed(shadowed, open, camera, new(-6f, 0f, 1f), new(-3f, 0f, 3f)).Should().Be(0, "nor far off, at a slant");
            session.GlErrors.Should().BeEmpty();
        }
    }

    /// <summary>
    /// Twelve point lamps in a row over a floor, seen from straight above. The old per-type uniform arrays stopped
    /// at four points; the twelfth lamp in the frame's list has to light the patch under it — bright with all
    /// twelve in the list, dark when only the first eight are. Ranges are short, so the first eight cannot reach
    /// the twelfth lamp's patch at all.
    /// </summary>
    [GpuFact]
    public void MoreThanEightLocalLightsCanLightTheScene()
    {
        using Session session = new();
        GameObject floor = Actor(Mesh.CreatePlane(20f),
            new Material(null, "White") { DoubleSided = true, RoughnessFactor = 1f }, Vector3.Zero,
            ShadowCastingMode.Off);
        GameObject eye = View(new Vector3(0f, 12f, 0f), pitchDegrees: -90f);
        Camera camera = eye.GetComponent<Camera>()!;

        var lamps = new List<Light>();
        for (int i = 0; i < 12; i++)
        {
            Light lamp = Lamp(LightType.Point, new Vector3(-5.5f + i, 1f, 0f), range: 3f, intensity: 10f);
            lamp.Shadows = ShadowType.None;
            lamps.Add(lamp);
        }

        session.Lights.Clear();
        session.Lights.AddRange(lamps);
        session.Render(eye, [floor]);
        Frame allTwelve = session.Render(eye, [floor]);

        session.Lights.Clear();
        session.Lights.AddRange(lamps.Take(8));
        session.Render(eye, [floor]);
        Frame firstEight = session.Render(eye, [floor]);

        var firstPatch = new Vector3(-5.5f, 0f, 0f);
        var twelfthPatch = new Vector3(5.5f, 0f, 0f);
        int twelfthAll = allTwelve.Brightness(camera, twelfthPatch);
        int twelfthFirst = firstEight.Brightness(camera, twelfthPatch);

        using (new AssertionScope())
        {
            firstEight.Brightness(camera, firstPatch).Should().BeGreaterThan(150, "the first lamp lights its own patch");
            twelfthAll.Should().BeGreaterThan(150, "the twelfth lamp lights its patch");
            twelfthFirst.Should().BeLessThan(twelfthAll / 3, "the first eight lamps cannot reach the twelfth patch");
            session.GlErrors.Should().BeEmpty();
        }
    }

    /// <summary>The same for a point light, whose shadows fall on the floor through its -x and -y faces.</summary>
    [GpuFact]
    public void APointLightShadowsFromTheFootWithoutAcne()
    {
        using Session session = new();
        Light lamp = Lamp(LightType.Point, new Vector3(6f, 2f, 0f), range: 10f, intensity: 5f);

        GameObject resting = Cube(0f, Dim());
        resting.Transform.Position = new Vector3(3f, 0.5f, 0f);
        GameObject hanging = Cube(0f, Dim());
        hanging.Transform.Position = new Vector3(5.5f, 1f, -0.5f);
        hanging.Transform.Scale = new Vector3(0.5f, 0.5f, 0.5f);

        (Frame shadowed, Frame open, Camera camera) = LampOverFloor(session, lamp, resting, hanging);

        using (new AssertionScope())
        {
            Kept(shadowed, open, camera, new(2.25f, 0f, 0f)).Should().BeLessThan(0.3, "the resting cube's, at its foot");
            Kept(shadowed, open, camera, new(5f, 0f, -1f)).Should().BeLessThan(0.3, "the hanging cube's, below the light");
            Kept(shadowed, open, camera, new(4.2f, 0f, 0f)).Should().BeGreaterThan(0.95, "the resting cube's lit side");
            Changed(shadowed, open, camera, new(1f, 0f, 1.5f), new(5f, 0f, 3f)).Should().Be(0, "no acne");
            session.GlErrors.Should().BeEmpty();
        }
    }

    /// <summary>
    /// A two-sided floor under a low sun, out to the fourth cascade, where one texel spans a long way in depth. Front
    /// faces cannot be culled from it, so it is in the map it reads and has to be kept from shading itself.
    /// </summary>
    [GpuFact]
    public void ATwoSidedFloorDoesNotShadeItselfFarAway()
    {
        using Session session = new();
        session.Sun.AmbientStrength = 0.05f;
        float elevation = 20f * MathF.PI / 180f;
        session.Sun.GameObject!.Transform.LookAt(new Vector3(-MathF.Cos(elevation), -MathF.Sin(elevation), 0f));
        GameObject floor = Actor(Mesh.CreatePlane(600f), new Material(null, "White") { DoubleSided = true },
            Vector3.Zero, ShadowCastingMode.On);

        GameObject eye = View(new Vector3(0f, 30f, 0f), pitchDegrees: -15f);
        Camera camera = eye.GetComponent<Camera>()!;
        camera.FarClipPlane = 500f;
        session.Sun.Shadows = ShadowType.None;
        session.Render(eye, [floor]);
        Frame open = session.Render(eye, [floor]);
        session.Sun.Shadows = ShadowType.Soft;
        session.Render(eye, [floor]);
        Frame shadowed = session.Render(eye, [floor]);

        using (new AssertionScope())
        {
            open.Brightness(camera, new Vector3(0f, 0f, -100f)).Should().BeGreaterThan(300, "the sun lights the floor");
            shadowed.Differences(open).Should().Be(0);
            session.GlErrors.Should().BeEmpty();
        }
    }

    /// <summary>A linked program's samplers, less the vertex stage's bone palette.</summary>
    private static List<string> FragmentSamplers(int program)
    {
        GL.GetProgram(program, GetProgramParameterName.ActiveUniforms, out int count);
        List<string> samplers = [];
        for (int i = 0; i < count; i++)
        {
            string name = GL.GetActiveUniform(program, i, out _, out ActiveUniformType type);
            if (type.ToString().Contains("Sampler", StringComparison.Ordinal) && name != "uBoneTexture")
            {
                samplers.Add(name);
            }
        }

        return samplers;
    }

    private static Material Dim() => new(null, "White") { BaseColorFactor = new Vector4(0.3f, 0.3f, 0.3f, 1f) };

    private static Light Lamp(LightType type, Vector3 position, float range, float intensity)
    {
        GameObject gameObject = new("lamp");
        gameObject.Transform.Position = position;
        return gameObject.AddComponent(new Light { Type = type, Range = range, Intensity = intensity });
    }

    /// <summary>
    /// One lamp over a two-sided floor that casts, so the floor is in the map it reads, seen from straight above with the
    /// lamp's shadows and without them.
    /// </summary>
    private static (Frame Shadowed, Frame Open, Camera Camera) LampOverFloor(
        Session session, Light lamp, params GameObject[] cubes)
    {
        GameObject floor = Actor(Mesh.CreatePlane(20f),
            new Material(null, "White") { DoubleSided = true, RoughnessFactor = 1f }, Vector3.Zero,
            ShadowCastingMode.On);
        List<GameObject> scene = [floor, .. cubes];
        GameObject eye = View(new Vector3(0f, 12f, 0f), pitchDegrees: -90f);
        session.Lights.Clear();
        session.Lights.Add(lamp);

        lamp.Shadows = ShadowType.None;
        session.Render(eye, scene);
        Frame open = session.Render(eye, scene);
        lamp.Shadows = ShadowType.Soft;
        session.Render(eye, scene);
        Frame shadowed = session.Render(eye, scene);

        return (shadowed, open, eye.GetComponent<Camera>()!);
    }

    /// <summary>How much of its unshadowed light a point keeps: 1 when nothing shades it.</summary>
    private static double Kept(Frame shadowed, Frame open, Camera camera, Vector3 point)
    {
        int unshadowed = open.Brightness(camera, point);
        unshadowed.Should().BeGreaterThan(90, $"the light reaches {point}");
        return shadowed.Brightness(camera, point) / (double)unshadowed;
    }

    /// <summary>How many points of a patch of floor the shadows changed.</summary>
    private static int Changed(Frame shadowed, Frame open, Camera camera, Vector3 from, Vector3 to)
    {
        int changed = 0;
        for (float x = from.X; x <= to.X; x += 0.05f)
        {
            for (float z = from.Z; z <= to.Z; z += 0.05f)
            {
                Vector3 point = new(x, 0f, z);
                if (Math.Abs(shadowed.Brightness(camera, point) - open.Brightness(camera, point)) > 9)
                {
                    changed++;
                }
            }
        }

        return changed;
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

        /// <summary>How many pixels differ from another picture's by more than rounding.</summary>
        public int Differences(Frame other) => Enumerable.Range(0, Width * Height).Count(i =>
            Math.Abs(Sum(i * 4) - other.Sum(i * 4)) > 9);

        /// <summary>The summed colour of the pixel a point in the world lands on.</summary>
        public int Brightness(Camera camera, Vector3 point)
        {
            Matrix4x4 viewProjection = camera.GetViewMatrix() * camera.GetProjectionMatrix((float)Width / Height);
            Vector4 clip = Vector4.Transform(new Vector4(point, 1f), viewProjection);
            int x = (int)((clip.X / clip.W * 0.5f + 0.5f) * Width);
            int y = (int)((clip.Y / clip.W * 0.5f + 0.5f) * Height);
            return Sum(((y * Width) + x) * 4);
        }

        private int Sum(int i) => Pixels[i] + Pixels[i + 1] + Pixels[i + 2];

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
            Lights = [_sun];

            ProjectFiles.ProjectRoot = _project;
            CustomShaderLibrary.Clear();
            Logger.OnMessageLogged += Collect;
        }

        public Light Sun => _sun;

        public OpenTKResourceManager Resources => _resources;

        public SceneFog? Fog { get; set; }

        /// <summary>The lights the next frames are drawn with: the sun, unless a test changes them.</summary>
        public List<Light> Lights { get; }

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
                _renderer.RenderFrame(eye.GetComponent<Camera>()!, null!, Fog, objects, Lights, null!, Width, Height, 1f);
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
