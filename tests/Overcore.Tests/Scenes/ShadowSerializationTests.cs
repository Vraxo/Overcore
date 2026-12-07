using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Rendering.Shadows;
using Overcore.Serialization;
using Xunit;

namespace Overcore.Tests.Scenes;

/// <summary>
/// The shadow settings through a real save and a real load.
/// </summary>
/// <remarks>
/// <para>
/// Written because two of these properties were silently lost in the first cut of the feature and nothing failed:
/// <see cref="Shadows"/> had no factory registered, so a scene containing one refused to load, and
/// <see cref="MeshRenderer.CastShadows"/> went through a dedicated serializer that wrote only the mesh and the material,
/// so a saved "off" came back "on". A file that says one thing while the running scene does another is the failure mode
/// that costs an afternoon, and it is invisible to a unit test that never round-trips.
/// </para>
/// </remarks>
public class ShadowSerializationTests
{
    private static SceneLoader Loader()
    {
        SceneLoader loader = new(null!);

        // A real resource source, not null: the MeshRenderer factory asks it for the mesh and the texture by name, so a
        // null here is a NullReferenceException inside the loader rather than a test failure with a message.
        ComponentDeserializer.RegisterFactories(loader, new TestResources());

        return loader;
    }

    /// <summary>
    /// Hands back one shared mesh and one shared texture for any name asked for.
    /// </summary>
    /// <remarks>
    /// Any name, rather than only "triangle", because the loader asks for the names the file records and this test is
    /// about the properties beside them. A stub that served one exact name would turn a rename into an unrelated
    /// failure.
    /// </remarks>
    private sealed class TestResources : IResourceManager
    {
        private readonly Mesh _mesh = Triangle();
        private readonly ITexture _texture = new FakeTexture();

        public void LoadInitialAssets() { }

        public Mesh GetMesh(string name) => _mesh;

        public ITexture GetTexture(string name) => _texture;

        public Skybox GetSkybox(string name) => new(new FakeTexture(), name);

        public AudioClip GetAudioClip(string name) => throw new NotSupportedException("No shadow test loads audio.");

        public void Dispose() { }
    }

    [Fact]
    public void PbrMaterialInputsSurviveASaveAndALoad()
    {
        GameObject gameObject = new("material");
        gameObject.AddComponent(new MeshRenderer
        {
            Mesh = Triangle(),
            MeshName = "triangle",
            Material = new Material(new FakeTexture(), "Albedo.png")
            {
                AlphaMode = MaterialAlphaMode.Blend,
                AlphaCutoff = 0.25f,
                TextureOffset = new System.Numerics.Vector2(0.1f, 0.2f),
                TextureRotation = 0.7f,
                TextureCoordinate = 1,
                MetallicRoughnessTextureCoordinate = 1,
                NormalTextureCoordinate = 1,
                TextureData = [137, 80, 78, 71],
                MetallicRoughnessTextureData = [1, 2, 3, 4],
                BaseColorFactor = new System.Numerics.Vector4(0.8f, 0.6f, 0.4f, 0.75f),
                MetallicFactor = 0.65f,
                RoughnessFactor = 0.27f,
                MetallicRoughnessTextureName = "MetalRough.png",
                MetallicRoughnessTextureTiling = new System.Numerics.Vector2(2f, 3f),
                MetallicRoughnessTextureOffset = new System.Numerics.Vector2(0.2f, 0.4f),
                MetallicRoughnessTextureRotation = 0.3f,
                NormalTextureName = "Normal.png",
                NormalTextureTiling = new System.Numerics.Vector2(0.5f, 0.75f),
                NormalTextureOffset = new System.Numerics.Vector2(0.05f, 0.15f),
                NormalTextureRotation = -0.2f,
                NormalScale = 0.7f,
                OcclusionTextureName = "AO.png",
                OcclusionStrength = 0.4f,
                EmissiveTextureName = "Emission.png",
                EmissiveColor = new System.Numerics.Vector3(1.2f, 0.5f, 0.1f),
                EmissiveStrength = 2.2f
            }
        });

        string yaml = new SceneSerializer().SerializeSceneToString([gameObject]);
        yaml.Should().Contain("MetallicFactor").And.Contain("RoughnessFactor").And.Contain("BaseColorFactor");
        MeshRenderer loaded = Loader().LoadSceneFromYaml(yaml)[0].GetComponent<MeshRenderer>()!;

        loaded.Material.AlphaMode.Should().Be(MaterialAlphaMode.Blend);
        loaded.Material.AlphaCutoff.Should().BeApproximately(0.25f, 0.001f);
        loaded.Material.TextureOffset.Should().Be(new System.Numerics.Vector2(0.1f, 0.2f));
        loaded.Material.TextureRotation.Should().BeApproximately(0.7f, 0.001f);
        loaded.Material.TextureCoordinate.Should().Be(1);
        loaded.Material.MetallicRoughnessTextureCoordinate.Should().Be(1);
        loaded.Material.NormalTextureCoordinate.Should().Be(1);
        loaded.Material.TextureData.Should().Equal(new byte[] { 137, 80, 78, 71 });
        loaded.Material.MetallicRoughnessTextureData.Should().Equal(new byte[] { 1, 2, 3, 4 });
        loaded.Material.BaseColorFactor.Should().Be(new System.Numerics.Vector4(0.8f, 0.6f, 0.4f, 0.75f));
        loaded.Material.MetallicFactor.Should().BeApproximately(0.65f, 0.001f);
        loaded.Material.RoughnessFactor.Should().BeApproximately(0.27f, 0.001f);
        loaded.Material.MetallicRoughnessTextureName.Should().Be("MetalRough.png");
        loaded.Material.MetallicRoughnessTextureTiling.Should().Be(new System.Numerics.Vector2(2f, 3f));
        loaded.Material.MetallicRoughnessTextureOffset.Should().Be(new System.Numerics.Vector2(0.2f, 0.4f));
        loaded.Material.MetallicRoughnessTextureRotation.Should().BeApproximately(0.3f, 0.001f);
        loaded.Material.NormalTextureName.Should().Be("Normal.png");
        loaded.Material.NormalTextureTiling.Should().Be(new System.Numerics.Vector2(0.5f, 0.75f));
        loaded.Material.NormalTextureOffset.Should().Be(new System.Numerics.Vector2(0.05f, 0.15f));
        loaded.Material.NormalTextureRotation.Should().BeApproximately(-0.2f, 0.001f);
        loaded.Material.NormalScale.Should().BeApproximately(0.7f, 0.001f);
        loaded.Material.OcclusionTextureName.Should().Be("AO.png");
        loaded.Material.OcclusionStrength.Should().BeApproximately(0.4f, 0.001f);
        loaded.Material.EmissiveTextureName.Should().Be("Emission.png");
        loaded.Material.EmissiveColor.Should().Be(new System.Numerics.Vector3(1.2f, 0.5f, 0.1f));
        loaded.Material.EmissiveStrength.Should().BeApproximately(2.2f, 0.001f);
    }

    [Fact]
    public void AdditionalSubmeshMaterialsSurviveASaveAndALoad()
    {
        Material first = new(new FakeTexture(), "First.png") { MetallicFactor = 0.1f };
        Material second = new(new FakeTexture(), "Second.png")
        {
            BaseColorFactor = new System.Numerics.Vector4(0.2f, 0.8f, 0.3f, 1f),
            MetallicFactor = 0.9f,
            DoubleSided = true
        };
        GameObject gameObject = new("multi-material");
        gameObject.AddComponent(new MeshRenderer
        {
            Mesh = Triangle(),
            MeshName = "triangle",
            Material = first,
            Materials = [first, second]
        });

        string yaml = new SceneSerializer().SerializeSceneToString([gameObject]);
        yaml.Should().Contain("Materials:").And.Contain("Second.png");
        MeshRenderer loaded = Loader().LoadSceneFromYaml(yaml)[0].GetComponent<MeshRenderer>()!;

        loaded.Materials.Should().HaveCount(2);
        loaded.GetMaterial(0).TextureName.Should().Be("First.png");
        loaded.GetMaterial(1).TextureName.Should().Be("Second.png");
        loaded.GetMaterial(1).MetallicFactor.Should().BeApproximately(0.9f, 0.001f);
        loaded.GetMaterial(1).DoubleSided.Should().BeTrue();
    }

    [Fact]
    public void AShadowsComponentSurvivesASaveAndALoad()
    {
        GameObject gameObject = new("settings");
        gameObject.AddComponent(new Shadows { Distance = 220f, Cascades = 2 });

        string yaml = new SceneSerializer().SerializeSceneToString([gameObject]);
        List<GameObject> loaded = Loader().LoadSceneFromYaml(yaml);

        Shadows shadows = loaded[0].GetComponent<Shadows>()!;

        shadows.Distance.Should().Be(220f);
        shadows.Cascades.Should().Be(2);

        // Splits is [HideInInspector] and therefore never written; the Cascades setter has to rebuild it, which is the
        // property that makes a fresh instance compare equal to a loaded one.
        shadows.Splits.Should().Equal(CascadeSplits.Derive(2));
        shadows.FarDepths().Should().Equal(220f * (1f / 3f), 220f);
    }

    [Fact]
    public void AHandTunedSplitSurvivesASaveAndALoad()
    {
        // The property this whole round-trip exists for, and the one that could not work while Splits was hidden: a
        // hidden property is never written and never read, so the promise in docs/shadows.md §2.3 had no code path
        // behind it and CascadeSplits.Sanitize's repair could only ever run in a unit test.
        GameObject gameObject = new("settings");
        gameObject.AddComponent(new Shadows { Distance = 200f, Cascades = 4, Splits = [0.1f, 0.25f, 0.55f] });

        string yaml = new SceneSerializer().SerializeSceneToString([gameObject]);

        yaml.Should().Contain("Splits");

        Shadows shadows = Loader().LoadSceneFromYaml(yaml)[0].GetComponent<Shadows>()!;

        shadows.Cascades.Should().Be(4);
        shadows.Splits.Should().HaveCount(3);

        // The depths those fractions describe, so the assertion is about the cascade schedule rather than only about
        // three floats that happen to be stored.
        float[] far = shadows.FarDepths();

        far[0].Should().BeApproximately(20f, 0.01f);
        far[1].Should().BeApproximately(50f, 0.01f);
        far[2].Should().BeApproximately(110f, 0.01f);
        far[3].Should().Be(200f, "the last cascade always ends at the distance");

        // And that it is the author's list rather than the derived 10 / 30 / 70 / 150.
        shadows.Splits[0].Should().BeApproximately(0.1f, 0.0001f);
    }

    [Fact]
    public void CascadesIsAppliedBeforeSplitsSoALoadedSplitIsTheAuthors()
    {
        // The dependency the loader states rather than trusts: the Cascades setter re-derives Splits, so a file that
        // listed Splits first would lose the hand edit. The property order in a YAML mapping is the writer's, so this
        // is written in the order that would break it.
        string yaml = """
            GameObjects:
            - Id: 11111111-1111-1111-1111-111111111111
              Name: settings
              Transform:
                Position: [0, 0, 0]
                Rotation: [0, 0, 0]
                Scale: [1, 1, 1]
              Components:
                Shadows:
                  Splits: [0.2, 0.5, 0.8]
                  Cascades: 4
                  Distance: 120
            """;

        Shadows shadows = Loader().LoadSceneFromYaml(yaml)[0].GetComponent<Shadows>()!;

        shadows.Cascades.Should().Be(4);
        shadows.Splits[0].Should().BeApproximately(0.2f, 0.0001f);
        shadows.Splits[2].Should().BeApproximately(0.8f, 0.0001f);
    }

    [Fact]
    public void ADefaultSplitListIsNotWritten()
    {
        // The list's default is not a constant — it is derived from Cascades — so a naive serializer would write a
        // list into every scene file and make a default look like a decision.
        GameObject gameObject = new("settings");
        gameObject.AddComponent(new Shadows { Distance = 220f, Cascades = 2 });

        string yaml = new SceneSerializer().SerializeSceneToString([gameObject]);

        yaml.Should().NotContain("Splits");
        yaml.Should().Contain("Cascades");
    }

    [Fact]
    public void AOneCascadeComponentWritesNoSplitList()
    {
        // One cascade has no boundaries, so its list is empty and says nothing. Written as `[]` it would look like a
        // decision to have no boundaries rather than the consequence of having one cascade.
        GameObject gameObject = new("settings");
        gameObject.AddComponent(new Shadows { Cascades = 1 });

        string yaml = new SceneSerializer().SerializeSceneToString([gameObject]);

        yaml.Should().NotContain("Splits");
    }

    [Fact]
    public void ADefaultShadowsComponentWritesNothingItDoesNotNeedTo()
    {
        GameObject gameObject = new("settings");
        gameObject.AddComponent(new Shadows());

        string yaml = new SceneSerializer().SerializeSceneToString([gameObject]);

        // Every property matches a new instance, so the block is a name and nothing else. The empty mapping is what a
        // reader of the file should see, and it is what proves the defaults in the document are the defaults in code.
        yaml.Should().Contain("Shadows:");
        yaml.Should().NotContain("Distance:");
        yaml.Should().NotContain("Cascades:");
        yaml.Should().NotContain("Splits:");
    }

    [Fact]
    public void ACastModeSurvivesASaveAndALoad()
    {
        GameObject gameObject = new("crate");
        gameObject.AddComponent(new MeshRenderer
        {
            Mesh = Triangle(),
            MeshName = "triangle",
            Material = Untextured(),
            CastShadows = ShadowCastingMode.ShadowsOnly,
            ReceiveShadows = false
        });

        string yaml = new SceneSerializer().SerializeSceneToString([gameObject]);
        List<GameObject> loaded = Loader().LoadSceneFromYaml(yaml);

        MeshRenderer renderer = loaded[0].GetComponent<MeshRenderer>()!;

        renderer.CastShadows.Should().Be(ShadowCastingMode.ShadowsOnly);
        renderer.ReceiveShadows.Should().BeFalse();
    }

    [Fact]
    public void ADefaultCastModeIsNotWrittenAndComesBackAsTheDefault()
    {
        GameObject gameObject = new("crate");
        gameObject.AddComponent(new MeshRenderer
        {
            Mesh = Triangle(),
            MeshName = "triangle",
            Material = Untextured()
        });

        string yaml = new SceneSerializer().SerializeSceneToString([gameObject]);

        yaml.Should().NotContain("CastShadows");
        yaml.Should().NotContain("ReceiveShadows");

        MeshRenderer renderer = Loader().LoadSceneFromYaml(yaml)[0].GetComponent<MeshRenderer>()!;

        renderer.CastShadows.Should().Be(ShadowCastingMode.On);
        renderer.ReceiveShadows.Should().BeTrue();
    }

    [Fact]
    public void AMaterialsAlphaCutoffSurvivesASaveAndALoad()
    {
        // The material block is written by named keys rather than by reflection, so a property added to Material is
        // written only if its own line is added on both sides — the same way CastShadows was lost before it had one.
        Material fence = Untextured();
        fence.AlphaCutoff = 0.5f;

        GameObject gameObject = new("fence");
        gameObject.AddComponent(new MeshRenderer
        {
            Mesh = Triangle(),
            MeshName = "triangle",
            Material = fence
        });

        string yaml = new SceneSerializer().SerializeSceneToString([gameObject]);

        yaml.Should().Contain("AlphaCutoff");

        MeshRenderer renderer = Loader().LoadSceneFromYaml(yaml)[0].GetComponent<MeshRenderer>()!;

        renderer.Material.AlphaCutoff.Should().Be(0.5f);
    }

    [Fact]
    public void AnOpaqueMaterialWritesNoCutoffAndComesBackOpaque()
    {
        GameObject gameObject = new("crate");
        gameObject.AddComponent(new MeshRenderer
        {
            Mesh = Triangle(),
            MeshName = "triangle",
            Material = Untextured()
        });

        string yaml = new SceneSerializer().SerializeSceneToString([gameObject]);

        yaml.Should().NotContain("AlphaCutoff");
        Loader().LoadSceneFromYaml(yaml)[0].GetComponent<MeshRenderer>()!.Material.AlphaCutoff.Should().Be(0f);
    }

    [Fact]
    public void ALightKeepsItsShadowSettings()
    {
        GameObject sun = new("sun");
        sun.AddComponent(new Light
        {
            Shadows = ShadowType.Hard,
            ShadowResolution = ShadowResolution.Medium,
            ShadowStrength = 0.6f,
            ShadowBias = 0.005f,
            ShadowNormalBias = 1.5f
        });

        string yaml = new SceneSerializer().SerializeSceneToString([sun]);
        Light loaded = Loader().LoadSceneFromYaml(yaml)[0].GetComponent<Light>()!;

        loaded.Shadows.Should().Be(ShadowType.Hard);
        loaded.ShadowResolution.Should().Be(ShadowResolution.Medium);
        loaded.ShadowStrength.Should().Be(0.6f);
        loaded.ShadowBias.Should().Be(0.005f);
        loaded.ShadowNormalBias.Should().Be(1.5f);
    }

    [Fact]
    public void ReflectionProbeSettingsAndCubemapSurviveASaveAndALoad()
    {
        GameObject probeObject = new("room probe");
        probeObject.AddComponent(new ReflectionProbe
        {
            Cubemap = "Environments/Room",
            Center = new System.Numerics.Vector3(1f, 2f, 3f),
            Size = new System.Numerics.Vector3(8f, 6f, 4f),
            BlendDistance = 2.5f,
            Priority = 7
        });

        string yaml = new SceneSerializer().SerializeSceneToString([probeObject]);
        yaml.Should().Contain("ReflectionProbe:").And.Contain("Environments/Room");
        ReflectionProbe loaded = Loader().LoadSceneFromYaml(yaml)[0].GetComponent<ReflectionProbe>()!;

        loaded.Cubemap.Should().Be("Environments/Room");
        loaded.Center.Should().Be(new System.Numerics.Vector3(1f, 2f, 3f));
        loaded.Size.Should().Be(new System.Numerics.Vector3(8f, 6f, 4f));
        loaded.BlendDistance.Should().BeApproximately(2.5f, 0.001f);
        loaded.Priority.Should().Be(7);
        loaded.Environment.Should().NotBeNull();
    }

    [Fact]
    public void ACamerasCullingFieldsSurviveASaveAndALoad()
    {
        // The camera's three new fields go through the generic property bridge — a LayerMask through the serializer's
        // own branch, a float[] through the flow sequence and TryConvertFromList, a bool like any other — so this is a
        // check that the bridge already covers them and not that a new path was written.
        GameObject gameObject = new("eye");
        Camera camera = gameObject.AddComponent(new Camera());
        camera.CullingMask = LayerMask.GetMask(Layers.NameOf(Layers.UI), Layers.NameOf(Layers.Default));
        camera.LayerCullSpherical = true;
        camera.LayerCullDistances = new float[Layers.Count];
        camera.LayerCullDistances[0] = 40f;
        camera.LayerCullDistances[10] = 15f;

        string yaml = new SceneSerializer().SerializeSceneToString([gameObject]);
        yaml.Should().Contain("CullingMask").And.Contain("LayerCullDistances").And.Contain("LayerCullSpherical");

        Camera loaded = Loader().LoadSceneFromYaml(yaml)[0].GetComponent<Camera>()!;

        loaded.CullingMask.Should().Be(camera.CullingMask);
        loaded.LayerCullSpherical.Should().BeTrue();
        loaded.GetLayerCullDistances()[0].Should().Be(40f);
        loaded.GetLayerCullDistances()[10].Should().Be(15f);
        // And what was not set stays unset rather than becoming a zero in the file that reads back as a decision.
        loaded.GetLayerCullDistances()[5].Should().Be(0f);
    }

    [Fact]
    public void ANewCameraWritesNoCullingFields()
    {
        // Every field is at its default, so the scene file says nothing about any of them — the rule the whole
        // serializer follows, and the reason a project that never touches culling gains no new YAML.
        GameObject gameObject = new("eye");
        gameObject.AddComponent(new Camera());

        string yaml = new SceneSerializer().SerializeSceneToString([gameObject]);

        yaml.Should().NotContain("CullingMask");
        yaml.Should().NotContain("LayerCullDistances");
        yaml.Should().NotContain("LayerCullSpherical");
    }

    [Fact]
    public void ALightsCullingMaskSurvivesASaveAndALoad()
    {
        GameObject gameObject = new("lamp");
        Light light = gameObject.AddComponent(new Light());
        light.CullingMask = LayerMask.GetMask(Layers.NameOf(Layers.UI));
        light.ContributeToLightmap = false;

        string yaml = new SceneSerializer().SerializeSceneToString([gameObject]);
        Light loaded = Loader().LoadSceneFromYaml(yaml)[0].GetComponent<Light>()!;

        loaded.CullingMask.Should().Be(light.CullingMask);
        loaded.LightsLayer(Layers.UI).Should().BeTrue();
        loaded.LightsLayer(Layers.Default).Should().BeFalse();
        loaded.ContributeToLightmap.Should().BeFalse();
    }

    [Fact]
    public void LightmapStaticFlagAndBindingSurviveASaveAndALoad()
    {
        GameObject gameObject = new("baked wall");
        gameObject.AddComponent(new MeshRenderer
        {
            Mesh = Triangle(),
            MeshName = "triangle",
            Material = Untextured(),
            LightmapStatic = true,
            LightmapRealtime = true,
            LightmapTextureName = "Assets/Lightmaps/wall.png",
            LightmapUvData = LightmapUvLayout.Encode(new[]
            {
                new System.Numerics.Vector2(0.1f, 0.1f),
                new System.Numerics.Vector2(0.9f, 0.1f),
                new System.Numerics.Vector2(0.1f, 0.9f)
            })
        });

        string yaml = new SceneSerializer().SerializeSceneToString([gameObject]);
        yaml.Should().Contain("LightmapStatic: true").And.Contain("LightmapRealtime: true")
            .And.Contain("LightmapTextureName: Assets/Lightmaps/wall.png")
            .And.Contain("LightmapUvData:");
        MeshRenderer loaded = Loader().LoadSceneFromYaml(yaml)[0].GetComponent<MeshRenderer>()!;

        loaded.LightmapStatic.Should().BeTrue();
        loaded.LightmapRealtime.Should().BeTrue();
        loaded.LightmapTextureName.Should().Be("Assets/Lightmaps/wall.png");
        loaded.Mesh.Vertices.Should().HaveCount(3);
        loaded.Mesh.Vertices[1].TexCoord1.Should().Be(new System.Numerics.Vector2(0.9f, 0.1f));
    }

    /// <summary>A material with no texture, which is all a round-trip of the mesh needs.</summary>
    private static Material Untextured() => new(new FakeTexture(), "none");

    private sealed class FakeTexture : ITexture
    {
        public object GetBackendHandle() => new object();

        public void Dispose() { }
    }

    private static Mesh Triangle() => new(
        [
            new Vertex(System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ, default, default),
            new Vertex(System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitZ, default, default),
            new Vertex(System.Numerics.Vector3.UnitY, System.Numerics.Vector3.UnitZ, default, default)
        ],
        [0u, 1u, 2u]);
}
