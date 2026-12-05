using Overcore.Core;
using Overcore.Rendering;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// A showcase scene for the joint family: a motor-driven <see cref="HingeJoint"/> door, a hanging chain of
/// <see cref="CharacterJoint"/> links, a <see cref="RagdollBuilder"/> ragdoll, and a <see cref="SpringJoint"/>
/// suspension — over a static floor, with a camera and a sun. See <c>docs/joints.md</c> §13.
/// </summary>
/// <remarks>
/// <para>
/// The builder is pure scene data: it adds colliders, bodies and joints but starts no simulation, so it is buildable
/// and testable without a graphics context. Pass an <see cref="IResourceManager"/> to give the box exhibits a white
/// material and a cube mesh; with none, the scene is physics-only (still inspectable through the collider and joint
/// gizmos). The ragdoll is capsule physics without a mesh, since the engine has no built-in capsule mesh.
/// </para>
/// <para>
/// Box exhibits use the engine's usual pairing — <see cref="Transform.Scale"/> carries the size, the
/// <see cref="BoxCollider"/> is a unit box, and the visual is a unit cube — so the collider, the inertia and the
/// drawn shape all agree. Joint anchors are authored in that unit-local space.
/// </para>
/// </remarks>
public static class JointDemoScene
{
    /// <summary>Builds the showcase objects. The caller wraps them in a <see cref="Scene"/>.</summary>
    /// <param name="resources">When provided, supplies the white texture and cube mesh for the box exhibits.</param>
    public static List<GameObject> Create(IResourceManager? resources = null)
    {
        Material? material = resources is null
            ? null
            : new Material(resources.GetTexture("White"), "White") { SpecularIntensity = 0.2f };
        Mesh? cube = material is null ? null : (resources!.GetMesh("Cube") ?? Mesh.CreateCube());

        List<GameObject> objects = [];

        objects.Add(CreateCamera());
        objects.Add(CreateSun());
        objects.Add(Floor(material));

        objects.Add(Door(material, cube));
        objects.AddRange(Chain(material, cube));
        objects.AddRange(Ragdoll());
        objects.Add(Suspension(material, cube));

        return objects;
    }

    private static GameObject CreateCamera()
    {
        GameObject go = new("Demo Camera");
        go.Transform.Position = new Vector3(0f, 3.5f, 13f);
        go.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.15f);
        go.AddComponent(new Camera());
        return go;
    }

    private static GameObject CreateSun()
    {
        GameObject go = new("Demo Sun");
        go.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(0.8f, -0.9f, 0f);
        go.AddComponent(new Light { Type = LightType.Directional, Intensity = 1.1f, AmbientStrength = 0.35f });
        return go;
    }

    private static GameObject Floor(Material? material)
    {
        GameObject go = new("Floor");
        go.Transform.Position = new Vector3(0f, 0f, 0f);
        go.AddComponent(new BoxCollider { Size = new Vector3(30f, 1f, 30f), Center = new Vector3(0f, -0.5f, 0f) });
        if (material is not null)
        {
            go.AddComponent(new MeshRenderer
            {
                Mesh = Mesh.CreatePlane(30f),
                MeshName = "Plane",
                Material = material
            });
        }

        return go;
    }

    /// <summary>A door on a vertical hinge, motor-driven open against its ±90° limits.</summary>
    private static GameObject Door(Material? material, Mesh? cube)
    {
        GameObject door = Box("Door", new Vector3(-6f, 1.3f, 0f), new Vector3(1.2f, 2.4f, 0.12f), 8f, material, cube);
        door.AddComponent(new HingeJoint
        {
            // The hinge runs down the door's left edge; the axis is the door's local up.
            Anchor = new Vector3(-0.5f, 0f, 0f),
            Axis = Vector3.UnitY,
            ConnectedBody = null,
            UseMotor = true,
            MotorTargetVelocity = 45f,
            MotorForce = 300f,
            UseLimits = true,
            LimitsMin = -90f,
            LimitsMax = 90f
        });
        return door;
    }

    /// <summary>Five links hung from a world anchor, each tied to the one above by a character joint.</summary>
    private static List<GameObject> Chain(Material? material, Mesh? cube)
    {
        const int links = 5;
        Vector3 size = new(0.35f, 0.5f, 0.35f);
        List<GameObject> chain = [];
        RigidBody? previous = null;

        for (int i = 0; i < links; i++)
        {
            GameObject link = Box($"Chain Link {i}", new Vector3(-2f, 4f - (i * 0.5f), 0f), size, 0.5f, material, cube);
            RigidBody body = link.GetComponent<RigidBody>()!;
            link.AddComponent(new CharacterJoint
            {
                ConnectedBody = previous,
                Anchor = new Vector3(0f, 0.5f, 0f),
                AutoConfigureConnectedAnchor = true,
                Axis = Vector3.UnitY,
                Swing1Limit = 60f,
                Swing2Limit = 60f,
                LowTwistLimit = -30f,
                HighTwistLimit = 30f,
                EnableCollision = false
            });
            chain.Add(link);
            previous = body;
        }

        return chain;
    }

    /// <summary>A small ragdoll dropped above the floor: trunk, head, two arms and two two-segment legs.</summary>
    private static List<GameObject> Ragdoll()
    {
        GameObject hips = Bone("Hips", new Vector3(2f, 3f, 0f), null);
        GameObject spine = Bone("Spine", new Vector3(2f, 3.3f, 0f), hips);
        Bone("Head", new Vector3(2f, 3.6f, 0f), spine);
        Bone("LeftUpperArm", new Vector3(1.7f, 3.25f, 0f), spine);
        Bone("RightUpperArm", new Vector3(2.3f, 3.25f, 0f), spine);
        GameObject leftUpperLeg = Bone("LeftUpperLeg", new Vector3(1.85f, 2.7f, 0f), hips);
        Bone("LeftLowerLeg", new Vector3(1.85f, 2.25f, 0f), leftUpperLeg);
        GameObject rightUpperLeg = Bone("RightUpperLeg", new Vector3(2.15f, 2.7f, 0f), hips);
        Bone("RightLowerLeg", new Vector3(2.15f, 2.25f, 0f), rightUpperLeg);

        RagdollBuilder.Create(hips, new RagdollBuilder.Options { TotalMass = 40f, Thickness = 0.09f });

        // Return the whole subtree so the caller adds every bone to the scene, root first.
        List<GameObject> bones = [];
        Collect(hips, bones);
        return bones;
    }

    /// <summary>A weight bobbing on a spring from a world anchor four metres up.</summary>
    private static GameObject Suspension(Material? material, Mesh? cube)
    {
        GameObject weight = Box("Suspension Weight", new Vector3(6f, 2f, 0f), new Vector3(0.8f, 0.8f, 0.8f), 5f, material, cube);
        weight.AddComponent(new SpringJoint
        {
            Anchor = Vector3.Zero,
            ConnectedBody = null,
            ConnectedAnchor = new Vector3(6f, 4f, 0f),
            AutoConfigureConnectedAnchor = false,
            Spring = 100f,
            Damper = 10f
        });
        return weight;
    }

    /// <summary>A box body sized by its transform: a unit box collider and (optionally) a unit cube visual.</summary>
    private static GameObject Box(string name, Vector3 position, Vector3 size, float mass, Material? material, Mesh? cube)
    {
        GameObject go = new(name);
        go.Transform.Position = position;
        go.Transform.Scale = size;
        go.AddComponent(new BoxCollider { Size = Vector3.One });
        go.AddComponent(new RigidBody { Mass = mass });
        if (material is not null && cube is not null)
        {
            go.AddComponent(new MeshRenderer { Mesh = cube, MeshName = "Cube", Material = material });
        }

        return go;
    }

    private static GameObject Bone(string name, Vector3 worldPosition, GameObject? parent)
    {
        GameObject go = new(name);
        if (parent is not null)
        {
            go.Transform.Parent = parent.Transform;
        }

        go.Transform.WorldPosition = worldPosition;
        return go;
    }

    private static void Collect(GameObject bone, List<GameObject> bones)
    {
        bones.Add(bone);
        foreach (Transform child in bone.Transform.Children)
        {
            Collect(child.GameObject, bones);
        }
    }
}
