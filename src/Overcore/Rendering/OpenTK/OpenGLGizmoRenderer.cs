using Overcore.Components;
using Overcore.Core;
using Overcore.Navigation;
using Overcore.Core.Physics;
using System.Numerics;

namespace Overcore.Rendering.OpenTK;

internal class OpenGLGizmoRenderer
{
    private readonly OpenGLDebugRenderer _debugRenderer;

    private static readonly Vector3 DirectionalLightColor = new(1.0f, 0.9f, 0.2f);
    private static readonly Vector3 SpotlightColor = new(1.0f, 0.9f, 0.2f);
    private static readonly Vector3 StaticBodyColor = new(0.2f, 0.8f, 0.2f);
    private static readonly Vector3 DynamicBodyColor = new(0.8f, 0.2f, 0.8f);
    private static readonly Vector3 ParticleShapeColor = new(0.35f, 0.85f, 1.0f);
    private static readonly Vector3 NavMeshEdgeColor = new(0.15f, 0.75f, 0.95f);
    private static readonly Vector3 NavMeshBoundaryColor = new(0.05f, 0.45f, 0.85f);
    private static readonly Vector3 NavAgentColor = new(0.95f, 0.65f, 0.15f);
    private static readonly Vector3 NavPathColor = new(1.0f, 0.25f, 0.25f);
    private static readonly Vector3 NavObstacleColor = new(0.95f, 0.35f, 0.2f);
    private static readonly Vector3 JointColor = new(1.0f, 0.65f, 0.2f);
    private static readonly Vector3 JointBrokenColor = new(0.9f, 0.2f, 0.2f);
    private static readonly Vector3 JointAxisColor = new(0.3f, 0.8f, 1.0f);
    private static readonly Vector3 JointLimitColor = new(1.0f, 0.9f, 0.3f);

    private const float GizmoScale = 2.0f;
    private const float ArrowHeadSize = 0.25f;
    private const float ArrowLength = 1.0f * GizmoScale;
    private const float CircleRadius = 0.5f * GizmoScale;
    private const int CircleSegments = 16;

    public OpenGLGizmoRenderer(OpenGLDebugRenderer debugRenderer)
    {
        _debugRenderer = debugRenderer;
    }

    public void Render(IEnumerable<GameObject> gameObjects, GameObject? selectedObject, bool showPhysicsColliders)
    {
        _debugRenderer.Clear();

        if (selectedObject?.GetComponent<Light>() is Light light)
        {
            DrawLightGizmo(light);
        }

        if (selectedObject?.GetComponent<ParticleSystem>() is ParticleSystem particleSystem)
        {
            DrawParticleSystemGizmo(particleSystem);
        }

        if (selectedObject?.GetComponent<NavMeshSurface>() is NavMeshSurface selectedSurface)
        {
            DrawNavMeshSurfaceGizmo(selectedSurface);
        }

        if (selectedObject?.GetComponent<NavMeshAgent>() is NavMeshAgent selectedAgent)
        {
            DrawNavMeshAgentGizmo(selectedAgent);
        }

        if (selectedObject?.GetComponent<NavMeshObstacle>() is NavMeshObstacle selectedObstacle)
        {
            DrawNavMeshObstacleGizmo(selectedObstacle);
        }

        if (selectedObject is not null)
        {
            foreach (AudioSource audioSource in selectedObject.GetComponents<AudioSource>())
            {
                DrawAudioSourceGizmo(audioSource);
            }

            foreach (AudioReverbZone reverbZone in selectedObject.GetComponents<AudioReverbZone>())
            {
                DrawAudioReverbZoneGizmo(reverbZone);
            }

            foreach (Joint joint in selectedObject.GetComponents<Joint>())
            {
                DrawJointGizmo(joint);
            }
        }

        if (!showPhysicsColliders)
        {
            return;
        }

        foreach (GameObject gameObject in gameObjects)
        {
            DrawRigidBodyGizmo(gameObject);
            foreach (MeshCollider meshCollider in gameObject.GetComponents<MeshCollider>())
            {
                DrawMeshColliderGizmo(meshCollider);
            }
        }
    }

    private void DrawMeshColliderGizmo(MeshCollider collider)
    {
        if (collider.GameObject is not { } gameObject || collider.GetCookedMesh() is not { } cooked)
        {
            return;
        }

        RigidBody? body = gameObject.GetComponent<RigidBody>();
        Vector3 color = body is null ? StaticBodyColor : GetRigidBodyGizmoColor(body);
        Transform transform = gameObject.Transform;
        transform.GetWorldTransform(out Vector3 position, out Quaternion rotation, out Vector3 scale);
        scale = MeshCollider.SafeScale(scale);

        Vector3 TransformPoint(Vector3 point) => position + Vector3.Transform(
            (point + collider.Center) * scale, rotation);

        foreach (CollisionTriangle triangle in cooked.Triangles)
        {
            Vector3 a = TransformPoint(triangle.A);
            Vector3 b = TransformPoint(triangle.B);
            Vector3 c = TransformPoint(triangle.C);
            _debugRenderer.AddLine(a, b, color);
            _debugRenderer.AddLine(b, c, color);
            _debugRenderer.AddLine(c, a, color);
        }
    }

    private void DrawLightGizmo(Light light)
    {
        switch (light.Type)
        {
            case LightType.Directional:
                DrawDirectionalLightGizmo(light);
                break;
            case LightType.Spot:
                DrawSpotlightGizmo(light);
                break;
        }
    }

    private void DrawDirectionalLightGizmo(Light light)
    {
        if (light.GameObject is null)
        {
            return;
        }

        Transform transform = light.GameObject.Transform;
        Vector3 color = DirectionalLightColor;

        Vector3 direction = Vector3.Transform(-Vector3.UnitZ, transform.Rotation);
        Vector3 up = Vector3.Transform(Vector3.UnitY, transform.Rotation);
        Vector3 right = Vector3.Transform(Vector3.UnitX, transform.Rotation);

        Vector3 start = transform.Position;
        Vector3 end = start + (direction * ArrowLength);

        _debugRenderer.AddLine(start, end, color);
        DrawArrowHead(end, direction, right, up, color);
        DrawCircle(start, right, up, CircleRadius, color);
    }

    private void DrawSpotlightGizmo(Light light)
    {
        if (light.GameObject is null)
        {
            return;
        }

        Transform transform = light.GameObject.Transform;
        Vector3 color = SpotlightColor;

        Vector3 origin = transform.Position;
        Vector3 direction = transform.Forward;
        Vector3 up = Vector3.Transform(Vector3.UnitY, transform.Rotation);
        Vector3 right = Vector3.Transform(Vector3.UnitX, transform.Rotation);

        float outerAngleRad = light.OuterConeAngle * float.Pi / 180.0f;
        float outerRadius = light.Range * float.Tan(outerAngleRad);
        Vector3 circleCenter = origin + (direction * light.Range);

        _debugRenderer.AddLine(origin, circleCenter + (right * outerRadius), color);
        _debugRenderer.AddLine(origin, circleCenter - (right * outerRadius), color);
        _debugRenderer.AddLine(origin, circleCenter + (up * outerRadius), color);
        _debugRenderer.AddLine(origin, circleCenter - (up * outerRadius), color);

        DrawCircle(circleCenter, right, up, outerRadius, color);
    }

    private void DrawArrowHead(Vector3 tip, Vector3 direction, Vector3 right, Vector3 up, Vector3 color)
    {
        Vector3 baseCenter = tip - (direction * ArrowHeadSize);

        _debugRenderer.AddLine(tip, baseCenter + (right * ArrowHeadSize), color);
        _debugRenderer.AddLine(tip, baseCenter - (right * ArrowHeadSize), color);
        _debugRenderer.AddLine(tip, baseCenter + (up * ArrowHeadSize), color);
        _debugRenderer.AddLine(tip, baseCenter - (up * ArrowHeadSize), color);
    }

    private void DrawCircle(Vector3 center, Vector3 right, Vector3 up, float radius, Vector3 color)
    {
        float step = 2.0f * float.Pi / CircleSegments;

        for (int i = 0; i < CircleSegments; i++)
        {
            float angle1 = i * step;
            float angle2 = (i + 1) * step;

            Vector3 offset1 = ((right * float.Cos(angle1)) + (up * float.Sin(angle1))) * radius;
            Vector3 offset2 = ((right * float.Cos(angle2)) + (up * float.Sin(angle2))) * radius;

            _debugRenderer.AddLine(center + offset1, center + offset2, color);
        }
    }

    private void DrawRigidBodyGizmo(GameObject gameObject)
    {
        RigidBody? rigidBody = gameObject.GetComponent<RigidBody>();

        if (rigidBody?.BepuBodyHandle is null && rigidBody?.BepuStaticHandle is null)
        {
            return;
        }

        Vector3 color = GetRigidBodyGizmoColor(rigidBody);
        Vector3 position = gameObject.Transform.Position;
        Quaternion orientation = gameObject.Transform.Rotation;

        // Get size from mesh renderer
        var meshRenderer = gameObject.GetComponent<MeshRenderer>();
        if (meshRenderer?.Mesh is null)
        {
            return;
        }

        BoundingBox aabb = meshRenderer.Mesh.AABB;
        Vector3 size = (aabb.Max - aabb.Min) * gameObject.Transform.Scale;

        switch (rigidBody.Shape)
        {
            case ColliderType.Box:
                _debugRenderer.AddBox(position, orientation, size, color);
                break;

            case ColliderType.Sphere:
                float radius = (size.X + size.Y + size.Z) / 6.0f;
                _debugRenderer.AddSphere(position, radius, color);
                break;

            case ColliderType.Capsule:
                float capsuleRadius = Math.Max(size.X, size.Z) / 2.0f;
                float capsuleLength = Math.Max(0, size.Y - (2 * capsuleRadius));
                _debugRenderer.AddCapsule(position, orientation, capsuleLength, capsuleRadius, color);
                break;
        }
    }

    private static Vector3 GetRigidBodyGizmoColor(RigidBody rigidBody)
    {
        return rigidBody.IsStatic
            ? StaticBodyColor
            : DynamicBodyColor;
    }

    private void DrawParticleSystemGizmo(ParticleSystem ps)
    {
        if (ps.GameObject is null || !ps.ShapeEnabled)
        {
            return;
        }

        ps.Transform.GetWorldTransform(out Vector3 origin, out Quaternion rot, out Vector3 scale);
        Vector3 right = Vector3.Transform(Vector3.UnitX, rot);
        Vector3 up = Vector3.Transform(Vector3.UnitY, rot);
        Vector3 forward = Vector3.Transform(Vector3.UnitZ, rot);
        float maxHorizontalScale = MathF.Max(MathF.Abs(scale.X), MathF.Abs(scale.Z));
        float r = MathF.Max(0.01f, ps.ShapeRadius * maxHorizontalScale);

        switch (ps.ShapeType)
        {
            case ParticleShapeType.Box:
                _debugRenderer.AddBox(origin, rot, Vector3.Abs(ps.BoxScale * scale), ParticleShapeColor);
                break;

            case ParticleShapeType.Sphere:
                _debugRenderer.AddSphere(origin, r, ParticleShapeColor);
                break;

            case ParticleShapeType.Hemisphere:
            case ParticleShapeType.Circle:
                DrawCircle(origin, right, forward, r, ParticleShapeColor);
                break;

            case ParticleShapeType.Cone:
            default:
            {
                DrawCircle(origin, right, forward, r, ParticleShapeColor);
                float coneHeight = MathF.Max(1.0f, ps.StartSpeed * 0.35f);
                float topRadius = r + (coneHeight * MathF.Tan(Math.Clamp(ps.ConeAngle, 0f, 85f) * (MathF.PI / 180f)));
                Vector3 topCenter = origin + (up * coneHeight);
                DrawCircle(topCenter, right, forward, topRadius, ParticleShapeColor);
                _debugRenderer.AddLine(origin + (right * r), topCenter + (right * topRadius), ParticleShapeColor);
                _debugRenderer.AddLine(origin - (right * r), topCenter - (right * topRadius), ParticleShapeColor);
                _debugRenderer.AddLine(origin + (forward * r), topCenter + (forward * topRadius), ParticleShapeColor);
                _debugRenderer.AddLine(origin - (forward * r), topCenter - (forward * topRadius), ParticleShapeColor);
                break;
            }
        }
    }

    private void DrawNavMeshSurfaceGizmo(NavMeshSurface surface)
    {
        NavMeshData? data = surface.NavMeshData ?? NavMesh.ActiveData;
        if (data is null || data.IsEmpty)
        {
            return;
        }

        Vector3 lift = new(0f, 0.03f, 0f);
        Vector3[] verts = data.Vertices;
        for (int polyIndex = 0; polyIndex < data.Polygons.Count; polyIndex++)
        {
            NavMeshPolygon poly = data.Polygons[polyIndex];
            int n = poly.VertexIndices.Length;
            for (int e = 0; e < n; e++)
            {
                int neighbor = poly.Neighbors[e];
                // Draw boundary edges once, and shared interior portal edges once (from lower index to higher index).
                if (neighbor >= 0 && neighbor < polyIndex)
                {
                    continue;
                }

                Vector3 a = verts[poly.VertexIndices[e]] + lift;
                Vector3 b = verts[poly.VertexIndices[(e + 1) % n]] + lift;
                _debugRenderer.AddLine(a, b, neighbor < 0 ? NavMeshBoundaryColor : NavMeshEdgeColor);
            }
        }
    }

    private void DrawNavMeshAgentGizmo(NavMeshAgent agent)
    {
        if (agent.GameObject is null)
        {
            return;
        }

        Vector3 basePos = agent.Transform.WorldPosition;
        float radius = MathF.Max(0.05f, agent.Radius);
        float height = MathF.Max(radius * 2f, agent.Height);
        Vector3 capsuleCenter = basePos + new Vector3(0f, height * 0.5f, 0f);
        float cylinderLen = MathF.Max(0f, height - (radius * 2f));

        _debugRenderer.AddCapsule(capsuleCenter, Quaternion.Identity, cylinderLen, radius, NavAgentColor);

        IReadOnlyList<Vector3> corners = agent.Path.CornerList;
        Vector3 lift = new(0f, 0.06f, 0f);
        for (int i = 0; i < corners.Count - 1; i++)
        {
            _debugRenderer.AddLine(corners[i] + lift, corners[i + 1] + lift, NavPathColor);
        }
    }

    private void DrawNavMeshObstacleGizmo(NavMeshObstacle obstacle)
    {
        if (obstacle.GameObject is null)
        {
            return;
        }

        NavMeshCarveVolume vol = obstacle.GetWorldCarveVolume();
        if (vol.IsCapsule)
        {
            float cyl = MathF.Max(0f, vol.Height - (vol.Radius * 2f));
            _debugRenderer.AddCapsule(vol.Center, vol.Rotation, cyl, vol.Radius, NavObstacleColor);
        }
        else
        {
            _debugRenderer.AddBox(vol.Center, vol.Rotation, vol.HalfExtents * 2f, NavObstacleColor);
        }
    }

    private const float JointAnchorRadius = 0.06f;
    private const float JointAxisLength = 1.0f;
    private const float JointConeLength = 1.0f;
    private const float Deg2Rad = MathF.PI / 180.0f;

    /// <summary>
    /// Draws a joint's anchor, its link to the connected anchor, and its type-specific axis and limits. Shown on
    /// selection, the way Unity draws joint gizmos; a broken joint draws red. The geometry reads the authored
    /// anchor/axis fields, so it is correct in edit mode before the solver has attached anything.
    /// </summary>
    private void DrawJointGizmo(Joint joint)
    {
        if (joint.GameObject is not { } gameObject)
        {
            return;
        }

        Transform transform = gameObject.Transform;
        Vector3 anchor = transform.TransformPoint(joint.Anchor);
        Vector3 color = joint.IsBroken ? JointBrokenColor : JointColor;

        _debugRenderer.AddSphere(anchor, JointAnchorRadius, color);

        bool hasConnectedAnchor = TryGetConnectedAnchor(joint, out Vector3 connectedAnchor);
        if (hasConnectedAnchor && joint is not SpringJoint)
        {
            _debugRenderer.AddLine(anchor, connectedAnchor, color);
            _debugRenderer.AddSphere(connectedAnchor, JointAnchorRadius, color);
        }

        switch (joint)
        {
            case HingeJoint hinge:
                DrawHingeGizmo(hinge, anchor, color);
                break;
            case CharacterJoint character:
                DrawCharacterGizmo(character, anchor, color);
                break;
            case ConfigurableJoint configurable:
                DrawConfigurableGizmo(configurable, anchor, color);
                break;
            case SpringJoint spring when hasConnectedAnchor:
                DrawSpringCoil(anchor, connectedAnchor, color);
                break;
        }
    }

    /// <summary>The world position the joint ties to, or false when it anchors to the world at its own anchor.</summary>
    private static bool TryGetConnectedAnchor(Joint joint, out Vector3 anchor)
    {
        if (joint.ConnectedBody is { } body && body.GameObject is { } bodyObject)
        {
            anchor = bodyObject.Transform.TransformPoint(joint.ConnectedAnchor);
            return true;
        }

        if (!joint.AutoConfigureConnectedAnchor)
        {
            anchor = joint.ConnectedAnchor;
            return true;
        }

        anchor = default;
        return false;
    }

    private void DrawHingeGizmo(HingeJoint hinge, Vector3 anchor, Vector3 color)
    {
        Vector3 axis = WorldAxis(hinge, hinge.Axis);
        DrawAxisArrow(anchor, axis, JointAxisLength, JointAxisColor);
        PerpendicularBasis(axis, out Vector3 right, out Vector3 up);
        DrawCircle(anchor, right, up, CircleRadius, color);

        if (hinge.UseLimits)
        {
            DrawArc(anchor, right, up, CircleRadius, hinge.LimitsMin, hinge.LimitsMax, JointLimitColor);
        }
    }

    private void DrawCharacterGizmo(CharacterJoint character, Vector3 anchor, Vector3 color)
    {
        Vector3 axis = WorldAxis(character, character.Axis);
        DrawAxisArrow(anchor, axis, JointAxisLength, JointAxisColor);
        float cone = MathF.Max(character.Swing1Limit, character.Swing2Limit);
        DrawSwingCone(anchor, axis, cone, color);
    }

    private void DrawConfigurableGizmo(ConfigurableJoint configurable, Vector3 anchor, Vector3 color)
    {
        // The configurable joint's primary (twist) axis is the object's local X.
        Vector3 axis = WorldAxis(configurable, Vector3.UnitX);
        DrawAxisArrow(anchor, axis, JointAxisLength, JointAxisColor);
        float cone = MathF.Max(
            SwingLimitOf(configurable.AngularYMotion, configurable.AngularYLimit),
            SwingLimitOf(configurable.AngularZMotion, configurable.AngularZLimit));
        DrawSwingCone(anchor, axis, cone, color);
    }

    private static float SwingLimitOf(ConfigurableJointMotion motion, float limit) => motion switch
    {
        ConfigurableJointMotion.Locked => 0.0f,
        ConfigurableJointMotion.Limited => limit,
        _ => 180.0f
    };

    /// <summary>A unit world direction from a joint-local axis, falling back to world up when it is zero.</summary>
    private static Vector3 WorldAxis(Joint joint, Vector3 localAxis)
    {
        if (joint.GameObject is not { } gameObject)
        {
            return Vector3.UnitY;
        }

        Vector3 world = Vector3.Transform(localAxis, gameObject.Transform.WorldRotation);
        return world.LengthSquared() > 1.0e-8f ? Vector3.Normalize(world) : Vector3.UnitY;
    }

    private void DrawAxisArrow(Vector3 origin, Vector3 direction, float length, Vector3 color)
    {
        Vector3 tip = origin + (direction * length);
        _debugRenderer.AddLine(origin, tip, color);
        PerpendicularBasis(direction, out Vector3 right, out Vector3 up);
        DrawArrowHead(tip, direction, right, up, color);
    }

    private void DrawSwingCone(Vector3 anchor, Vector3 axis, float halfAngleDegrees, Vector3 color)
    {
        if (halfAngleDegrees <= 0.5f)
        {
            return;
        }

        float theta = MathF.Min(halfAngleDegrees, 85.0f) * Deg2Rad;
        float along = JointConeLength * MathF.Cos(theta);
        float radius = JointConeLength * MathF.Sin(theta);
        PerpendicularBasis(axis, out Vector3 right, out Vector3 up);
        Vector3 rimCenter = anchor + (axis * along);

        DrawCircle(rimCenter, right, up, radius, color);
        _debugRenderer.AddLine(anchor, rimCenter + (right * radius), color);
        _debugRenderer.AddLine(anchor, rimCenter - (right * radius), color);
        _debugRenderer.AddLine(anchor, rimCenter + (up * radius), color);
        _debugRenderer.AddLine(anchor, rimCenter - (up * radius), color);
    }

    private void DrawArc(Vector3 center, Vector3 right, Vector3 up, float radius, float startDegrees, float endDegrees, Vector3 color)
    {
        float start = startDegrees * Deg2Rad;
        float end = endDegrees * Deg2Rad;
        int segments = Math.Max(2, (int)(MathF.Abs(endDegrees - startDegrees) / 10.0f));

        Vector3 PointAt(float angle) => center + ((right * MathF.Cos(angle)) + (up * MathF.Sin(angle))) * radius;

        for (int i = 0; i < segments; i++)
        {
            float angle1 = start + ((end - start) * i / segments);
            float angle2 = start + ((end - start) * (i + 1) / segments);
            _debugRenderer.AddLine(PointAt(angle1), PointAt(angle2), color);
        }

        _debugRenderer.AddLine(center, PointAt(start), color);
        _debugRenderer.AddLine(center, PointAt(end), color);
    }

    /// <summary>A zigzag coil between the two anchors, so a spring reads differently from a rigid link.</summary>
    private void DrawSpringCoil(Vector3 anchor, Vector3 connectedAnchor, Vector3 color)
    {
        Vector3 delta = connectedAnchor - anchor;
        float length = delta.Length();
        if (length < 1.0e-4f)
        {
            return;
        }

        Vector3 direction = delta / length;
        PerpendicularBasis(direction, out Vector3 right, out _);
        float amplitude = MathF.Min(0.12f, length * 0.12f);
        const int segments = 10;

        Vector3 previous = anchor;
        for (int i = 1; i <= segments; i++)
        {
            float t = i / (float)(segments + 1);
            float side = (i % 2 == 1) ? 1.0f : -1.0f;
            Vector3 point = anchor + (delta * t) + (right * (amplitude * side));
            _debugRenderer.AddLine(previous, point, color);
            previous = point;
        }

        _debugRenderer.AddLine(previous, connectedAnchor, color);
        _debugRenderer.AddSphere(connectedAnchor, JointAnchorRadius, color);
    }

    private void DrawAudioSourceGizmo(AudioSource source)
    {
        if (source.GameObject is not { } go || source.SpatialBlend <= 1.0e-4f)
        {
            return;
        }

        Vector3 center = go.Transform.WorldPosition;
        _debugRenderer.AddSphere(center, source.MinDistance, new Vector3(0.25f, 0.85f, 1.0f));
        if (source.MaxDistance > source.MinDistance && source.MaxDistance <= 250.0f)
        {
            _debugRenderer.AddSphere(center, source.MaxDistance, new Vector3(0.15f, 0.45f, 0.75f));
        }
    }

    private void DrawAudioReverbZoneGizmo(AudioReverbZone zone)
    {
        if (zone.GameObject is not { } go)
        {
            return;
        }

        Vector3 center = go.Transform.WorldPosition;
        if (zone.MinDistance > 0f)
        {
            _debugRenderer.AddSphere(center, zone.MinDistance, new Vector3(0.65f, 0.40f, 1.0f));
        }

        if (zone.MaxDistance > zone.MinDistance)
        {
            _debugRenderer.AddSphere(center, zone.MaxDistance, new Vector3(0.40f, 0.25f, 0.75f));
        }
    }

    /// <summary>An orthonormal pair spanning the plane perpendicular to a unit direction.</summary>
    private static void PerpendicularBasis(Vector3 direction, out Vector3 right, out Vector3 up)
    {
        Vector3 reference = MathF.Abs(Vector3.Dot(direction, Vector3.UnitY)) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
        right = Vector3.Normalize(Vector3.Cross(direction, reference));
        up = Vector3.Normalize(Vector3.Cross(direction, right));
    }
}