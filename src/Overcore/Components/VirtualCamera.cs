using System.Numerics;
using Overcore.Core;

namespace Overcore.Components;

/// <summary>
/// A virtual camera rig that defines a desired viewpoint, follow/look-at targeting,
/// orbital framing, and procedural handheld noise. Driven by a <see cref="CameraBrain"/>.
/// </summary>
public class VirtualCamera : Component
{
    private float _fieldOfView = 60f;
    private float _nearClipPlane = 0.1f;
    private float _farClipPlane = 100f;
    private bool _hasDampedState;
    private Vector3 _dampedPosition;
    private Quaternion _dampedRotation = Quaternion.Identity;

    /// <summary>
    /// Priority used by <see cref="CameraBrain"/> to select the active virtual camera.
    /// Higher values take precedence.
    /// </summary>
    public int Priority { get; set; } = 10;

    /// <summary>Vertical field of view in degrees, clamped to valid camera bounds.</summary>
    public float FieldOfView
    {
        get => _fieldOfView;
        set
        {
            if (float.IsFinite(value))
            {
                _fieldOfView = Math.Clamp(value, Camera.MinimumFieldOfView, Camera.MaximumFieldOfView);
            }
        }
    }

    /// <summary>Near clip plane distance in world units.</summary>
    public float NearClipPlane
    {
        get => _nearClipPlane;
        set
        {
            if (!float.IsFinite(value))
            {
                return;
            }

            _nearClipPlane = MathF.Max(value, Camera.MinimumNearClipPlane);
            if (_farClipPlane <= _nearClipPlane)
            {
                _farClipPlane = _nearClipPlane * 2f;
            }
        }
    }

    /// <summary>Far clip plane distance in world units.</summary>
    public float FarClipPlane
    {
        get => _farClipPlane;
        set
        {
            if (float.IsFinite(value))
            {
                _farClipPlane = MathF.Max(value, _nearClipPlane * 2f);
            }
        }
    }

    /// <summary>Optional target object whose position this virtual camera follows.</summary>
    public GameObject? Follow { get; set; }

    /// <summary>Offset from the <see cref="Follow"/> target in world space (or local-like rig offset).</summary>
    public Vector3 FollowOffset { get; set; } = new(0f, 3f, -6f);

    /// <summary>
    /// Exponential smoothing time (in seconds) for follow movement.
    /// Zero means instant snapping.
    /// </summary>
    public float FollowDamping { get; set; } = 0.15f;

    /// <summary>Optional target object that this virtual camera aims at.</summary>
    public GameObject? LookAt { get; set; }

    /// <summary>Offset applied to the <see cref="LookAt"/> target position.</summary>
    public Vector3 LookAtOffset { get; set; } = Vector3.Zero;

    /// <summary>
    /// Exponential smoothing time (in seconds) for aim rotation.
    /// Zero means instant aiming.
    /// </summary>
    public float AimDamping { get; set; } = 0.1f;

    /// <summary>When true, orbits around <see cref="Follow"/> using <see cref="OrbitYaw"/>, <see cref="OrbitPitch"/>, and <see cref="OrbitDistance"/>.</summary>
    public bool UseOrbitalFollow { get; set; }

    /// <summary>Horizontal orbit angle in degrees around the <see cref="Follow"/> target.</summary>
    public float OrbitYaw { get; set; }

    /// <summary>Vertical orbit angle in degrees around the <see cref="Follow"/> target.</summary>
    public float OrbitPitch { get; set; } = 20f;

    /// <summary>Distance from the <see cref="Follow"/> target when <see cref="UseOrbitalFollow"/> is enabled.</summary>
    public float OrbitDistance { get; set; } = 6f;

    /// <summary>Amplitude of procedural handheld camera noise (position/rotation).</summary>
    public float NoiseAmplitude { get; set; }

    /// <summary>Frequency (Hz) of procedural handheld camera noise.</summary>
    public float NoiseFrequency { get; set; } = 1f;

    /// <inheritdoc />
    public override void OnEnable()
    {
        _hasDampedState = false;
    }

    /// <summary>
    /// Evaluates the virtual camera's desired world-space pose and lens settings for the current frame.
    /// </summary>
    public CameraPose Evaluate(float deltaTime, float elapsedTime)
    {
        if (GameObject is null)
        {
            return new CameraPose(Vector3.Zero, Quaternion.Identity, FieldOfView, NearClipPlane, FarClipPlane);
        }

        Vector3 targetPosition = GameObject.Transform.Position;
        if (Follow is not null)
        {
            if (UseOrbitalFollow)
            {
                float yawRad = OrbitYaw * (MathF.PI / 180f);
                float pitchRad = Math.Clamp(OrbitPitch, -89f, 89f) * (MathF.PI / 180f);
                float dist = MathF.Max(0.01f, OrbitDistance);

                float cosPitch = MathF.Cos(pitchRad);
                Vector3 orbitOffset = new(
                    MathF.Sin(yawRad) * cosPitch * dist,
                    MathF.Sin(pitchRad) * dist,
                    -MathF.Cos(yawRad) * cosPitch * dist);

                targetPosition = Follow.Transform.Position + orbitOffset;
            }
            else
            {
                targetPosition = Follow.Transform.Position + FollowOffset;
            }
        }

        if (!_hasDampedState || FollowDamping <= 0f || deltaTime <= 0f)
        {
            _dampedPosition = targetPosition;
        }
        else
        {
            float t = 1f - MathF.Exp(-deltaTime / MathF.Max(0.0001f, FollowDamping));
            _dampedPosition = Vector3.Lerp(_dampedPosition, targetPosition, t);
        }

        Quaternion targetRotation = GameObject.Transform.Rotation;
        if (LookAt is not null)
        {
            Vector3 lookTarget = LookAt.Transform.Position + LookAtOffset;
            Vector3 forward = lookTarget - _dampedPosition;
            if (forward.LengthSquared() > 1e-6f)
            {
                forward = Vector3.Normalize(forward);
                Vector3 up = MathF.Abs(Vector3.Dot(forward, Vector3.UnitY)) > 0.999f
                    ? Vector3.UnitZ
                    : Vector3.UnitY;
                Matrix4x4 lookMatrix = Matrix4x4.CreateLookAt(_dampedPosition, _dampedPosition + forward, up);
                if (Matrix4x4.Invert(lookMatrix, out Matrix4x4 worldMatrix))
                {
                    targetRotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(worldMatrix));
                }
            }
        }

        if (!_hasDampedState || AimDamping <= 0f || deltaTime <= 0f)
        {
            _dampedRotation = targetRotation;
        }
        else
        {
            float t = 1f - MathF.Exp(-deltaTime / MathF.Max(0.0001f, AimDamping));
            _dampedRotation = Quaternion.Normalize(Quaternion.Slerp(_dampedRotation, targetRotation, t));
        }

        _hasDampedState = true;

        Vector3 finalPos = _dampedPosition;
        Quaternion finalRot = _dampedRotation;

        if (NoiseAmplitude > 0f && NoiseFrequency > 0f)
        {
            float phase = elapsedTime * NoiseFrequency * MathF.Tau;
            Vector3 noiseOffset = new(
                MathF.Sin(phase * 1.13f) * NoiseAmplitude * 0.05f,
                MathF.Cos(phase * 0.87f) * NoiseAmplitude * 0.05f,
                MathF.Sin(phase * 0.61f + 1.2f) * NoiseAmplitude * 0.025f);
            finalPos += noiseOffset;

            float pitchNoise = MathF.Sin(phase * 0.95f) * NoiseAmplitude * 0.01f;
            float yawNoise = MathF.Cos(phase * 1.07f) * NoiseAmplitude * 0.01f;
            finalRot = Quaternion.Normalize(finalRot * Quaternion.CreateFromYawPitchRoll(yawNoise, pitchNoise, 0f));
        }

        return new CameraPose(finalPos, finalRot, FieldOfView, NearClipPlane, FarClipPlane);
    }
}

/// <summary>
/// Immutable snapshot of a camera's world-space pose and projection parameters.
/// </summary>
public readonly record struct CameraPose(
    Vector3 Position,
    Quaternion Rotation,
    float FieldOfView,
    float NearClipPlane,
    float FarClipPlane)
{
    /// <summary>Smoothly interpolates between two camera poses.</summary>
    public static CameraPose Lerp(in CameraPose a, in CameraPose b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new CameraPose(
            Vector3.Lerp(a.Position, b.Position, t),
            Quaternion.Normalize(Quaternion.Slerp(a.Rotation, b.Rotation, t)),
            a.FieldOfView + (b.FieldOfView - a.FieldOfView) * t,
            a.NearClipPlane + (b.NearClipPlane - a.NearClipPlane) * t,
            a.FarClipPlane + (b.FarClipPlane - a.FarClipPlane) * t);
    }
}
