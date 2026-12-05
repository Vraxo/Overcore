using AwesomeAssertions;
using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using Overcore.Serialization;
using Overcore.Tests.AnimationTests;
using System.Numerics;
using Xunit;

// As with the other World tests, the namespace is not 'Overcore.Tests.Physics' so the simple name `Physics` stays
// the engine's static query class rather than a namespace.
namespace Overcore.Tests.World;

/// <summary>
/// The joint layer: the Unity → Bepu mapping, the anchor/body-frame math, the break split, collision filtering,
/// serialization and the ragdoll builder. Everything here is a deterministic function of the inputs on a given
/// runtime, so the pins are exact where the math is exact and toleranced where the solver iterates. See
/// <c>docs/joints.md</c> §10.
/// </summary>
public class JointTests
{
    private const float StepSeconds = 1.0f / 60.0f;

    private sealed class BreakProbe : Script
    {
        public int Breaks { get; private set; }
        public float LastForce { get; private set; }
        public override void OnJointBreak(float breakForce)
        {
            Breaks++;
            LastForce = breakForce;
        }
    }

    private sealed class ContactProbe : Script
    {
        public int CollisionEnters { get; private set; }
        public override void OnCollisionEnter(Collision collision) => CollisionEnters++;
    }

    private static Scene StartScene(PhysicsSystem physics, AudioSystem audio, params GameObject[] gameObjects)
    {
        Scene scene = new(string.Empty, [.. gameObjects]);
        scene.Start(physics, audio);
        return scene;
    }

    private static void Advance(PhysicsSystem physics, int steps)
    {
        for (int step = 0; step < steps; step++)
        {
            physics.Update(StepSeconds);
        }
    }

    private static GameObject Body(string name, Vector3 position, float mass = 1.0f, bool gravity = true)
    {
        GameObject gameObject = new(name);
        gameObject.Transform.WorldPosition = position;
        gameObject.AddComponent(new BoxCollider { Size = new Vector3(0.4f, 0.4f, 0.4f) });
        gameObject.AddComponent(new RigidBody { Mass = mass, UseGravity = gravity });
        return gameObject;
    }

    [Fact]
    public void AWeldHoldsABodyAgainstGravityAtItsWorldAnchor()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject crate = Body("Crate", new Vector3(2.0f, 3.0f, 0.0f));
        FixedJoint weld = crate.AddComponent(new FixedJoint());

        _ = StartScene(physics, audio, crate);
        Advance(physics, 120);

        weld.IsAttached.Should().BeTrue("the weld attached to a world proxy");
        Vector3.Distance(crate.Transform.WorldPosition, new Vector3(2.0f, 3.0f, 0.0f))
            .Should().BeLessThan(0.05f, "a weld to the world holds the body where it was, against gravity");
    }

    [Fact]
    public void AHingeMotorReachesItsTargetVelocity()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject door = Body("Door", new Vector3(1.0f, 0.0f, 0.0f), gravity: false);
        HingeJoint hinge = door.AddComponent(new HingeJoint
        {
            Axis = Vector3.UnitY,
            UseMotor = true,
            MotorTargetVelocity = 90.0f,
            MotorForce = 1000.0f
        });

        _ = StartScene(physics, audio, door);
        Advance(physics, 120);

        hinge.IsAttached.Should().BeTrue();
        hinge.Velocity.Should().BeApproximately(90.0f, 5.0f, "the motor drives the hinge to its target speed");
    }

    [Fact]
    public void HingeLimitsClampTheSwing()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject door = Body("Door", new Vector3(1.0f, 0.0f, 0.0f), gravity: false);
        HingeJoint hinge = door.AddComponent(new HingeJoint
        {
            Axis = Vector3.UnitY,
            UseLimits = true,
            LimitsMin = -30.0f,
            LimitsMax = 30.0f
        });

        _ = StartScene(physics, audio, door);
        door.GetComponent<RigidBody>()!.AngularVelocity = new Vector3(0.0f, 10.0f, 0.0f);
        Advance(physics, 120);

        hinge.Angle.Should().BeApproximately(30.0f, 5.0f, "the swing ran up to the upper limit and stopped there");
    }

    [Fact]
    public void HingeLimitDiagnosticEarlyAngle()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject door = Body("Door", new Vector3(1.0f, 0.0f, 0.0f), gravity: false);
        HingeJoint hinge = door.AddComponent(new HingeJoint
        {
            Axis = Vector3.UnitY,
            UseLimits = true,
            LimitsMin = -30.0f,
            LimitsMax = 30.0f
        });

        _ = StartScene(physics, audio, door);
        door.GetComponent<RigidBody>()!.AngularVelocity = new Vector3(0.0f, 10.0f, 0.0f);
        Advance(physics, 5);
        float a5 = hinge.Angle;
        Advance(physics, 25);
        float a30 = hinge.Angle;
        Advance(physics, 30);
        float a60 = hinge.Angle;
        Advance(physics, 60);
        float a120 = hinge.Angle;
        a5.Should().Be(a120, $"DIAG a5={a5} a30={a30} a60={a60} a120={a120} attached={hinge.IsAttached}");
    }

    [Fact]
    public void AHingeSwingsUnderGravityAboutAHorizontalAxis()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        // A plank offset from a horizontal hinge: gravity pulls its centre of mass down and it swings about Z.
        GameObject plank = Body("Plank", new Vector3(1.0f, 0.0f, 0.0f));
        HingeJoint hinge = plank.AddComponent(new HingeJoint
        {
            Axis = Vector3.UnitZ,
            Anchor = new Vector3(-1.0f, 0.0f, 0.0f)
        });

        _ = StartScene(physics, audio, plank);
        Advance(physics, 90);

        MathF.Abs(hinge.Angle).Should().BeGreaterThan(10.0f, "gravity swung the plank about the horizontal hinge");
    }

    [Fact]
    public void ASpringSettlesAtItsRestLengthPlusTheWeightStretch()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject bob = Body("Bob", Vector3.Zero);
        bob.GetComponent<BoxCollider>()!.Size = new Vector3(0.2f, 0.2f, 0.2f);
        SpringJoint spring = bob.AddComponent(new SpringJoint
        {
            ConnectedAnchor = new Vector3(0.0f, 2.0f, 0.0f),
            AutoConfigureConnectedAnchor = false,
            Spring = 100.0f,
            Damper = 20.0f
        });

        _ = StartScene(physics, audio, bob);
        Advance(physics, 300);

        // The servo holds rest length 2; gravity stretches it by mg/k = 9.81/100 at equilibrium.
        float distance = Vector3.Distance(bob.Transform.WorldPosition, new Vector3(0.0f, 2.0f, 0.0f));
        distance.Should().BeApproximately(2.0f + 9.81f / 100.0f, 0.05f, "a damped spring settles under its weight");
        spring.IsAttached.Should().BeTrue();
    }

    [Fact]
    public void ADistanceLimitClampsTheSpring()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject bob = Body("Bob", Vector3.Zero);
        SpringJoint spring = bob.AddComponent(new SpringJoint
        {
            ConnectedAnchor = new Vector3(0.0f, 2.0f, 0.0f),
            AutoConfigureConnectedAnchor = false,
            Spring = 0.0f,
            MaxDistance = 1.0f
        });

        _ = StartScene(physics, audio, bob);
        Advance(physics, 120);

        float distance = Vector3.Distance(bob.Transform.WorldPosition, new Vector3(0.0f, 2.0f, 0.0f));
        distance.Should().BeApproximately(1.0f, 0.05f, "the distance limit holds the bob at the maximum length");
    }

    [Fact]
    public void ACharacterJointHoldsItsAnchorLikeABallSocket()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        // The centre of mass sits on the anchor, so gravity makes no torque: the bone hangs at its anchor.
        GameObject bone = Body("Bone", new Vector3(1.0f, 0.0f, 0.0f));
        CharacterJoint joint = bone.AddComponent(new CharacterJoint
        {
            ConnectedAnchor = new Vector3(1.0f, 0.0f, 0.0f),
            AutoConfigureConnectedAnchor = false,
            Axis = Vector3.UnitX,
            Swing1Limit = 30.0f,
            Swing2Limit = 30.0f,
            LowTwistLimit = -10.0f,
            HighTwistLimit = 10.0f
        });

        _ = StartScene(physics, audio, bone);
        Advance(physics, 120);

        joint.IsAttached.Should().BeTrue();
        Vector3.Distance(bone.Transform.WorldPosition, new Vector3(1.0f, 0.0f, 0.0f))
            .Should().BeLessThan(0.05f, "the ball socket holds the bone's anchor at the world anchor");
    }

    [Fact]
    public void EnableCollisionFalseSuppressesTheConnectedPairAndTrueRestoresIt()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject a = Body("A", Vector3.Zero);
        GameObject b = Body("B", Vector3.Zero);
        ContactProbe probe = a.AddComponent(new ContactProbe());

        FixedJoint weld = a.AddComponent(new FixedJoint
        {
            ConnectedBody = b.GetComponent<RigidBody>(),
            EnableCollision = false
        });

        _ = StartScene(physics, audio, a, b);
        Advance(physics, 10);

        probe.CollisionEnters.Should().Be(0, "a joint with collision disabled suppresses its pair");

        weld.EnableCollision = true;
        Advance(physics, 10);

        probe.CollisionEnters.Should().BeGreaterThan(0, "re-enabling collision lets the overlapping pair report");
    }

    [Fact]
    public void BreakForceFiresOnJointBreakOnceAndDetaches()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject crate = Body("Crate", new Vector3(0.0f, 1.0f, 0.0f));
        BreakProbe probe = crate.AddComponent(new BreakProbe());
        FixedJoint weld = crate.AddComponent(new FixedJoint { BreakForce = 50.0f });

        _ = StartScene(physics, audio, crate);
        Advance(physics, 5);
        weld.IsAttached.Should().BeTrue();

        // A violent kick makes the weld apply far more than 50 N to hold the body, so it breaks.
        crate.GetComponent<RigidBody>()!.Velocity = new Vector3(100.0f, 0.0f, 0.0f);
        Advance(physics, 3);

        probe.Breaks.Should().Be(1, "the joint broke once");
        probe.LastForce.Should().BeGreaterThan(50.0f);
        weld.IsBroken.Should().BeTrue();
        weld.IsAttached.Should().BeFalse("a broken joint constrains nothing");

        Advance(physics, 30);
        probe.Breaks.Should().Be(1, "a broken joint does not break again");
    }

    [Fact]
    public void AJointReattachesAfterItsBodyIsRebuilt()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject crate = Body("Crate", new Vector3(0.0f, 2.0f, 0.0f));
        FixedJoint weld = crate.AddComponent(new FixedJoint());

        _ = StartScene(physics, audio, crate);
        Advance(physics, 10);
        weld.IsAttached.Should().BeTrue();

        crate.GetComponent<RigidBody>()!.Rebuild();
        Advance(physics, 10);

        weld.IsAttached.Should().BeTrue("the joint reattached to the rebuilt body's new handle");
        Advance(physics, 60);
        Vector3.Distance(crate.Transform.WorldPosition, new Vector3(0.0f, 2.0f, 0.0f))
            .Should().BeLessThan(0.05f, "the reattached weld still holds the body");
    }

    [Fact]
    public void JointPropertiesAndConnectedBodyRoundTripThroughYaml()
    {
        GameObject anchor = Body("Anchor", Vector3.Zero);
        GameObject door = Body("Door", new Vector3(1.0f, 0.0f, 0.0f));
        HingeJoint hinge = door.AddComponent(new HingeJoint
        {
            ConnectedBody = anchor.GetComponent<RigidBody>(),
            Axis = new Vector3(0.0f, 0.0f, 1.0f),
            Anchor = new Vector3(0.0f, 0.5f, 0.0f),
            AutoConfigureConnectedAnchor = false,
            ConnectedAnchor = new Vector3(0.0f, 0.25f, 0.0f),
            UseMotor = true,
            MotorTargetVelocity = 45.0f,
            MotorForce = 250.0f,
            UseLimits = true,
            LimitsMin = -60.0f,
            LimitsMax = 60.0f,
            BreakForce = 1234.0f,
            EnableCollision = true
        });

        SceneSerializer serializer = new();
        string yaml = serializer.SerializeSceneToString([anchor, door]);
        yaml.Should().Contain("HingeJoint:");
        yaml.Should().Contain("Component: RigidBody", "the connected body is a serialized component reference");

        SceneLoader loader = new(null!);
        ComponentDeserializer.RegisterFactories(loader, null!);
        List<GameObject> loaded = loader.LoadSceneFromYaml(yaml);

        GameObject loadedDoor = loaded.Single(go => go.Name == "Door");
        GameObject loadedAnchor = loaded.Single(go => go.Name == "Anchor");
        HingeJoint loadedHinge = loadedDoor.GetComponent<HingeJoint>()!;

        loadedHinge.Should().NotBeNull();
        loadedHinge.ConnectedBody.Should().BeSameAs(loadedAnchor.GetComponent<RigidBody>());
        loadedHinge.Axis.Should().Be(new Vector3(0.0f, 0.0f, 1.0f));
        loadedHinge.Anchor.Should().Be(new Vector3(0.0f, 0.5f, 0.0f));
        loadedHinge.ConnectedAnchor.Should().Be(new Vector3(0.0f, 0.25f, 0.0f));
        loadedHinge.AutoConfigureConnectedAnchor.Should().BeFalse();
        loadedHinge.UseMotor.Should().BeTrue();
        loadedHinge.MotorTargetVelocity.Should().Be(45.0f);
        loadedHinge.MotorForce.Should().Be(250.0f);
        loadedHinge.UseLimits.Should().BeTrue();
        loadedHinge.LimitsMin.Should().Be(-60.0f);
        loadedHinge.LimitsMax.Should().Be(60.0f);
        loadedHinge.BreakForce.Should().Be(1234.0f);
        loadedHinge.EnableCollision.Should().BeTrue();
    }

    [Fact]
    public void ARagdollGetsABodyAndCapsulePerBoneAndAJointPerNonRootBone()
    {
        GameObject hips = new("Hips");
        hips.Transform.WorldPosition = new Vector3(0.0f, 1.0f, 0.0f);
        GameObject spine = new("Spine");
        spine.Transform.WorldPosition = new Vector3(0.0f, 1.3f, 0.0f);
        spine.Transform.Parent = hips.Transform;
        GameObject head = new("Head");
        head.Transform.WorldPosition = new Vector3(0.0f, 1.6f, 0.0f);
        head.Transform.Parent = spine.Transform;

        IReadOnlyList<GameObject> bones = RagdollBuilder.Create(hips);

        bones.Should().HaveCount(3);
        foreach (GameObject bone in bones)
        {
            bone.GetComponent<RigidBody>().Should().NotBeNull($"'{bone.Name}' is a ragdoll bone");
            bone.GetComponent<CapsuleCollider>().Should().NotBeNull();
        }

        hips.GetComponent<CharacterJoint>().Should().BeNull("the root bone has no parent to tie to");

        CharacterJoint spineJoint = spine.GetComponent<CharacterJoint>()!;
        CharacterJoint headJoint = head.GetComponent<CharacterJoint>()!;
        spineJoint.Should().NotBeNull();
        headJoint.Should().NotBeNull();
        spineJoint.ConnectedBody.Should().BeSameAs(hips.GetComponent<RigidBody>());
        headJoint.ConnectedBody.Should().BeSameAs(spine.GetComponent<RigidBody>());
    }

    [Fact]
    public void ARagdollHoldsTogetherUnderGravity()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject hips = new("Hips");
        hips.Transform.WorldPosition = new Vector3(0.0f, 2.0f, 0.0f);
        GameObject spine = new("Spine");
        spine.Transform.Parent = hips.Transform;
        spine.Transform.WorldPosition = new Vector3(0.0f, 2.3f, 0.0f);
        GameObject head = new("Head");
        head.Transform.Parent = spine.Transform;
        head.Transform.WorldPosition = new Vector3(0.0f, 2.6f, 0.0f);

        RagdollBuilder.Create(hips, new RagdollBuilder.Options { TotalMass = 30.0f, Thickness = 0.08f });
        _ = StartScene(physics, audio, hips, spine, head);
        Advance(physics, 90);

        // The joints keep the bones near one another rather than letting them fall apart.
        Vector3.Distance(spine.Transform.WorldPosition, hips.Transform.WorldPosition)
            .Should().BeLessThan(1.0f, "the spine stays tied to the hips");
        Vector3.Distance(head.Transform.WorldPosition, spine.Transform.WorldPosition)
            .Should().BeLessThan(1.0f, "the head stays tied to the spine");
    }

    [Fact]
    public void RagdollDiagnostic()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject hips = new("Hips");
        hips.Transform.WorldPosition = new Vector3(0.0f, 2.0f, 0.0f);
        GameObject spine = new("Spine");
        spine.Transform.Parent = hips.Transform;
        spine.Transform.WorldPosition = new Vector3(0.0f, 2.3f, 0.0f);
        GameObject head = new("Head");
        head.Transform.Parent = spine.Transform;
        head.Transform.WorldPosition = new Vector3(0.0f, 2.6f, 0.0f);

        RagdollBuilder.Create(hips, new RagdollBuilder.Options { TotalMass = 30.0f, Thickness = 0.08f });
        _ = StartScene(physics, audio, hips, spine, head);
        CharacterJoint spineJoint = spine.GetComponent<CharacterJoint>()!;
        CharacterJoint headJoint = head.GetComponent<CharacterJoint>()!;

        Advance(physics, 1);
        float d1 = Vector3.Distance(spine.Transform.WorldPosition, hips.Transform.WorldPosition);
        bool attached1 = spineJoint.IsAttached;
        Advance(physics, 89);
        float d90 = Vector3.Distance(spine.Transform.WorldPosition, hips.Transform.WorldPosition);
        Vector3 hipsPos = hips.Transform.WorldPosition;
        Vector3 spinePos = spine.Transform.WorldPosition;
        d90.Should().BeLessThan(1.0f,
            $"DIAG d1={d1} attached1={attached1} attachedNow={spineJoint.IsAttached}/{headJoint.IsAttached} hips={hipsPos} spine={spinePos}");
    }

    [Fact]
    public void AFullyLockedConfigurableJointHoldsABodyLikeAWeld()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        // Every motion defaults to Locked: three linear axis limits plus a twist limit and a zero swing cone
        // constrain all six degrees of freedom, which is a weld by another name.
        GameObject crate = Body("Crate", new Vector3(2.0f, 3.0f, 0.0f));
        ConfigurableJoint joint = crate.AddComponent(new ConfigurableJoint());

        _ = StartScene(physics, audio, crate);
        Advance(physics, 120);

        joint.IsAttached.Should().BeTrue();
        Vector3.Distance(crate.Transform.WorldPosition, new Vector3(2.0f, 3.0f, 0.0f))
            .Should().BeLessThan(0.05f, "a fully locked configurable joint holds the body against gravity");
    }

    [Fact]
    public void AConfigurableJointFreeAxisFallsWhileTheLockedAxesHold()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject crate = Body("Crate", new Vector3(0.0f, 3.0f, 0.0f));
        crate.AddComponent(new ConfigurableJoint
        {
            XMotion = ConfigurableJointMotion.Locked,
            YMotion = ConfigurableJointMotion.Free,
            ZMotion = ConfigurableJointMotion.Locked
        });

        _ = StartScene(physics, audio, crate);
        Advance(physics, 60);

        crate.Transform.WorldPosition.Y.Should().BeLessThan(0.0f, "the free Y axis lets gravity pull the body down");
        MathF.Abs(crate.Transform.WorldPosition.X).Should().BeLessThan(0.05f, "the locked X axis holds");
        MathF.Abs(crate.Transform.WorldPosition.Z).Should().BeLessThan(0.05f, "the locked Z axis holds");
    }

    [Fact]
    public void AConfigurableJointLimitedAxisClampsTheFall()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject crate = Body("Crate", new Vector3(0.0f, 3.0f, 0.0f));
        crate.AddComponent(new ConfigurableJoint
        {
            XMotion = ConfigurableJointMotion.Locked,
            YMotion = ConfigurableJointMotion.Limited,
            ZMotion = ConfigurableJointMotion.Locked,
            LinearLimitDistance = 1.0f
        });

        _ = StartScene(physics, audio, crate);
        Advance(physics, 120);

        // The body falls until the Y offset reaches the -1 limit, one metre below where it started.
        crate.Transform.WorldPosition.Y.Should().BeApproximately(2.0f, 0.15f, "the limited Y axis stops the fall at the limit");
    }

    [Fact]
    public void AConfigurableJointLinearDriveReachesItsTargetOffset()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject crate = Body("Crate", Vector3.Zero, gravity: false);
        crate.AddComponent(new ConfigurableJoint
        {
            XMotion = ConfigurableJointMotion.Free,
            YMotion = ConfigurableJointMotion.Locked,
            ZMotion = ConfigurableJointMotion.Locked,
            XDriveSpring = 200.0f,
            XDriveDamper = 30.0f,
            TargetPosition = new Vector3(1.0f, 0.0f, 0.0f)
        });

        _ = StartScene(physics, audio, crate);
        Advance(physics, 300);

        crate.Transform.WorldPosition.X.Should().BeApproximately(1.0f, 0.1f, "the X drive servos the body to its target offset");
        MathF.Abs(crate.Transform.WorldPosition.Y).Should().BeLessThan(0.05f);
        MathF.Abs(crate.Transform.WorldPosition.Z).Should().BeLessThan(0.05f);
    }

    [Fact]
    public void ConfigurableJointPropertiesRoundTripThroughYaml()
    {
        GameObject anchor = Body("Anchor", Vector3.Zero);
        GameObject slider = Body("Slider", new Vector3(1.0f, 0.0f, 0.0f));
        slider.AddComponent(new ConfigurableJoint
        {
            ConnectedBody = anchor.GetComponent<RigidBody>(),
            XMotion = ConfigurableJointMotion.Free,
            YMotion = ConfigurableJointMotion.Limited,
            ZMotion = ConfigurableJointMotion.Locked,
            AngularXMotion = ConfigurableJointMotion.Limited,
            AngularYMotion = ConfigurableJointMotion.Free,
            AngularZMotion = ConfigurableJointMotion.Locked,
            LinearLimitDistance = 0.75f,
            LowAngularXLimit = -45.0f,
            HighAngularXLimit = 60.0f,
            AngularYLimit = 25.0f,
            AngularZLimit = 35.0f,
            TargetPosition = new Vector3(0.1f, 0.2f, 0.3f),
            TargetVelocity = new Vector3(0.4f, 0.0f, 0.0f),
            TargetRotation = new Vector3(10.0f, 20.0f, 30.0f),
            XDriveSpring = 100.0f,
            XDriveDamper = 10.0f,
            XDriveMaximumForce = 500.0f,
            SlerpDriveSpring = 50.0f,
            SlerpDriveDamper = 5.0f,
            SlerpDriveMaximumForce = 200.0f,
            BreakForce = 999.0f,
            EnableCollision = true
        });

        SceneSerializer serializer = new();
        string yaml = serializer.SerializeSceneToString([anchor, slider]);
        yaml.Should().Contain("ConfigurableJoint:");

        SceneLoader loader = new(null!);
        ComponentDeserializer.RegisterFactories(loader, null!);
        List<GameObject> loaded = loader.LoadSceneFromYaml(yaml);

        GameObject loadedSlider = loaded.Single(go => go.Name == "Slider");
        GameObject loadedAnchor = loaded.Single(go => go.Name == "Anchor");
        ConfigurableJoint joint = loadedSlider.GetComponent<ConfigurableJoint>()!;

        joint.Should().NotBeNull();
        joint.ConnectedBody.Should().BeSameAs(loadedAnchor.GetComponent<RigidBody>());
        joint.XMotion.Should().Be(ConfigurableJointMotion.Free);
        joint.YMotion.Should().Be(ConfigurableJointMotion.Limited);
        joint.ZMotion.Should().Be(ConfigurableJointMotion.Locked);
        joint.AngularXMotion.Should().Be(ConfigurableJointMotion.Limited);
        joint.AngularYMotion.Should().Be(ConfigurableJointMotion.Free);
        joint.AngularZMotion.Should().Be(ConfigurableJointMotion.Locked);
        joint.LinearLimitDistance.Should().Be(0.75f);
        joint.LowAngularXLimit.Should().Be(-45.0f);
        joint.HighAngularXLimit.Should().Be(60.0f);
        joint.AngularYLimit.Should().Be(25.0f);
        joint.AngularZLimit.Should().Be(35.0f);
        joint.TargetPosition.Should().Be(new Vector3(0.1f, 0.2f, 0.3f));
        joint.TargetVelocity.Should().Be(new Vector3(0.4f, 0.0f, 0.0f));
        joint.TargetRotation.Should().Be(new Vector3(10.0f, 20.0f, 30.0f));
        joint.XDriveSpring.Should().Be(100.0f);
        joint.XDriveDamper.Should().Be(10.0f);
        joint.XDriveMaximumForce.Should().Be(500.0f);
        joint.SlerpDriveSpring.Should().Be(50.0f);
        joint.SlerpDriveDamper.Should().Be(5.0f);
        joint.SlerpDriveMaximumForce.Should().Be(200.0f);
        joint.BreakForce.Should().Be(999.0f);
        joint.EnableCollision.Should().BeTrue();
    }

    [Fact]
    public void CreateFromAvatarBuildsMajorBonesAndReadsJointLimitsFromMuscleRanges()
    {
        HumanDescription description = HumanoidFixtures.StraightRig();
        HumanBone thigh = description.Human.Find(human => human.HumanName == HumanBodyBones.LeftUpperLeg)!;
        thigh.Limit.UseDefaultValues = false;
        thigh.Limit.Min = new Vector3(-0.5f, -0.25f, -1.0f);
        thigh.Limit.Max = new Vector3(1.0f, 1.0f, 0.5f);
        Avatar avatar = HumanoidFixtures.BuildAvatar(description);

        GameObject root = BuildLiveRig(description);
        IReadOnlyList<GameObject> bones = RagdollBuilder.CreateFromAvatar(root, avatar);

        // The straight rig maps fifteen of the major bones (no chest, neck or shoulders).
        bones.Should().HaveCount(15);
        foreach (GameObject bone in bones)
        {
            bone.GetComponent<RigidBody>().Should().NotBeNull($"'{bone.Name}' is a ragdoll bone");
            bone.GetComponent<CapsuleCollider>().Should().NotBeNull();
        }

        GameObject hips = bones.Single(bone => bone.Name == "Hips");
        hips.GetComponent<CharacterJoint>().Should().BeNull("the hips are the ragdoll root");

        GameObject leftUpperLeg = bones.Single(bone => bone.Name == "LeftUpperLeg");
        CharacterJoint joint = leftUpperLeg.GetComponent<CharacterJoint>()!;
        joint.ConnectedBody.Should().BeSameAs(hips.GetComponent<RigidBody>());

        // Muscle units are quarter-turns: the swing cone is the widest swing range (1 -> 90 degrees) and the
        // twist bounds are the twist muscle's ends (-1 -> -90, 0.5 -> 45).
        joint.Swing1Limit.Should().BeApproximately(90.0f, 1e-3f);
        joint.Swing2Limit.Should().BeApproximately(90.0f, 1e-3f);
        joint.LowTwistLimit.Should().BeApproximately(-90.0f, 1e-3f);
        joint.HighTwistLimit.Should().BeApproximately(45.0f, 1e-3f);
    }

    [Fact]
    public void JointDemoSceneBuildsAllFourExhibits()
    {
        List<GameObject> objects = JointDemoScene.Create();

        GameObject door = objects.Single(go => go.Name == "Door");
        door.GetComponent<HingeJoint>().Should().NotBeNull("the door is a motor-driven hinge");
        door.GetComponent<HingeJoint>()!.UseMotor.Should().BeTrue();

        List<GameObject> chain = objects.Where(go => go.Name.StartsWith("Chain Link", StringComparison.Ordinal)).ToList();
        chain.Should().HaveCount(5);
        foreach (GameObject link in chain)
        {
            link.GetComponent<CharacterJoint>().Should().NotBeNull();
            link.GetComponent<RigidBody>().Should().NotBeNull();
        }

        chain[0].GetComponent<CharacterJoint>()!.ConnectedBody.Should().BeNull("the top link hangs from the world");
        chain[1].GetComponent<CharacterJoint>()!.ConnectedBody.Should().BeSameAs(chain[0].GetComponent<RigidBody>());

        GameObject hips = objects.Single(go => go.Name == "Hips");
        hips.GetComponent<RigidBody>().Should().NotBeNull("the ragdoll root is a body");
        hips.GetComponent<CharacterJoint>().Should().BeNull("the ragdoll root has no parent joint");
        objects.Single(go => go.Name == "Spine").GetComponent<CharacterJoint>().Should().NotBeNull();

        GameObject weight = objects.Single(go => go.Name == "Suspension Weight");
        weight.GetComponent<SpringJoint>().Should().NotBeNull();

        GameObject floor = objects.Single(go => go.Name == "Floor");
        floor.GetComponent<BoxCollider>().Should().NotBeNull();
        floor.GetComponent<RigidBody>().Should().BeNull("the floor is a static collider");
    }

    [Fact]
    public void JointDemoSceneSuspensionHoldsItsWeightAboveTheFloor()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        List<GameObject> objects = JointDemoScene.Create();
        _ = StartScene(physics, audio, objects.ToArray());
        Advance(physics, 300);

        GameObject weight = objects.Single(go => go.Name == "Suspension Weight");
        SpringJoint spring = weight.GetComponent<SpringJoint>()!;
        spring.IsAttached.Should().BeTrue();

        // Rest length 2 (the anchor distance at attach) plus the weight stretch mg/k = 5*9.81/100.
        float distance = Vector3.Distance(weight.Transform.WorldPosition, new Vector3(6.0f, 4.0f, 0.0f));
        distance.Should().BeApproximately(2.0f + (5.0f * 9.81f / 100.0f), 0.15f, "the spring holds the weight at rest length plus its stretch");
        weight.Transform.WorldPosition.Y.Should().BeGreaterThan(0.8f, "the weight hangs above the floor");
    }

    /// <summary>
    /// Builds a live bone hierarchy from a description's T-pose rows, so an avatar's bone paths resolve against real
    /// transforms the way they do in a loaded scene.
    /// </summary>
    private static GameObject BuildLiveRig(HumanDescription description)
    {
        Dictionary<string, GameObject> byPath = [];
        GameObject? root = null;
        foreach (SkeletonBone row in description.Skeleton)
        {
            string[] segments = row.Name.Split('/');
            GameObject bone = new(segments[^1]);
            bone.Transform.Position = row.Position;
            bone.Transform.Rotation = row.Rotation;

            if (segments.Length > 1)
            {
                string parentPath = string.Join('/', segments[..^1]);
                bone.Transform.Parent = byPath[parentPath].Transform;
            }
            else
            {
                root = bone;
            }

            byPath[row.Name] = bone;
        }

        return root!;
    }
}
