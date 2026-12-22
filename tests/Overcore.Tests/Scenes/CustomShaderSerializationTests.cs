using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Serialization;
using Xunit;
using TerrainComponent = Overcore.Terrain.Terrain;

namespace Overcore.Tests.Scenes;

/// <summary>A material's custom shader, and a terrain's material, through a real save and a real load.</summary>
public class CustomShaderSerializationTests
{
    [Fact]
    public void AShaderAndItsValuesSurviveASaveAndALoad()
    {
        Material material = new(new FakeTexture(), "Albedo") { ShaderName = "shaders/grass.glsl" };
        material.SetShaderParameter("sway", 0.25f);
        material.SetShaderParameter("tint", new System.Numerics.Vector3(0.2f, 0.8f, 0.3f));
        material.SetShaderTexture("mask", "Noise");

        GameObject gameObject = new("tuft");
        gameObject.AddComponent(new MeshRenderer { Mesh = Triangle(), MeshName = "triangle", Material = material });

        string yaml = new SceneSerializer().SerializeSceneToString([gameObject]);
        yaml.Should().Contain("Shader: shaders/grass.glsl").And.NotContain("ShaderName");
        Material loaded = Loader().LoadSceneFromYaml(yaml)[0].GetComponent<MeshRenderer>()!.Material;

        loaded.ShaderName.Should().Be("shaders/grass.glsl");
        loaded.ShaderParameters.Should().HaveCount(2);
        loaded.ShaderParameters["sway"].Should().Equal(0.25f);
        loaded.ShaderParameters["tint"].Should().Equal(0.2f, 0.8f, 0.3f);
        loaded.ShaderTextures["mask"].Should().Be("Noise");
    }

    [Fact]
    public void ATerrainsMaterialIsSavedOnceAsOneBlockAndRestored()
    {
        GameObject ground = new("ground");
        TerrainComponent terrain = ground.AddComponent(new TerrainComponent
        {
            BaseColorTextureName = "Grass",
            TextureTiling = new System.Numerics.Vector2(32f, 32f),
            RoughnessFactor = 0.9f,
            ShaderName = "shaders/terrain.glsl"
        });
        terrain.Material.SetShaderParameter("rockScale", 0.5f);

        string yaml = new SceneSerializer().SerializeSceneToString([ground]);
        yaml.Should().Contain("Material:")
            .And.Contain("Shader: shaders/terrain.glsl")
            .And.NotContain("BaseColorTextureName")
            .And.NotContain("ShaderName");
        TerrainComponent loaded = Loader().LoadSceneFromYaml(yaml)[0].GetComponent<TerrainComponent>()!;

        loaded.Material.TextureName.Should().Be("Grass");
        loaded.Material.TextureTiling.Should().Be(new System.Numerics.Vector2(32f, 32f));
        loaded.Material.RoughnessFactor.Should().BeApproximately(0.9f, 0.001f);
        loaded.Material.ShaderName.Should().Be("shaders/terrain.glsl");
        loaded.Material.ShaderParameters["rockScale"].Should().Equal(0.5f);
    }

    [Fact]
    public void AnUntouchedTerrainWritesNoMaterial()
    {
        GameObject ground = new("ground");
        ground.AddComponent(new TerrainComponent());

        string yaml = new SceneSerializer().SerializeSceneToString([ground]);

        yaml.Should().NotContain("Material").And.NotContain("Texture");
        Loader().LoadSceneFromYaml(yaml)[0].GetComponent<TerrainComponent>()!.Material.TextureName.Should().Be("White");
    }

    private static SceneLoader Loader()
    {
        SceneLoader loader = new(null!);
        ComponentDeserializer.RegisterFactories(loader, new TestResources());
        return loader;
    }

    private static Mesh Triangle() => new(
        [
            new Vertex(System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ, default, default),
            new Vertex(System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitZ, default, default),
            new Vertex(System.Numerics.Vector3.UnitY, System.Numerics.Vector3.UnitZ, default, default)
        ],
        [0u, 1u, 2u]);

    private sealed class TestResources : IResourceManager
    {
        private readonly Mesh _mesh = Triangle();
        private readonly ITexture _texture = new FakeTexture();

        public void LoadInitialAssets() { }

        public Mesh GetMesh(string name) => _mesh;

        public ITexture GetTexture(string name) => _texture;

        public Skybox GetSkybox(string name) => throw new NotSupportedException();

        public AudioClip GetAudioClip(string name) => throw new NotSupportedException();

        public void Dispose() { }
    }

    private sealed class FakeTexture : ITexture
    {
        public object GetBackendHandle() => new object();

        public void Dispose() { }
    }
}
