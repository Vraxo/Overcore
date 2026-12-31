using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Networking;
using Overcore.Rendering;
using Overcore.Rendering.Lighting;
using Overcore.Rendering.Pipeline;
using Overcore.Terrain;
using Terrain = Overcore.Terrain.Terrain;
using Overcore.Utils;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Networking;

/// <summary>
/// The assembled island: the builder wires the whole playable stack onto the player, and
/// the controller's movement maths mirrors Lootopia's tiers, acceleration and jump.
/// </summary>
public class LootopiaIslandTests
{
    [Fact]
    public void Builder_WiresThePlayableStackOntoThePlayer()
    {
        GameObject player = new("Player");
        LootopiaIslandBuilder builder = player.AddComponent(new LootopiaIslandBuilder());
        Scene scene = new("Test.scene", [player]);

        builder.Start();

        LootopiaMatch? match = player.GetComponent<LootopiaMatch>();
        LootopiaEffects? effects = player.GetComponent<LootopiaEffects>();
        match.Should().NotBeNull();
        effects.Should().NotBeNull();
        effects!.Match.Should().BeSameAs(match);
        FindRoot(scene, "RemoteAvatarTemplate")!.ActiveSelf.Should().BeFalse();

        // Match is live with Lootopia's three pickups registered.
        match.Active.Should().BeTrue();
        match.Pickups.Should().HaveCount(3);
        match.Pickups.Select(p => p.Kind).Should().ContainInOrder(
            PickupKind.Ammo, PickupKind.Shield, PickupKind.Ammo);

        // Scene-level pieces exist and are registered with the scene (fog discovery).
        FindRoot(scene, "StormWall")!.GetComponent<LootopiaStormWall>().Should().NotBeNull();
        FindRoot(scene, "Fog")!.GetComponent<SceneFog>().Should().NotBeNull();
        FindRoot(scene, "Sun")!.GetComponent<Light>().Should().NotBeNull();
        FindRoot(scene, "Camera")!.GetComponent<Camera>().Should().NotBeNull();

        // The sun and the fog are made after the scene first looked for them.
        scene.Lights.Should().ContainSingle(light => light.Type == LightType.Directional);
        scene.Fog.Should().NotBeNull();

        // The island bakes a probe grid as it is built: the world only exists once this builder has run, so the
        // bake happens here rather than from File > Bake Light Probes (docs/light-probes.md).
        GameObject probeRoot = FindRoot(scene, "LightProbes")!;
        LightProbeGroup group = probeRoot.GetComponent<LightProbeGroup>()!;
        group.ProbeCount.Should().BeGreaterThan(0);
        group.Volume.Should().NotBeNull();
        LightProbes.HasCoverage(scene).Should().BeTrue("the island bakes its probes at start");
        LightProbes.TrySample(scene, new Vector3(0f, 3f, 0f), out _)
            .Should().BeTrue("the grid covers the middle of the island");

        // Three practice dummies for offline fire.
        scene.GameObjects.Where(go => go.Name == "Dummy")
            .Should().HaveCount(3);
        scene.GameObjects.Where(go => go.Name == "Dummy")
            .Should().OnlyContain(go => go.GetComponent<LootopiaTargetDummy>() != null);

        // HUD hierarchy carries the named graphics LootopiaHud/Minimap bind to.
        GameObject hud = FindRoot(scene, "HUD")!;
        hud.GetComponent<Canvas>().Should().NotBeNull();
        hud.GetComponent<LootopiaHud>().Should().NotBeNull();

        // F2 benchmarks and F3 cycles the debug view; the readout is the Text it binds.
        hud.GetComponent<LootopiaDiagnostics>().Should().NotBeNull();
        foreach (string name in new[]
        {
            "DamageFlash", "FeedLabel", "FeedText", "StormWarning", "Hitmarker",
            "HealthBarFill", "ShieldBarFill", "AmmoText", "ReserveText", "PromptText",
            "Minimap", "Storm Ring", "DiagnosticsText",
        })
        {
            FindDescendant(hud, name).Should().NotBeNull($"the HUD carries a '{name}' graphic");
        }

        FindDescendant(hud, "Minimap")!.GetComponent<Minimap>().Should().NotBeNull();

        // The island is Lootopia's height field on the shared lattice, dressed with the shipped splat
        // (four shader textures: the albedo, normal and ORM atlases plus the control map), the road
        // ribbon, and a cottage on each POI pad — the textured island in the comparison target.
        GameObject islandRoot = FindRoot(scene, "Island")!;
        Terrain terrain = FindDescendant(islandRoot, "Terrain")!.GetComponent<Terrain>()!;
        terrain.TerrainData!.Width.Should().Be(LootopiaIsland.Samples);
        terrain.Material.ShaderName.Should().Be("Shaders/terrain.glsl");
        terrain.Material.ShaderTextures.Should().HaveCount(4, "seven splat layers ride in four textures");
        terrain.Material.ShaderTextures.Values.Should().OnlyContain(name => name.StartsWith("Textures/"));
        FindDescendant(islandRoot, "Road")!.GetComponent<MeshRenderer>().Should().NotBeNull();
        CountNamed(islandRoot, "Cottage").Should().Be(5, "a cottage on every POI pad");
        FindDescendant(islandRoot, "Tree").Should().NotBeNull("the groves are planted");

        // The sky, storm volume and grade the target is graded through: resolved onto the scene like the fog.
        scene.ProceduralSky.Should().NotBeNull();
        scene.ProceduralSky!.CloudTextureName.Should().Be("Textures/clouds_l.png");
        scene.Storm.Should().NotBeNull();
        scene.Storm!.EyeRadius.Should().Be(LootopiaMatch.StormRadiusStart);
        FindRoot(scene, "PostProcess")!.GetComponent<Volume>()!.Tonemapper.Should().Be(TonemapperMode.AgX);
    }

    [Fact]
    public void Builder_GrowsAMeadowWhenTheProjectHasTheGrassShader()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string? previous = ProjectFiles.ProjectRoot;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Shaders"));
            File.WriteAllText(Path.Combine(root, "Shaders", "grass.glsl"), "#pragma unlit\n");
            ProjectFiles.ProjectRoot = root;

            GameObject player = new("Player");
            player.Transform.Position = new Vector3(3f, 0f, 4f);
            LootopiaIslandBuilder builder = player.AddComponent(new LootopiaIslandBuilder());
            _ = new Scene("Test.scene", [player]);
            Graphics.ClearPending();
            builder.Start();
            builder.Update(1f / 60f);

            // The meadow is one instanced draw: every tuft queued as a script instance under the grass
            // material, all sharing the one tuft mesh (there is no Meadow object in the hierarchy any more).
            IReadOnlyList<ScriptInstance> instances = Graphics.PendingInstances;
            instances.Should().NotBeEmpty();
            instances.Should().OnlyContain(instance => instance.Material.ShaderName == builder.GrassShader
                && instance.Material.DoubleSided);
            instances.Select(instance => instance.Mesh).Distinct().Should().HaveCount(1, "one shared tuft mesh");
            // The grass is told where the player is, to part around them.
            instances[0].Material.ShaderParameters["playerPosition"].Should().Equal(3f, 0f, 4f);
        }
        finally
        {
            ProjectFiles.ProjectRoot = previous;
            Directory.Delete(root, recursive: true);
            Graphics.ClearPending();
        }
    }

    [Fact]
    public void Grass_BuildsOneTuftMeshWithAPlacementAndTintPerTuft()
    {
        (Mesh tuft, Matrix4x4[] placements, Vector4[] tints) = LootopiaGrass.Build(7, spot => spot.X < 0f);

        placements.Should().NotBeEmpty();
        placements.Should().HaveCount(tints.Length);
        placements.Should().OnlyContain(matrix => matrix.M41 > 0f, "nothing grows where it is blocked");
        // One shared tuft: five blades of five vertices and three triangles each, height up the blade in UV0.y.
        tuft.Vertices.Should().HaveCount(25);
        tuft.Indices.Should().HaveCount(45);
        tuft.Vertices.Should().OnlyContain(vertex => vertex.TexCoord.Y >= 0f && vertex.TexCoord.Y <= 1f);
        LootopiaGrass.Build(7, spot => spot.X < 0f).Placements
            .Should().HaveCount(placements.Length, "the same seed grows the same meadow");
    }

    [Fact]
    public void Island_HeightFieldKeepsThePlayableDiscDryAndPadsThePois()
    {
        // The headless movement fallback stands at y=0, so the whole playable bound must lie at or above it:
        // the shore blend only reaches in by a fraction of a percent at the rim.
        for (float x = -78f; x <= 78f; x += 2f)
        {
            for (float z = -78f; z <= 78f; z += 2f)
            {
                if (MathF.Sqrt((x * x) + (z * z)) <= 78f)
                {
                    LootopiaIsland.HeightAt(x, z).Should().BeGreaterOrEqualTo(-0.001f, $"({x}, {z}) is inside IslandBound");
                }
            }
        }

        LootopiaIsland.HeightAt(0f, 0f).Should().BeApproximately(0f, 0.01f, "spawn is the flat meadow");
        foreach (Vector2 center in LootopiaIsland.PoiCenters)
        {
            LootopiaIsland.HeightAt(center.X, center.Y)
                .Should().BeApproximately(0f, 0.05f, "POI pads are graded flat for their buildings");
        }

        Vector2 onRoad = LootopiaIsland.RoadSamples[0];
        LootopiaIsland.RoadDistance(onRoad.X, onRoad.Y).Should().BeApproximately(0f, 0.01f);
    }

    [Fact]
    public void ControllerMovement_TiersFollowLootopiasPriority()
    {
        LootopiaPlayerController.MoveSpeed(false, false, false, false).Should().Be(8f);
        LootopiaPlayerController.MoveSpeed(false, false, true, false).Should().Be(12.5f);
        LootopiaPlayerController.MoveSpeed(false, false, false, true).Should().Be(4.2f);
        LootopiaPlayerController.MoveSpeed(false, true, true, true).Should().Be(3.8f);
        LootopiaPlayerController.MoveSpeed(true, true, true, true).Should().Be(14.5f);
    }

    [Fact]
    public void ControllerMovement_AcceleratesExponentially()
    {
        Vector2 accelerated = LootopiaPlayerController.Accelerate(Vector2.Zero, new Vector2(8f, 0f), 0.1f, sliding: false);
        accelerated.X.Should().BeApproximately(8f * (1f - MathF.Exp(-0.9f)), 1e-4f);

        Vector2 sliding = LootopiaPlayerController.Accelerate(Vector2.Zero, new Vector2(8f, 0f), 0.1f, sliding: true);
        sliding.X.Should().BeApproximately(8f * (1f - MathF.Exp(-1.4f)), 1e-4f);
        sliding.X.Should().BeGreaterThan(accelerated.X);
    }

    [Fact]
    public void ControllerMovement_JumpArcAndLanding()
    {
        (float y, float velY, bool grounded) = LootopiaPlayerController.IntegrateVertical(0f, 8.8f, 0.05f, grounded: false);
        velY.Should().BeApproximately(8.8f - 22f * 0.05f, 1e-4f);
        y.Should().BeApproximately(7.7f * 0.05f, 1e-4f);
        grounded.Should().BeFalse();

        (y, velY, grounded) = LootopiaPlayerController.IntegrateVertical(0.1f, -5f, 0.05f, grounded: false);
        y.Should().Be(0f);
        velY.Should().Be(0f);
        grounded.Should().BeTrue();

        // Standing still stays grounded without sinking.
        (y, velY, grounded) = LootopiaPlayerController.IntegrateVertical(0f, 0f, 0.016f, grounded: true);
        y.Should().Be(0f);
        grounded.Should().BeTrue();
    }

    [Fact]
    public void ControllerSmokeUpdate_RunsAgainstTheBuiltIsland()
    {
        GameObject player = new("Player");
        LootopiaIslandBuilder builder = player.AddComponent(new LootopiaIslandBuilder());
        LootopiaPlayerController controller = player.AddComponent(new LootopiaPlayerController());
        Scene scene = new("Test.scene", [player]);
        builder.Start();

        // No input devices in the test host: the frame must simply run clean and keep
        // the camera rig placed by the controller.
        Action update = () => controller.Update(1f / 60f);
        update.Should().NotThrow();

        GameObject camera = FindRoot(scene, "Camera")!;
        camera.Transform.WorldPosition.Should().NotBe(new Vector3(0f, 2f, -5f));
    }

    [Fact]
    public void Online_StandsAnAvatarForEveryOtherPlayerInASnapshot()
    {
        GameObject player = new("Player");
        LootopiaOnline online = player.AddComponent(new LootopiaOnline());
        _ = new Scene("Test.scene", [player]);
        byte[] state = new byte[LootopiaStateCodec.Size];
        LootopiaStateCodec.Write(LootopiaMovementState.At(new Vector3(3f, 0f, 4f)), 0f, state);

        online.Apply(new Overcore.Netcode.ServerSnapshot(1, 0, 0, [new(1, state), new(2, state)]), ownId: 1);

        online.Others.Keys.Should().Equal(2);
        online.Others[2].Transform.WorldPosition.Should().Be(new Vector3(3f, 0f, 4f));

        // Missing from one snapshot is not gone: distant players are not in every one.
        online.Apply(new Overcore.Netcode.ServerSnapshot(3, 0, 0, [new(1, state)]), ownId: 1);
        online.Others.Should().ContainKey(2);

        online.Apply(new Overcore.Netcode.ServerSnapshot(100, 0, 0, [new(1, state)]), ownId: 1);
        online.Others.Should().BeEmpty();
    }

    [Fact]
    public void Controller_GlidesToWhereTheServerSaysItIs()
    {
        GameObject player = new("Player");
        LootopiaIslandBuilder builder = player.AddComponent(new LootopiaIslandBuilder());
        LootopiaPlayerController controller = player.AddComponent(new LootopiaPlayerController());
        _ = new Scene("Test.scene", [player]);
        builder.Start();
        controller.Update(1f / 60f);
        Vector3 drawn = player.Transform.WorldPosition;

        controller.Reconcile(1, LootopiaMovementState.At(drawn + Vector3.UnitX));

        // Not at once, which would be a visible jump.
        controller.Corrections.Should().Be(1);
        player.Transform.WorldPosition.Should().Be(drawn);
        for (int frame = 0; frame < 60; frame++) controller.Update(1f / 60f);
        Vector3.Distance(player.Transform.WorldPosition, drawn + Vector3.UnitX).Should().BeLessThan(0.01f);
    }

    [Fact]
    public void Catalog_OffersTheIslandComponents()
    {
        ComponentCatalog.Find("Lootopia Island Builder")!.ComponentType.Should().Be(typeof(LootopiaIslandBuilder));
        ComponentCatalog.Find("Lootopia Player Controller")!.ComponentType.Should().Be(typeof(LootopiaPlayerController));
        ComponentCatalog.Find("Lootopia Target Dummy")!.ComponentType.Should().Be(typeof(LootopiaTargetDummy));
    }

    private static GameObject? FindRoot(Scene scene, string name) =>
        scene.GameObjects.FirstOrDefault(go => go.Name == name);

    private static int CountNamed(GameObject root, string name)
    {
        int count = root.Name == name ? 1 : 0;
        foreach (Transform child in root.Transform.Children)
        {
            count += CountNamed(child.GameObject, name);
        }

        return count;
    }

    private static GameObject? FindDescendant(GameObject root, string name)
    {
        if (root.Name == name)
        {
            return root;
        }

        foreach (Transform child in root.Transform.Children)
        {
            if (FindDescendant(child.GameObject, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
