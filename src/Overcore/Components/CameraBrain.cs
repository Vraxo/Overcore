using System.Numerics;
using Overcore.Core;

namespace Overcore.Components;

/// <summary>
/// Drives a <see cref="Camera"/> component by selecting the highest-priority active
/// <see cref="VirtualCamera"/> in the scene, smoothly blending between transitions,
/// and applying <see cref="CameraImpulse"/> shakes.
/// </summary>
public class CameraBrain : Component
{
    private VirtualCamera? _activeVirtualCamera;
    private CameraPose _blendStartPose;
    private float _blendElapsed;
    private float _blendDuration;
    private float _elapsedTime;

    /// <summary>
    /// Default transition duration (in seconds) when switching between virtual cameras.
    /// Zero means instant cuts.
    /// </summary>
    public float DefaultBlendDuration { get; set; } = 0.5f;

    /// <summary>The currently active <see cref="VirtualCamera"/>, if any.</summary>
    public VirtualCamera? ActiveVirtualCamera => _activeVirtualCamera;

    /// <summary>True while blending between two virtual cameras.</summary>
    public bool IsBlending => _blendDuration > 0f && _blendElapsed < _blendDuration;

    /// <summary>Updates the driven camera for the current frame.</summary>
    public void LateUpdate(float deltaTime)
    {
        if (GameObject is null)
        {
            return;
        }

        _elapsedTime += MathF.Max(0f, deltaTime);

        Camera? camera = GameObject.GetComponent<Camera>();
        if (camera is null)
        {
            return;
        }

        VirtualCamera? best = FindHighestPriorityVirtualCamera(GameObject.scene);
        if (best is null)
        {
            _activeVirtualCamera = null;
            return;
        }

        if (!ReferenceEquals(best, _activeVirtualCamera))
        {
            if (_activeVirtualCamera is not null && DefaultBlendDuration > 0f)
            {
                _blendStartPose = new CameraPose(
                    GameObject.Transform.Position,
                    GameObject.Transform.Rotation,
                    camera.FieldOfView,
                    camera.NearClipPlane,
                    camera.FarClipPlane);
                _blendDuration = DefaultBlendDuration;
                _blendElapsed = 0f;
            }
            else
            {
                _blendDuration = 0f;
                _blendElapsed = 0f;
            }

            _activeVirtualCamera = best;
        }

        CameraPose targetPose = best.Evaluate(deltaTime, _elapsedTime);
        CameraPose finalPose = targetPose;

        if (_blendDuration > 0f && _blendElapsed < _blendDuration)
        {
            _blendElapsed += MathF.Max(0f, deltaTime);
            float rawT = Math.Clamp(_blendElapsed / _blendDuration, 0f, 1f);
            float smoothT = rawT * rawT * (3f - 2f * rawT);
            finalPose = CameraPose.Lerp(_blendStartPose, targetPose, smoothT);
        }

        Vector3 impulseOffset = CameraImpulse.SampleAndAdvance(deltaTime);

        GameObject.Transform.Position = finalPose.Position + impulseOffset;
        GameObject.Transform.Rotation = finalPose.Rotation;
        camera.FieldOfView = finalPose.FieldOfView;
        camera.NearClipPlane = finalPose.NearClipPlane;
        camera.FarClipPlane = finalPose.FarClipPlane;
    }

    private static VirtualCamera? FindHighestPriorityVirtualCamera(Scene? scene)
    {
        if (scene is null)
        {
            return null;
        }

        VirtualCamera? best = null;
        foreach (GameObject go in scene.GameObjects)
        {
            if (!go.ActiveInHierarchy)
            {
                continue;
            }

            VirtualCamera? vcam = go.GetComponent<VirtualCamera>();
            if (vcam is null || !vcam.Enabled)
            {
                continue;
            }

            if (best is null || vcam.Priority > best.Priority)
            {
                best = vcam;
            }
        }

        return best;
    }
}
