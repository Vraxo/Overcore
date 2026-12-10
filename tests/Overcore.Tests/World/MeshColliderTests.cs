using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using Overcore.Rendering;
using Overcore.Serialization;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.World;

/// <summary>End-to-end mesh collision: cooking, native shapes, every query family, controller movement and assets.</summary>
public sealed class MeshColliderTests
{
    private sealed class TriggerRecorder : Script
    {
        public int EnterCount { get; private set; }
        public int ExitCount { get; private set; }
        public override void OnTriggerEnter(Collider other) => EnterCount++;
        public override void OnTriggerExit(Collider other) => ExitCount++;
    }

    private sealed class TestResources(Mesh mesh) : IResourceManager
    {
        public void LoadInitialAssets() { }
        public Mesh GetMesh(string name) => mesh;
        public ITexture GetTexture(string name) => null!;
        public Skybox GetSkybox(string name) => null!;
        public AudioClip GetAudioClip(string name) => null!;
        public void Dispose() { }
    }

    private static Scene StartScene(PhysicsSystem physics, AudioSystem audio, params GameObject[] objects)
    {
        Scene scene = new(string.Empty, [.. objects]);
        scene.Start(physics, audio);
        return scene;
    }

    private static GameObject WithMesh(Mesh mesh, string name = "Mesh")
    {
        GameObject gameObject = new(name);
        gameObject.AddComponent(new MeshCollider { SharedMesh = mesh });
        return gameObject;
    }

    private static Mesh MakeMesh(Vector3[] positions, uint[] indices, IReadOnlyList<MeshSubmesh>? submeshes = null) =>
        new([.. positions.Select(position => new Vertex(position, Vector3.UnitY, default, Vector2.Zero))], indices, submeshes);

    private static Mesh Floor(float size = 10f) => MakeMesh(
        [
            new Vector3(-size, 0f, -size),
            new Vector3(size, 0f, -size),
            new Vector3(size, 0f, size),
            new Vector3(-size, 0f, size)
        ],
        [0, 1, 2, 0, 2, 3]);

    private static Mesh Wall(float size = 10f) => MakeMesh(
        [
            new Vector3(-size, -size, 0f),
            new Vector3(size, -size, 0f),
            new Vector3(size, size, 0f),
            new Vector3(-size, size, 0f)
        ],
        [0, 1, 2, 0, 2, 3]);

    private static void VectorShouldBe(Vector3 expected, Vector3 actual, float precision = 0.001f)
    {
        actual.X.Should().BeApproximately(expected.X, precision);
        actual.Y.Should().BeApproximately(expected.Y, precision);
        actual.Z.Should().BeApproximately(expected.Z, precision);
    }

    [Fact]
    public void RaycastHitsTheExactTriangleAndRejectsItsBackface()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        MeshCollider collider = WithMesh(Floor()).GetComponent<MeshCollider>()!;
        GameObject floor = collider.GameObject!;
        _ = StartScene(physics, audio, floor);

        Physics.Raycast(new Vector3(2f, 5f, 1f), -Vector3.UnitY, out RaycastHit hit).Should().BeTrue();

        hit.Collider.Should().BeSameAs(collider);
        hit.Distance.Should().BeApproximately(5f, 0.0001f);
        VectorShouldBe(new Vector3(2f, 0f, 1f), hit.Point);
        VectorShouldBe(Vector3.UnitY, hit.Normal);
        hit.TriangleIndex.Should().Be(0);
        Physics.Raycast(new Vector3(2f, -5f, 1f), Vector3.UnitY, out _).Should().BeFalse(
            "Bepu triangles, like Unity's default mesh queries, are one-sided");
    }

    [Fact]
    public void RaycastUsesTheMeshesRotationPositionAndNonUniformScale()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        GameObject floor = WithMesh(Floor());
        floor.Transform.Position = new Vector3(3f, 4f, -2f);
        floor.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f);
        floor.Transform.Scale = new Vector3(2f, 1f, 3f);
        _ = StartScene(physics, audio, floor);

        Vector3 localHit = new(2f, 0f, 1f);
        Vector3 expected = floor.Transform.Position + Vector3.Transform(
            localHit * floor.Transform.Scale, floor.Transform.Rotation);
        Physics.Raycast(expected + Vector3.UnitY * 5f, -Vector3.UnitY, out RaycastHit hit).Should().BeTrue();

        VectorShouldBe(expected, hit.Point);
        VectorShouldBe(Vector3.UnitY, hit.Normal);
        hit.Distance.Should().BeApproximately(5f, 0.001f);
        hit.TriangleIndex.Should().Be(0);
    }

    [Fact]
    public void ReflectedMeshScaleAlsoReflectsOneSidedWinding()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        GameObject floor = WithMesh(Floor());
        floor.Transform.Scale = new Vector3(-1f, 1f, 1f);
        _ = StartScene(physics, audio, floor);

        Physics.Raycast(new Vector3(2f, 5f, 1f), -Vector3.UnitY, out _).Should().BeFalse();
        Physics.Raycast(new Vector3(2f, -5f, 1f), Vector3.UnitY, out RaycastHit hit).Should().BeTrue();
        VectorShouldBe(-Vector3.UnitY, hit.Normal);
    }

    [Fact]
    public void SphereAndCapsuleCastsStopAtTheTriangleSurface()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        _ = StartScene(physics, audio, WithMesh(Floor()));

        Physics.SphereCast(new Vector3(2f, 5f, 1f), 0.5f, -Vector3.UnitY, out RaycastHit sphere)
            .Should().BeTrue();
        sphere.Distance.Should().BeApproximately(4.5f, 0.002f);
        VectorShouldBe(new Vector3(2f, 0f, 1f), sphere.Point, 0.003f);
        VectorShouldBe(Vector3.UnitY, sphere.Normal);
        sphere.TriangleIndex.Should().Be(0);

        Physics.CapsuleCast(new Vector3(2f, 4f, 1f), new Vector3(2f, 5f, 1f), 0.5f,
            -Vector3.UnitY, out RaycastHit capsule, maxDistance: 10f).Should().BeTrue();
        capsule.Distance.Should().BeApproximately(3.5f, 0.003f);
        VectorShouldBe(new Vector3(2f, 0f, 1f), capsule.Point, 0.003f);
        capsule.TriangleIndex.Should().Be(0);

        Physics.BoxCast(new Vector3(2f, 5f, 1f), new Vector3(0.5f, 0.25f, 0.5f),
            -Vector3.UnitY, out RaycastHit box, maxDistance: 10f).Should().BeTrue();
        box.Distance.Should().BeApproximately(4.75f, 0.003f);
        box.Point.Y.Should().BeApproximately(0f, 0.003f);
        box.Point.X.Should().BeInRange(1.499f, 2.501f, "any point on the box's leading face/edge is a valid contact");
        box.Point.Z.Should().BeInRange(0.499f, 1.501f);
        VectorShouldBe(Vector3.UnitY, box.Normal);
        box.TriangleIndex.Should().BeOneOf(0, 1); // the leading edge lies on the two triangles' shared diagonal
        Physics.BoxCastAll(new Vector3(2f, 5f, 1f), new Vector3(0.5f, 0.25f, 0.5f),
            -Vector3.UnitY, maxDistance: 10f).Should().ContainSingle();
    }

    [Fact]
    public void SphereAndBoxOverlapsUseTrianglesRatherThanTheMeshesWholeBounds()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        GameObject floor = WithMesh(Floor());
        MeshCollider collider = floor.GetComponent<MeshCollider>()!;
        _ = StartScene(physics, audio, floor);

        Physics.OverlapSphere(new Vector3(2f, 0.2f, 1f), 0.3f).Should().Contain(collider);
        Physics.OverlapSphere(new Vector3(2f, 2f, 1f), 0.3f).Should().BeEmpty();
        Physics.OverlapBox(new Vector3(2f, 0.1f, 1f), Vector3.One * 0.5f).Should().Contain(collider);
        Physics.OverlapBox(new Vector3(20f, 0.1f, 1f), Vector3.One * 0.5f).Should().BeEmpty();
    }

    [Fact]
    public void MeshTriggersEnterAndExitAgainstAnExistingPrimitiveBody()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        GameObject trigger = new("Trigger");
        trigger.AddComponent(new MeshCollider { SharedMesh = Floor(), IsTrigger = true });
        TriggerRecorder recorder = trigger.AddComponent(new TriggerRecorder());
        GameObject bodyObject = new("Body");
        bodyObject.Transform.Position = new Vector3(2f, 0.25f, 1f);
        bodyObject.AddComponent(new BoxCollider());
        RigidBody body = bodyObject.AddComponent(new RigidBody { UseGravity = false });
        _ = StartScene(physics, audio, trigger, bodyObject);

        physics.Update(1f / 60f);
        recorder.EnterCount.Should().Be(1);
        body.Teleport(new Vector3(20f, 5f, 20f));
        physics.Update(1f / 60f);
        recorder.ExitCount.Should().Be(1);
    }

    [Fact]
    public void CharacterControllerGroundsAndWalksOnAMeshFloor()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        GameObject actor = new("Player");
        CharacterController controller = actor.AddComponent(new CharacterController());
        _ = StartScene(physics, audio, WithMesh(Floor()), actor);

        (controller.Move(Vector3.Zero) & CollisionFlags.Below).Should().Be(CollisionFlags.Below);
        controller.Move(new Vector3(1f, 0f, 0f));

        controller.IsGrounded.Should().BeTrue();
        actor.Transform.WorldPosition.X.Should().BeApproximately(1f, 0.02f);
        actor.Transform.WorldPosition.Y.Should().BeApproximately(0f, 0.03f);
    }

    [Fact]
    public void CharacterControllerStopsAtAOneSidedMeshWall()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        GameObject wall = WithMesh(Wall());
        wall.Transform.Position = new Vector3(0f, 1f, 2f);
        GameObject actor = new("Player");
        CharacterController controller = actor.AddComponent(new CharacterController { StepOffset = 0f });
        _ = StartScene(physics, audio, wall, actor);

        CollisionFlags flags = controller.Move(new Vector3(0f, 0f, 4f));

        (flags & CollisionFlags.Sides).Should().Be(CollisionFlags.Sides);
        actor.Transform.WorldPosition.Z.Should().BeLessThan(1.5f);
        actor.Transform.WorldPosition.Z.Should().BeGreaterThan(1.2f);
    }

    [Fact]
    public void CharacterControllerUsesExistingStepLogicOnAMeshStep()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        GameObject step = WithMesh(Mesh.CreateCube(), "Step");
        step.Transform.Position = new Vector3(0.8f, 0.1f, 0f);
        step.Transform.Scale = new Vector3(0.4f, 0.2f, 2f);
        GameObject actor = new("Player");
        CharacterController controller = actor.AddComponent(new CharacterController { StepOffset = 0.3f });
        _ = StartScene(physics, audio, WithMesh(Floor()), step, actor);

        controller.Move(new Vector3(1f, 0f, 0f));

        actor.Transform.WorldPosition.X.Should().BeApproximately(1f, 0.06f);
        actor.Transform.WorldPosition.Y.Should().BeGreaterThan(0.15f);
        controller.IsGrounded.Should().BeTrue();
    }

    [Fact]
    public void CharacterControllerGroundsAndClimbsAMeshSlope()
    {
        Mesh slope = MakeMesh(
            [
                new Vector3(-10f, -2.5f, -10f), new Vector3(10f, -2.5f, -10f),
                new Vector3(10f, 7.5f, 10f), new Vector3(-10f, 7.5f, 10f)
            ],
            [0, 1, 2, 0, 2, 3]);
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        GameObject actor = new("Player");
        actor.Transform.Position = new Vector3(0f, 0f, -5f);
        CharacterController controller = actor.AddComponent(new CharacterController());
        _ = StartScene(physics, audio, WithMesh(slope, "Slope"), actor);

        controller.Move(Vector3.Zero);
        controller.IsGrounded.Should().BeTrue();
        controller.Move(new Vector3(0f, 0f, 1f));

        // A unit horizontal move is projected onto the slope, shortening Z while adding the expected climb.
        actor.Transform.WorldPosition.Z.Should().BeGreaterThan(-4.3f);
        actor.Transform.WorldPosition.Y.Should().BeGreaterThan(0.25f);
        controller.IsGrounded.Should().BeTrue();
    }

    [Fact]
    public void ConvexQueriesHitTheGeneratedHullNotMissingSourceFaces()
    {
        Mesh source = Mesh.CreateCube();
        List<uint> withoutTop = [];
        for (int index = 0; index + 2 < source.Indices.Length; index += 3)
        {
            Vector3 a = source.Vertices[source.Indices[index]].Position;
            Vector3 b = source.Vertices[source.Indices[index + 1]].Position;
            Vector3 c = source.Vertices[source.Indices[index + 2]].Position;
            if (a.Y > 0f && b.Y > 0f && c.Y > 0f) continue;
            withoutTop.Add(source.Indices[index]);
            withoutTop.Add(source.Indices[index + 1]);
            withoutTop.Add(source.Indices[index + 2]);
        }

        Mesh openTop = new(source.Vertices, [.. withoutTop]);
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        GameObject gameObject = new("Hull");
        gameObject.AddComponent(new MeshCollider { SharedMesh = openTop, Convex = true });
        _ = StartScene(physics, audio, gameObject);

        Physics.Raycast(new Vector3(0f, 5f, 0f), -Vector3.UnitY, out RaycastHit hit).Should().BeTrue();
        hit.Point.Y.Should().BeApproximately(0.5f, 0.001f, "Mesh.CreateCube spans -0.5 to +0.5");
        hit.TriangleIndex.Should().Be(-1, "generated hull faces are not source-mesh triangles");
        Physics.OverlapSphere(Vector3.Zero, 0.05f).Should().ContainSingle(
            "a volume wholly inside the closed hull need not touch its surface");
    }

    [Fact]
    public void DynamicSphereRestsAndRollsOnAConcaveMesh()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        GameObject floor = WithMesh(Floor(), "Concave floor");
        GameObject ball = new("Ball");
        ball.Transform.Position = new Vector3(0f, 3f, 0f);
        ball.AddComponent(new SphereCollider { Radius = 0.5f });
        RigidBody body = ball.AddComponent(new RigidBody());
        _ = StartScene(physics, audio, floor, ball);

        for (int index = 0; index < 180; index++) physics.Update(1f / 60f);
        ball.Transform.WorldPosition.Y.Should().BeApproximately(0.5f, 0.08f);

        body.Velocity = new Vector3(2f, 0f, 0f);
        for (int index = 0; index < 120; index++) physics.Update(1f / 60f);
        ball.Transform.WorldPosition.X.Should().BeGreaterThan(1f);
        ball.Transform.WorldPosition.Y.Should().BeApproximately(0.5f, 0.08f);
    }

    [Fact]
    public void ConvexMeshBodyFallsAndRestsOnAPrimitiveFloor()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        GameObject floor = new("Floor");
        floor.Transform.Position = new Vector3(0f, -0.5f, 0f);
        floor.AddComponent(new BoxCollider { Size = new Vector3(20f, 1f, 20f) });
        GameObject crate = new("Convex crate");
        crate.Transform.Position = new Vector3(0f, 5f, 0f);
        crate.AddComponent(new MeshCollider { SharedMesh = Mesh.CreateCube(), Convex = true });
        RigidBody body = crate.AddComponent(new RigidBody());
        _ = StartScene(physics, audio, floor, crate);

        for (int index = 0; index < 300; index++) physics.Update(1f / 60f);

        body.BepuBodyHandle.HasValue.Should().BeTrue();
        crate.Transform.WorldPosition.Y.Should().BeGreaterThan(0.3f);
        crate.Transform.WorldPosition.Y.Should().BeLessThan(1.1f);
    }

    [Fact]
    public void ConvexHullRecenteringDoesNotMoveTheGameObject()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        Mesh offsetCube = Mesh.CreateCube();
        for (int index = 0; index < offsetCube.Vertices.Length; index++)
        {
            offsetCube.Vertices[index].Position += new Vector3(2f, 3f, 4f);
        }

        GameObject bodyObject = new("Offset hull");
        bodyObject.Transform.Position = new Vector3(10f, 20f, 30f);
        bodyObject.AddComponent(new MeshCollider { SharedMesh = offsetCube, Convex = true });
        bodyObject.AddComponent(new RigidBody { UseGravity = false });
        _ = StartScene(physics, audio, bodyObject);

        physics.Update(1f / 60f);

        VectorShouldBe(new Vector3(10f, 20f, 30f), bodyObject.Transform.WorldPosition, 0.002f);
    }

    [Fact]
    public void ConcaveMeshIsRejectedForDynamicBodiesButAllowedForKinematicOnes()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        GameObject dynamicObject = new("Invalid dynamic");
        dynamicObject.AddComponent(new MeshCollider { SharedMesh = Mesh.CreateCube() });
        RigidBody dynamicBody = dynamicObject.AddComponent(new RigidBody());
        GameObject kinematicObject = new("Valid kinematic");
        kinematicObject.AddComponent(new MeshCollider { SharedMesh = Mesh.CreateCube() });
        RigidBody kinematicBody = kinematicObject.AddComponent(new RigidBody { IsKinematic = true });
        _ = StartScene(physics, audio, dynamicObject, kinematicObject);

        dynamicBody.BepuBodyHandle.HasValue.Should().BeFalse();
        kinematicBody.BepuBodyHandle.HasValue.Should().BeTrue();
    }

    [Fact]
    public void InstancesShareCookedCpuDataButNotNativeShapeLifetime()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        Mesh shared = Floor();
        GameObject first = WithMesh(shared, "First");
        GameObject second = WithMesh(shared, "Second");
        MeshCollider firstCollider = first.GetComponent<MeshCollider>()!;
        MeshCollider secondCollider = second.GetComponent<MeshCollider>()!;
        _ = StartScene(physics, audio, first, second);

        firstCollider.GetCookedMesh().Should().BeSameAs(secondCollider.GetCookedMesh());
        firstCollider.Enabled = false;

        Physics.Raycast(new Vector3(2f, 5f, 1f), -Vector3.UnitY, out RaycastHit hit).Should().BeTrue();
        hit.Collider.Should().BeSameAs(secondCollider);
        secondCollider.StaticBody.HasValue.Should().BeTrue("disabling its sibling must not dispose this shape's tree");
    }

    [Fact]
    public void PrefabStyleClonesHaveIndependentNativeShapes()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        GameObject original = WithMesh(Floor(), "Original");
        MeshCollider originalCollider = original.GetComponent<MeshCollider>()!;
        _ = StartScene(physics, audio, original);

        GameObject clone = GameObject.Instantiate(original, new Vector3(30f, 0f, 0f), Quaternion.Identity);
        MeshCollider cloneCollider = clone.GetComponent<MeshCollider>()!;
        physics.Update(1f / 60f);
        originalCollider.Enabled = false;

        cloneCollider.SharedMesh.Should().BeSameAs(originalCollider.SharedMesh);
        cloneCollider.GetCookedMesh().Should().BeSameAs(originalCollider.GetCookedMesh());
        cloneCollider.StaticBody.HasValue.Should().BeTrue();
        Physics.Raycast(new Vector3(32f, 5f, 1f), -Vector3.UnitY, out RaycastHit hit).Should().BeTrue();
        hit.Collider.Should().BeSameAs(cloneCollider);
    }

    [Fact]
    public void RecookRefreshesEveryInstanceSharingAProceduralMesh()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        Mesh mesh = Floor();
        GameObject first = WithMesh(mesh, "First");
        GameObject second = WithMesh(mesh, "Second");
        MeshCollider firstCollider = first.GetComponent<MeshCollider>()!;
        MeshCollider secondCollider = second.GetComponent<MeshCollider>()!;
        _ = StartScene(physics, audio, first, second);

        for (int index = 0; index < mesh.Vertices.Length; index++) mesh.Vertices[index].Position += Vector3.UnitY;
        firstCollider.Recook();

        secondCollider.GetCookedMesh().LocalBounds.Min.Y.Should().BeApproximately(1f, 0.0001f);
        secondCollider.GetCookedMesh().Should().BeSameAs(firstCollider.GetCookedMesh());
        firstCollider.Enabled = false;
        Physics.Raycast(new Vector3(2f, 5f, 1f), -Vector3.UnitY, out RaycastHit hit).Should().BeTrue();
        hit.Collider.Should().BeSameAs(secondCollider);
        hit.Point.Y.Should().BeApproximately(1f, 0.0001f);
    }

    [Fact]
    public void SubmeshSelectionKeepsSourceTriangleIndices()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        GameObject floor = WithMesh(Floor());
        MeshCollider collider = floor.GetComponent<MeshCollider>()!;
        // Replace the default single submesh with two explicit ranges on a distinct asset.
        Mesh twoRanges = MakeMesh(
            [
                new Vector3(-10f, 0f, -10f), new Vector3(10f, 0f, -10f),
                new Vector3(10f, 0f, 10f), new Vector3(-10f, 0f, 10f)
            ],
            [0, 1, 2, 0, 2, 3],
            [new MeshSubmesh(0, 3), new MeshSubmesh(3, 3)]);
        collider.SharedMesh = twoRanges;
        collider.SubmeshMask = 2;
        _ = StartScene(physics, audio, floor);

        collider.CookedTriangleCount.Should().Be(1);
        Physics.Raycast(new Vector3(2f, 5f, 1f), -Vector3.UnitY, out _).Should().BeFalse();
        Physics.Raycast(new Vector3(-2f, 5f, -1f), -Vector3.UnitY, out RaycastHit hit).Should().BeTrue();
        hit.TriangleIndex.Should().Be(1);
    }

    [Fact]
    public void EmptyAndDegenerateMeshesFailCleanlyWithoutNativeBodies()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        Mesh degenerate = MakeMesh([Vector3.Zero, Vector3.Zero, Vector3.Zero], [0, 1, 2]);
        GameObject empty = WithMesh(degenerate, "Empty");
        MeshCollider collider = empty.GetComponent<MeshCollider>()!;
        RigidBody body = empty.AddComponent(new RigidBody());
        _ = StartScene(physics, audio, empty);

        collider.CookedTriangleCount.Should().Be(0);
        collider.DegenerateTriangleCount.Should().Be(1);
        collider.StaticBody.HasValue.Should().BeFalse();
        body.BepuBodyHandle.HasValue.Should().BeFalse();
        Physics.Raycast(Vector3.UnitY, -Vector3.UnitY, out _).Should().BeFalse();
        Physics.BakeMesh(degenerate, convex: false).Should().BeFalse();
    }

    [Fact]
    public void ClosedMeshContainsPointsButAnOpenSurfaceDoesNotClaimAnInside()
    {
        GameObject cube = WithMesh(Mesh.CreateCube());
        MeshCollider cubeCollider = cube.GetComponent<MeshCollider>()!;
        cubeCollider.ContainsPoint(Vector3.Zero).Should().BeTrue();
        cubeCollider.ContainsPoint(Vector3.One * 2f).Should().BeFalse();
        WithMesh(Floor()).GetComponent<MeshCollider>()!.ContainsPoint(Vector3.Zero).Should().BeFalse();
    }

    [Fact]
    public void MeshAssetReferenceAndCookingSettingsSurviveYaml()
    {
        Mesh mesh = Floor();
        GameObject gameObject = new("Level collision");
        gameObject.AddComponent(new MeshCollider
        {
            MeshName = "Assets/Level.glb#Floor",
            SharedMesh = mesh,
            Convex = true,
            UseRenderMesh = false,
            CookingOptions = MeshColliderCookingOptions.EnableMeshCleaning,
            SubmeshMask = 3,
            IsTrigger = true
        });
        string yaml = new SceneSerializer().SerializeSceneToString([gameObject]);
        SceneLoader loader = new(null!);
        ComponentDeserializer.RegisterFactories(loader, new TestResources(mesh));

        MeshCollider loaded = loader.LoadSceneFromYaml(yaml)[0].GetComponent<MeshCollider>()!;

        yaml.Should().Contain("MeshCollider:").And.Contain("Mesh: Assets/Level.glb#Floor");
        yaml.Should().NotContain("MeshName:");
        loaded.SharedMesh.Should().BeSameAs(mesh);
        loaded.MeshName.Should().Be("Assets/Level.glb#Floor");
        loaded.Convex.Should().BeTrue();
        loaded.UseRenderMesh.Should().BeFalse();
        loaded.CookingOptions.Should().Be(MeshColliderCookingOptions.EnableMeshCleaning);
        loaded.SubmeshMask.Should().Be(3);
        loaded.IsTrigger.Should().BeTrue();
    }

    [Fact]
    public void CatalogBakeApiAndImporterGenerationExposeTheFeature()
    {
        ComponentCatalog.Find("Mesh Collider")!.ComponentType.Should().Be(typeof(MeshCollider));
        Mesh mesh = Floor();
        Physics.BakeMesh(mesh, convex: false).Should().BeTrue();

        ImportedModel imported = new();
        GameObject node = new("Architecture");
        node.AddComponent(new MeshRenderer { Mesh = mesh, MeshName = "Architecture", Material = null! });
        imported.ObjectsByPath.Add("Architecture", new ImportedObject(node, 0));

        ModelColliderGenerator.GenerateMeshColliders(imported).Should().Be(1);
        ModelColliderGenerator.GenerateMeshColliders(imported).Should().Be(0, "generation is idempotent");
        MeshCollider generated = node.GetComponent<MeshCollider>()!;
        generated.SharedMesh.Should().BeSameAs(mesh);
        generated.MeshName.Should().Be("Architecture");
    }
}
